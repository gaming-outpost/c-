using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CoastalCommandCenter.Models;
using CoastalCommandCenter.Services;
using CoastalCommandCenter.ViewModels;
using Xilium.CefGlue;
using Xilium.CefGlue.Avalonia;
using Xilium.CefGlue.Common.Events;

namespace CoastalCommandCenter.Views;

public partial class MainWindow : Window
{
    private const string MapEventPrefix = "COASTAL_MAP_EVENT:";
    private static readonly string CaptureDebugLogPath = Path.Combine(Path.GetTempPath(), "ccc-capture.log");

    private readonly VlcPlayerService _vlcService;
    private readonly MpvPlayerService _mpvService;
    private readonly Grid _mapHost;
    private readonly AvaloniaCefBrowser _mapView;
    private readonly EmbeddedCameraGrid _rightPanelGrid;
    private readonly WindowNotificationManager _notificationManager;

    // Single shared camera grid window — replaces per-camera popouts.
    private CameraGridWindow? _cameraGrid;

    // Command Center view (second tab — toggled via COMMAND CENTER button).
    private readonly CommandCenterView _commandCenterView;
    private CommandCenterViewModel? _commandCenterVm;

    private static readonly JsonSerializerOptions MapJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static string ToJsBool(bool value) => value ? "true" : "false";

    private MainViewModel? _mainViewModel;
    private bool _mapReady;
    private bool _isFullscreenActive;
    private bool _isFullscreenTransitionInProgress;
    private bool _isShuttingDown;
    private WindowState _restoreWindowState = WindowState.Normal;
    private SystemDecorations _restoreSystemDecorations = SystemDecorations.Full;
    private PixelPoint _restorePosition;
    private double _restoreWidth;
    private double _restoreHeight;
    private PixelPoint _cameraGridOffset; // grid position relative to main window
    private bool _isMovingGridFromMain;  // prevents feedback loop during position sync

    public MainWindow() : this(new VlcPlayerService(), new MpvPlayerService())
    {
    }

    public MainWindow(VlcPlayerService vlcService, MpvPlayerService mpvService)
    {
        _vlcService = vlcService;
        _mpvService = mpvService;

        InitializeComponent();

        _mapHost = this.FindControl<Grid>("MapHost")
            ?? throw new InvalidOperationException("MapHost control was not found.");

        _mapView = new AvaloniaCefBrowser(() => CefRequestContext.GetGlobalContext());
        _mapView.LoadEnd += MapView_OnLoadEnd;
        _mapView.ConsoleMessage += MapView_OnConsoleMessage;
        _mapHost.Children.Add(_mapView);
        _notificationManager = new WindowNotificationManager(this)
        {
            Position = NotificationPosition.TopRight,
            MaxItems = 3
        };

        // Embedded camera grid in the right panel — reuses CameraGridManager layout.
        _rightPanelGrid = new EmbeddedCameraGrid(_vlcService, _mpvService);
        _rightPanelGrid.TileCloseRequested += RightPanelGrid_OnTileCloseRequested;
        _rightPanelGrid.KeyDown += OnKeyDown;
        var gridHost = this.FindControl<Border>("RightPanelGridHost");
        if (gridHost != null)
        {
            gridHost.Child = _rightPanelGrid;
        }

        // Command Center view — second tab, hidden by default.
        _commandCenterView = new CommandCenterView(_vlcService, _mpvService);
        _commandCenterView.MapScriptRequested += OnCommandCenterMapScript;
        var ccHost = this.FindControl<Border>("CommandCenterHost");
        if (ccHost != null)
        {
            ccHost.Child = _commandCenterView;
        }

        DataContextChanged += OnDataContextChanged;
        Closing += OnClosing;
        KeyDown += OnKeyDown;
        PropertyChanged += OnWindowPropertyChanged;
        Activated += OnWindowActivated;
        PositionChanged += OnWindowPositionChanged;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _mapView.KeyDown += OnKeyDown;

        LoadMap();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        BindViewModelIfNeeded();
        _mainViewModel?.InitializeRightPanelDiagnosticsOnViewLoad();
        SyncEmbeddedFeedGrid();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        BindViewModelIfNeeded();
    }

    private void BindViewModelIfNeeded()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (ReferenceEquals(_mainViewModel, vm))
        {
            return;
        }

        DetachViewModelEvents();
        _mainViewModel = vm;

        _mainViewModel.CameraPopoutRequested += OnViewModelCameraPopoutRequested;
        _mainViewModel.MapFlyToRequested += OnViewModelMapFlyToRequested;
        _mainViewModel.LiveFeedSelectionChanged += OnViewModelLiveFeedSelectionChanged;
        _mainViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ApplyRequestedFullscreenMode(_mainViewModel.IsFullscreenMode);

        // Wire CommandCenterView to a wrapping ViewModel.
        _commandCenterVm?.Dispose();
        _commandCenterVm = new CommandCenterViewModel(vm);
        _commandCenterVm.FlyToRequested += OnCommandCenterFlyTo;
        _commandCenterView.DataContext = _commandCenterVm;

        if (_mapReady)
        {
            _ = PushMapStateAsync();
        }
    }

    private void DetachViewModelEvents()
    {
        if (_mainViewModel == null)
        {
            return;
        }

        _mainViewModel.CameraPopoutRequested -= OnViewModelCameraPopoutRequested;
        _mainViewModel.MapFlyToRequested -= OnViewModelMapFlyToRequested;
        _mainViewModel.LiveFeedSelectionChanged -= OnViewModelLiveFeedSelectionChanged;
        _mainViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private async void OnViewModelCameraPopoutRequested(object? sender, CameraItem camera)
    {
        OpenOrActivateCameraPopout(camera);
        await SetMapSelectionAsync(camera.UniqueId);
    }

    private async void OnViewModelMapFlyToRequested(object? sender, (double Lat, double Lng) e)
    {
        await MapFlyToAsync(e.Lat, e.Lng);
    }

    private async void OnViewModelLiveFeedSelectionChanged(object? sender, EventArgs e)
    {
        SyncEmbeddedFeedGrid();
        await PushMapStateAsync();
    }

    private void SyncEmbeddedFeedGrid()
    {
        if (_mainViewModel == null) return;

        var selectedFeeds = _mainViewModel.FeedSelectorItems
            .Where(i => i.IsSelected)
            .OrderBy(i => i.SortOrder)
            .Take(MainViewModel.MaxSelectedFeeds)
            .Select(i => i.Feed)
            .ToList();

        _rightPanelGrid.SyncFeeds(selectedFeeds);
    }

    private void RightPanelGrid_OnTileCloseRequested(object? sender, string feedId)
    {
        if (_mainViewModel == null) return;

        _mainViewModel.RemoveFeedFromSelectionCommand.Execute(feedId);
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_mainViewModel == null)
        {
            return;
        }

        var propertyName = e.PropertyName;
        if (propertyName == nameof(MainViewModel.IsFullscreenMode))
        {
            ApplyRequestedFullscreenMode(_mainViewModel.IsFullscreenMode);
            return;
        }

        if (propertyName == nameof(MainViewModel.IsCommandCenterView))
        {
            ReparentMapForView(_mainViewModel.IsCommandCenterView);
            return;
        }

        if (!_mapReady)
        {
            return;
        }

        if (propertyName == nameof(MainViewModel.IsLiveFeedMode))
        {
            await ExecuteMapScriptAsync($"window.CoastalMap?.setLiveMode({ToJsBool(_mainViewModel.IsLiveFeedMode)});");
            await PushMapStateAsync();
            return;
        }

        if (propertyName == nameof(MainViewModel.IsAlprEnabled))
        {
            await ExecuteMapScriptAsync($"window.CoastalMap?.toggleLayer('alpr', {ToJsBool(_mainViewModel.IsAlprEnabled)});");
            return;
        }

        if (propertyName == nameof(MainViewModel.IsNordTheme))
        {
            ThemeService.Apply(_mainViewModel.IsNordTheme);
            await ExecuteMapScriptAsync($"window.CoastalMap?.setTheme({ToJsBool(_mainViewModel.IsNordTheme)});");
            return;
        }

        if (propertyName == nameof(MainViewModel.IsRadioPanelOpen))
        {
            await ExecuteMapScriptAsync($"window.CoastalMap?.toggleLayer('radio', {ToJsBool(_mainViewModel.IsRadioPanelOpen)});");
        }
    }

    // ── Command Center view: map reparenting & events ───────────────

    private void ReparentMapForView(bool toCommandCenter)
    {
        if (toCommandCenter)
        {
            _mapHost.Children.Remove(_mapView);
            _commandCenterView.MapHost.Children.Add(_mapView);
            // Sync the command center feed grid with current selection.
            _commandCenterView.SyncFeedGrid();
        }
        else
        {
            _commandCenterView.MapHost.Children.Remove(_mapView);
            _mapHost.Children.Add(_mapView);
            // Sync the original right-panel feed grid.
            SyncEmbeddedFeedGrid();
        }
    }

    private void OnCommandCenterMapScript(object? sender, string script)
    {
        _ = ExecuteMapScriptAsync(script);
    }

    private void OnCommandCenterFlyTo(object? sender, (double Lat, double Lng, int Zoom) e)
    {
        var lat = e.Lat.ToString(CultureInfo.InvariantCulture);
        var lng = e.Lng.ToString(CultureInfo.InvariantCulture);
        _ = ExecuteMapScriptAsync($"window.CoastalMap?.flyTo({lat}, {lng}, {e.Zoom});");
    }

    private void OpenOrActivateCameraPopout(CameraItem camera)
    {
        EnsureCameraGrid();
        _cameraGrid!.AddCamera(camera);

        if (!_cameraGrid.IsVisible)
            _cameraGrid.Show();

        ReassertPopoutTopmost(_cameraGrid);
    }

    private void EnsureCameraGrid()
    {
        if (_cameraGrid != null)
            return;

        _cameraGrid = new CameraGridWindow(_vlcService, _mpvService);
        PositionCameraGridAtMainLowerLeft();
        AttachCameraGridEvents(_cameraGrid);
    }

    private void PositionCameraGridAtMainLowerLeft()
    {
        if (_cameraGrid == null)
            return;

        // Position the grid window at the lower-left of the main window.
        _cameraGrid.Position = ClampGridPosition(new PixelPoint(
            Position.X,
            Position.Y + GetMainWindowPixelHeight() - GetGridPixelHeight()));

        UpdateCameraGridOffset();
    }

    private void UpdateCameraGridOffset()
    {
        if (_cameraGrid == null)
            return;

        _cameraGridOffset = new PixelPoint(
            _cameraGrid.Position.X - Position.X,
            _cameraGrid.Position.Y - Position.Y);
    }

    private void AttachCameraGridEvents(CameraGridWindow grid)
    {
        grid.Opened += OnCameraGridStackingChanged;
        grid.Activated += OnCameraGridStackingChanged;
        grid.Deactivated += OnCameraGridStackingChanged;
        grid.PositionChanged += OnCameraGridPositionChanged;
        grid.KeyDown += OnKeyDown;
        grid.CaptureShortcutPressed += OnCameraGridCaptureShortcutPressed;
    }

    private void DetachCameraGridEvents(CameraGridWindow grid)
    {
        grid.Opened -= OnCameraGridStackingChanged;
        grid.Activated -= OnCameraGridStackingChanged;
        grid.Deactivated -= OnCameraGridStackingChanged;
        grid.PositionChanged -= OnCameraGridPositionChanged;
        grid.KeyDown -= OnKeyDown;
        grid.CaptureShortcutPressed -= OnCameraGridCaptureShortcutPressed;
    }

    private void OnCameraGridStackingChanged(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            ReassertPopoutTopmost(window);
        }
    }

    private async void OnCameraGridCaptureShortcutPressed(object? sender, EventArgs e)
    {
        await CaptureVisibleStreamsAsync();
    }

    private void MapView_OnLoadEnd(object? sender, LoadEndEventArgs e)
    {
        if (!e.Frame.IsMain)
        {
            return;
        }

        _mapReady = true;
        _ = PushMapStateAsync();
    }

    private void MapView_OnConsoleMessage(object? sender, ConsoleMessageEventArgs e)
    {
        if (!e.Message.StartsWith(MapEventPrefix, StringComparison.Ordinal))
        {
            return;
        }

        var json = e.Message[MapEventPrefix.Length..];
        Dispatcher.UIThread.Post(() => HandleMapEvent(json));
    }

    private void HandleMapEvent(string json)
    {
        if (_mainViewModel == null)
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;

            if (type == "camera")
            {
                var cameraId = root.TryGetProperty("cameraId", out var idElement) ? idElement.GetString() : null;
                if (!string.IsNullOrWhiteSpace(cameraId) && _mainViewModel.TrySelectCameraById(cameraId))
                {
                    _ = SetMapSelectionAsync(cameraId);
                }

                return;
            }

            if (type == "feed")
            {
                var feedId = root.TryGetProperty("feedId", out var feedElement) ? feedElement.GetString() : null;
                if (!string.IsNullOrWhiteSpace(feedId) && _mainViewModel.FocusFeedById(feedId))
                {
                    _ = PushMapStateAsync();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Map event parse error: {ex.Message}");
        }
    }

    public async Task PushMapStateAsync()
    {
        if (!_mapReady || _mainViewModel == null)
        {
            return;
        }

        var sw = PerfLog.Begin("PushMapStateAsync");

        var allMapItems = _mainViewModel.AllMapCameras;

        var payload = new MapPayload
        {
            TrafficCameras = allMapItems
                .Where(c => c.Source == CameraSource.LeftTraffic)
                .Select(MapCameraDto.FromCamera)
                .ToList(),
            HlsCameras = allMapItems
                .Where(c => c.Source == CameraSource.LeftHls)
                .Select(MapCameraDto.FromCamera)
                .ToList(),
            LiveFeeds = _mainViewModel.FeedSelectorItems
                .Select(item => item.Feed)
                .Where(feed => feed.Lat.HasValue && feed.Lng.HasValue)
                .Select(feed => new MapFeedDto
                {
                    Id = feed.Id,
                    Name = feed.Name,
                    Type = feed.Type,
                    Lat = feed.Lat!.Value,
                    Lng = feed.Lng!.Value
                })
                .ToList(),
            SelectedCameraId = _mainViewModel.SelectedCamera?.UniqueId,
            IsLiveFeedMode = _mainViewModel.IsLiveFeedMode,
            SelectedLiveFeedIds = _mainViewModel.FeedSelectorItems
                .Where(item => item.IsSelected)
                .Select(item => item.Feed.Id)
                .ToList()
        };

        var payloadJson = JsonSerializer.Serialize(payload, MapJsonOptions);
        var liveMode = ToJsBool(_mainViewModel.IsLiveFeedMode);
        var alpr = ToJsBool(_mainViewModel.IsAlprEnabled);
        var radio = ToJsBool(_mainViewModel.IsRadioPanelOpen);

        // Single JS call instead of 4 separate CEF IPC round-trips.
        await ExecuteMapScriptAsync(
            $"(function(){{ var m=window.CoastalMap; if(!m) return; m.initialize({payloadJson}); m.setLiveMode({liveMode}); m.toggleLayer('alpr',{alpr}); m.toggleLayer('radio',{radio}); }})();");

        PerfLog.End("PushMapStateAsync", sw);
    }

    public Task MapFlyToAsync(double lat, double lng)
    {
        var latText = lat.ToString(CultureInfo.InvariantCulture);
        var lngText = lng.ToString(CultureInfo.InvariantCulture);
        return ExecuteMapScriptAsync($"window.CoastalMap?.flyTo({latText}, {lngText}, 14);");
    }

    public Task SetMapSelectionAsync(string cameraId)
    {
        if (string.IsNullOrWhiteSpace(cameraId))
        {
            return Task.CompletedTask;
        }

        var idJson = JsonSerializer.Serialize(cameraId);
        return ExecuteMapScriptAsync($"window.CoastalMap?.setSelection({idJson});");
    }

    private Task ExecuteMapScriptAsync(string script)
    {
        if (!_mapReady)
        {
            return Task.CompletedTask;
        }

        try
        {
            _mapView.ExecuteJavaScript(script, "about:blank", 0);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Map script execution failed: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    private void LoadMap()
    {
        var mapHtmlPath = Path.Combine(AppContext.BaseDirectory, "Assets", "map.html");
        if (!File.Exists(mapHtmlPath))
        {
            Console.WriteLine($"ERROR: map.html not found at {mapHtmlPath}");
            return;
        }

        _mapView.Address = new Uri(mapHtmlPath).AbsoluteUri;
    }

    private void LeftCameraList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_mainViewModel == null)
            return;

        if (sender is ListBox lb && lb.SelectedItem is CameraItem camera)
        {
            lb.SelectedItem = null;
            _mainViewModel.SelectCameraCommand.Execute(camera);
        }
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleFullscreenFromInput();
            return;
        }

        if (e.Key == Key.Escape && _isFullscreenActive)
        {
            e.Handled = true;
            ExitFullscreenFromInput();
            return;
        }

        if (IsCaptureShortcut(e))
        {
            AppendCaptureDebugLog($"Shortcut received from {sender?.GetType().Name ?? "unknown"}.");
            e.Handled = true;
            await CaptureVisibleStreamsAsync();
        }
    }

    private async void CaptureButton_OnClick(object? sender, RoutedEventArgs e)
    {
        AppendCaptureDebugLog("Capture button clicked.");
        await CaptureVisibleStreamsAsync();
    }

    private async Task CaptureVisibleStreamsAsync()
    {
        if (_mainViewModel == null)
        {
            AppendCaptureDebugLog("Capture aborted: MainViewModel is null.");
            return;
        }

        var visibleLeftLiveCameras = _cameraGrid?.GetVisibleCameras() ?? Array.Empty<CameraItem>();
        var visibleStreams = await _mainViewModel.EnumerateVisibleStreamCapturesAsync(visibleLeftLiveCameras);
        AppendCaptureDebugLog($"Capture requested. LeftVisible={visibleLeftLiveCameras.Count}, Streams={visibleStreams.Count}.");
        if (visibleStreams.Count == 0)
        {
            _mainViewModel.RightPanelDiagnosticsStatus = "Captured 0 streams.";
            ShowCaptureToast(0, NotificationType.Information);
            return;
        }

        var outputDirectory = ResolveCaptureOutputDirectory();
        Directory.CreateDirectory(outputDirectory);

        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture);
        var fileNames = BuildCaptureFileMap(outputDirectory, visibleStreams, timestamp);
        var captureTasks = visibleStreams
            .Select(stream => CaptureStreamAsync(stream, fileNames[stream.StreamId]))
            .ToList();

        var results = await Task.WhenAll(captureTasks);
        var successCount = results.Count(result => result.Success);

        foreach (var failure in results.Where(result => !result.Success))
        {
            Console.WriteLine($"[capture] Failed for {failure.StreamName}: {failure.FilePath}");
            AppendCaptureDebugLog($"Capture failed for {failure.StreamName}: {failure.FilePath}");
        }

        if (_mainViewModel != null)
        {
            _mainViewModel.RightPanelDiagnosticsStatus = $"Captured {successCount} streams.";
        }

        ShowCaptureToast(
            successCount,
            successCount == visibleStreams.Count ? NotificationType.Success : NotificationType.Warning);
        AppendCaptureDebugLog($"Capture complete. Success={successCount}/{visibleStreams.Count}. OutputDir={outputDirectory}");
    }

    private async Task<CaptureResult> CaptureStreamAsync(VisibleStreamCaptureRequest stream, string filePath)
    {
        try
        {
            var success = stream.Backend switch
            {
                StreamCaptureBackend.Mpv when !string.IsNullOrWhiteSpace(stream.MpvFeedId)
                    => await _mpvService.CaptureFrameAsync(stream.MpvFeedId, filePath),
                _ => false
            };

            if (!success && !string.IsNullOrWhiteSpace(stream.CaptureUrl))
            {
                success = await CaptureWithFfmpegAsync(stream.CaptureUrl, filePath);
            }

            AppendCaptureDebugLog(
                $"Capture stream {stream.CameraName} ({stream.Backend}) => {(success ? "ok" : "failed")} :: {filePath}");
            return new CaptureResult(stream.CameraName, filePath, success);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[capture] Exception for {stream.CameraName}: {ex.Message}");
            AppendCaptureDebugLog($"Capture exception for {stream.CameraName}: {ex}");
            return new CaptureResult(stream.CameraName, filePath, false);
        }
    }

    private static Dictionary<string, string> BuildCaptureFileMap(
        string outputDirectory,
        IReadOnlyList<VisibleStreamCaptureRequest> streams,
        string timestamp)
    {
        var fileNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var usedNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var stream in streams)
        {
            var region = SanitizeFileToken(stream.Region, uppercase: true);
            var cameraName = SanitizeFileToken(stream.CameraName, uppercase: false);
            var baseName = $"{region}_{cameraName}_{timestamp}";

            if (!usedNames.TryAdd(baseName, 0))
            {
                usedNames[baseName]++;
                baseName = $"{baseName}_{usedNames[baseName]}";
            }

            fileNames[stream.StreamId] = Path.Combine(outputDirectory, $"{baseName}.png");
        }

        return fileNames;
    }

    private static string ResolveCaptureOutputDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CoastalCommandCenter.csproj")))
            {
                return Path.Combine(directory.FullName, "captures");
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "captures");
    }

    private static string SanitizeFileToken(string? value, bool uppercase)
    {
        var source = string.IsNullOrWhiteSpace(value) ? "UNKNOWN" : value.Trim();
        var buffer = new char[source.Length];
        var index = 0;
        var lastWasSeparator = false;

        foreach (var ch in source)
        {
            var normalized = char.IsLetterOrDigit(ch) ? ch : '_';
            if (normalized == '_')
            {
                if (lastWasSeparator)
                {
                    continue;
                }

                lastWasSeparator = true;
                buffer[index++] = '_';
                continue;
            }

            lastWasSeparator = false;
            buffer[index++] = uppercase ? char.ToUpperInvariant(normalized) : normalized;
        }

        var token = new string(buffer, 0, index).Trim('_');
        if (string.IsNullOrWhiteSpace(token))
        {
            return "UNKNOWN";
        }

        return uppercase ? token.ToUpperInvariant() : token;
    }

    private static bool IsCaptureShortcut(KeyEventArgs e)
    {
        return e.Key == Key.S
            && e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
    }

    private static async Task<bool> CaptureWithFfmpegAsync(string sourceUrl, string filePath)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "/usr/bin/ffmpeg",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add("-y");
            startInfo.ArgumentList.Add("-loglevel");
            startInfo.ArgumentList.Add("error");
            startInfo.ArgumentList.Add("-i");
            startInfo.ArgumentList.Add(sourceUrl);
            startInfo.ArgumentList.Add("-frames:v");
            startInfo.ArgumentList.Add("1");
            startInfo.ArgumentList.Add("-update");
            startInfo.ArgumentList.Add("1");
            startInfo.ArgumentList.Add(filePath);

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                return false;
            }

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await process.WaitForExitAsync(timeoutCts.Token);
            return process.ExitCode == 0 && File.Exists(filePath);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[capture] ffmpeg fallback timed out.");
            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[capture] ffmpeg fallback failed: {ex.Message}");
            return false;
        }
    }

    private void ShowCaptureToast(int capturedCount, NotificationType type)
    {
        _notificationManager.Show(
            $"Captured {capturedCount} streams",
            type,
            TimeSpan.FromSeconds(3),
            onClick: null,
            onClose: null,
            classes: Array.Empty<string>());
        AppendCaptureDebugLog($"Toast requested: Captured {capturedCount} streams ({type}).");
    }

    private static void AppendCaptureDebugLog(string message)
    {
        try
        {
            File.AppendAllText(
                CaptureDebugLogPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Ignore logging failures.
        }
    }

    private void ApplyRequestedFullscreenMode(bool shouldBeFullscreen)
    {
        if (_isFullscreenTransitionInProgress || shouldBeFullscreen == _isFullscreenActive)
        {
            return;
        }

        _isFullscreenTransitionInProgress = true;
        try
        {
            if (shouldBeFullscreen)
            {
                EnterFullscreenPresentation();
            }
            else
            {
                ExitFullscreenPresentation();
            }

            _isFullscreenActive = shouldBeFullscreen;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Fullscreen transition failed: {ex.Message}");
            if (_mainViewModel != null && _mainViewModel.IsFullscreenMode != _isFullscreenActive)
            {
                _mainViewModel.IsFullscreenMode = _isFullscreenActive;
            }
        }
        finally
        {
            _isFullscreenTransitionInProgress = false;
            ReassertAllPopoutsTopmost();
        }
    }

    private void EnterFullscreenPresentation()
    {
        _restoreWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        _restoreSystemDecorations = SystemDecorations;
        _restorePosition = Position;
        _restoreWidth = Bounds.Width;
        _restoreHeight = Bounds.Height;

        WindowState = WindowState.Normal;

        // Use a borderless manual fullscreen instead of WindowState.FullScreen.
        // The native fullscreen path clips the top of this mixed Avalonia/CEF/video layout on Linux.
        SystemDecorations = SystemDecorations.None;

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null)
        {
            return;
        }

        var scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
        Width = screen.Bounds.Width / scale;
        Height = screen.Bounds.Height / scale;
        Position = screen.Bounds.Position;
    }

    private void ExitFullscreenPresentation()
    {
        WindowState = WindowState.Normal;
        SystemDecorations = _restoreSystemDecorations;

        // Restore cached bounds explicitly to preserve pre-fullscreen geometry.
        if (_restoreWidth > 0)
        {
            Width = _restoreWidth;
        }

        if (_restoreHeight > 0)
        {
            Height = _restoreHeight;
        }

        Position = _restorePosition;
        WindowState = _restoreWindowState == WindowState.FullScreen ? WindowState.Normal : _restoreWindowState;
    }

    private void ToggleFullscreenFromInput()
    {
        if (_mainViewModel == null)
        {
            return;
        }

        _mainViewModel.IsFullscreenMode = !_mainViewModel.IsFullscreenMode;
    }

    private void ExitFullscreenFromInput()
    {
        if (_mainViewModel == null || !_mainViewModel.IsFullscreenMode)
        {
            return;
        }

        _mainViewModel.IsFullscreenMode = false;
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;

        DetachViewModelEvents();
        DataContextChanged -= OnDataContextChanged;
        Closing -= OnClosing;
        KeyDown -= OnKeyDown;
        PropertyChanged -= OnWindowPropertyChanged;
        Activated -= OnWindowActivated;
        PositionChanged -= OnWindowPositionChanged;
        _mapView.LoadEnd -= MapView_OnLoadEnd;
        _mapView.ConsoleMessage -= MapView_OnConsoleMessage;
        _mapView.KeyDown -= OnKeyDown;
        _rightPanelGrid.KeyDown -= OnKeyDown;

        // Tear down Command Center view.
        _commandCenterView.MapScriptRequested -= OnCommandCenterMapScript;
        if (_commandCenterVm != null)
        {
            _commandCenterVm.FlyToRequested -= OnCommandCenterFlyTo;
            _commandCenterVm.Dispose();
        }
        _commandCenterView.Teardown();

        if (_cameraGrid != null)
        {
            DetachCameraGridEvents(_cameraGrid);
        }

        foreach (var window in EnumerateSecondaryWindows())
        {
            try
            {
                window.Close();
            }
            catch
            {
                // Ignore cleanup errors.
            }
        }
        _cameraGrid = null;
        _rightPanelGrid.TileCloseRequested -= RightPanelGrid_OnTileCloseRequested;
        _rightPanelGrid.Teardown();
        _mpvService.StopAll();

        _mapView.Dispose();
        TryShutdownDesktopLifetime();
    }

    private IEnumerable<Window> EnumerateSecondaryWindows()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.Windows.Where(window => !ReferenceEquals(window, this)).ToList();
        }

        return _cameraGrid != null ? [_cameraGrid] : [];
    }

    private void TryShutdownDesktopLifetime()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        // Explicit desktop shutdown guarantees full process exit after MainWindow cleanup.
        desktop.Shutdown();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty)
            return;

        if (!_isFullscreenTransitionInProgress && WindowState == WindowState.FullScreen)
        {
            _isFullscreenActive = true;
        }

        if (!_isFullscreenTransitionInProgress
            && _mainViewModel != null
            && _mainViewModel.IsFullscreenMode != _isFullscreenActive)
        {
            _mainViewModel.IsFullscreenMode = _isFullscreenActive;
        }

        var isMinimized = WindowState == WindowState.Minimized;
        if (_cameraGrid != null)
        {
            if (isMinimized)
            {
                _cameraGrid.Hide();
            }
            else if (!_cameraGrid.IsVisible && _cameraGrid.TileCount > 0)
            {
                _cameraGrid.Show();
                ReassertPopoutTopmost(_cameraGrid);
            }
        }

        if (!isMinimized)
        {
            ReassertAllPopoutsTopmost();
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        ReassertAllPopoutsTopmost();
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_cameraGrid is { IsVisible: true } grid)
        {
            MoveCameraGridFromMain(grid, ClampGridPosition(new PixelPoint(
                e.Point.X + _cameraGridOffset.X,
                e.Point.Y + _cameraGridOffset.Y)));
        }
    }

    private void OnCameraGridPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_isMovingGridFromMain || _cameraGrid == null)
            return;

        // Clamp the grid within the main window bounds when the user drags it.
        var clamped = ClampGridPosition(e.Point);
        if (clamped != e.Point)
        {
            MoveCameraGridFromMain(_cameraGrid, clamped);
        }

        UpdateCameraGridOffset();
    }

    private void MoveCameraGridFromMain(CameraGridWindow grid, PixelPoint position)
    {
        _isMovingGridFromMain = true;
        try
        {
            grid.Position = position;
        }
        finally
        {
            _isMovingGridFromMain = false;
        }
    }

    private PixelPoint ClampGridPosition(PixelPoint desired)
    {
        int mainX = Position.X;
        int mainY = Position.Y;
        int mainW = GetMainWindowPixelWidth();
        int mainH = GetMainWindowPixelHeight();
        int gridW = GetGridPixelWidth();
        int gridH = GetGridPixelHeight();

        int x = Math.Max(mainX, Math.Min(desired.X, mainX + mainW - gridW));
        int y = Math.Max(mainY, Math.Min(desired.Y, mainY + mainH - gridH));

        return new PixelPoint(x, y);
    }

    private int GetMainWindowPixelWidth()
    {
        return DipToPixels(Bounds.Width);
    }

    private int GetMainWindowPixelHeight()
    {
        return DipToPixels(Bounds.Height);
    }

    private int GetGridPixelWidth()
    {
        if (_cameraGrid == null) return 0;
        return DipToPixels(_cameraGrid.Bounds.Width);
    }

    private int GetGridPixelHeight()
    {
        if (_cameraGrid == null) return 0;
        return DipToPixels(_cameraGrid.Bounds.Height);
    }

    private int DipToPixels(double dip)
    {
        double scale = GetScreenScale();
        return (int)Math.Round(dip * scale);
    }

    private double GetScreenScale()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        return screen?.Scaling ?? 1.0;
    }

    private void ReassertAllPopoutsTopmost()
    {
        if (_cameraGrid != null)
            ReassertPopoutTopmost(_cameraGrid);
    }

    private static void ReassertPopoutTopmost(Window? window)
    {
        if (window == null) return;
        // Toggle off→on; many Linux WMs ignore a no-op Topmost=true assignment
        // and only re-stack the window when the value actually changes.
        window.Topmost = false;
        window.Topmost = true;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private sealed class MapPayload
    {
        public List<MapCameraDto> TrafficCameras { get; init; } = [];
        public List<MapCameraDto> HlsCameras { get; init; } = [];
        public List<MapFeedDto> LiveFeeds { get; init; } = [];
        public List<string> SelectedLiveFeedIds { get; init; } = [];
        public string? SelectedCameraId { get; init; }
        public bool IsLiveFeedMode { get; init; }
    }

    private sealed class MapCameraDto
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Location { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public double Lat { get; init; }
        public double Lng { get; init; }
        // Transtar snapshot camera ID — present on live traffic cameras so the
        // map popup can still show the still-image alongside the LIVE badge.
        public int? CamId { get; init; }
        // Direct HLS stream URL sent to the map for in-popup video playback.
        public string? HlsUrl { get; init; }

        public static MapCameraDto FromCamera(CameraItem camera)
        {
            var type = camera.Kind switch
            {
                CameraKind.TxDot => "txdot",
                CameraKind.Transtar => "transtar",
                CameraKind.Hls => "hls",
                CameraKind.Youtube => "youtube",
                _ => "unknown"
            };

            return new MapCameraDto
            {
                Id = camera.UniqueId,
                Name = camera.Name,
                Location = camera.Location,
                Lat = camera.Lat,
                Lng = camera.Lng,
                Type = type,
                CamId = camera.TranstarCamId,
                HlsUrl = camera.StreamUrl
            };
        }
    }

    private sealed class MapFeedDto
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public double Lat { get; init; }
        public double Lng { get; init; }
    }

    private sealed record CaptureResult(string StreamName, string FilePath, bool Success);
}
