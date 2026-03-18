using System.Collections.ObjectModel;
using System.Timers;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CoastalCommandCenter.Models;
using CoastalCommandCenter.Services;
using Timer = System.Timers.Timer;

namespace CoastalCommandCenter.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    public const int MaxSelectedFeeds = 6;

    private readonly DataService _dataService;
    private readonly YtDlpService _ytdlpService;

    private bool _isBulkUpdatingSelection;
    private int _selectionSequence;
    private bool _rightPanelDiagnosticsInitialized;

    private List<TrafficCamera> _rawTrafficCams = [];
    private List<HlsCamera> _rawHlsCams = [];
    private List<LiveFeed> _rawLiveFeeds = [];
    private List<CameraItem> _cachedMapCameras = [];
    private CancellationTokenSource? _settingsDebounceCts;

    private DispatcherTimer? _clockTimer;
    private Timer? _cycleTimer;
    private Timer? _refreshTimer;
    private Timer? _snapshotRefreshTimer;
    private int _refreshCountdown = 180;
    private int _cycleIndex;
    private CameraItem? _activeSnapshotCamera;

    [ObservableProperty] private string _currentTime = "--:--:--";
    [ObservableProperty] private int _cameraCount;
    [ObservableProperty] private int _hlsCount;
    [ObservableProperty] private string _refreshTimerText = "180s";
    [ObservableProperty] private bool _isLiveFeedMode = true;
    [ObservableProperty] private bool _isCycleActive;
    [ObservableProperty] private bool _isFeedSelectorOpen;
    [ObservableProperty] private bool _isAlprEnabled;
    [ObservableProperty] private bool _isNordTheme;
    [ObservableProperty] private bool _isRadioPanelOpen;
    [ObservableProperty] private string _panelTitle = "◢ LIVE TRAFFIC CAMS";
    [ObservableProperty] private string _cycleButtonText = "CYCLE OFF";
    [ObservableProperty] private bool _isFullscreenMode;
    [ObservableProperty] private bool _isCommandCenterView;
    [ObservableProperty] private bool _ytDlpAvailable;
    [ObservableProperty] private string? _feedSelectionWarning;
    [ObservableProperty] private int _selectedFeedCount;
    [ObservableProperty] private bool _isSnapshotOverlayVisible;
    [ObservableProperty] private string _snapshotOverlayTitle = string.Empty;
    [ObservableProperty] private string? _snapshotOverlayImageUrl;
    [ObservableProperty] private string _rightPanelDiagnosticsStatus = "Diagnostics ready.";

    [ObservableProperty] private CameraItem? _selectedCamera;

    public ObservableCollection<CameraItem> LeftPanelCameras { get; } = [];
    /// <summary>Cameras grouped for display in the left panel. Rebuilt by <see cref="PopulateLeftPanel"/>.</summary>
    public ObservableCollection<CameraGroupViewModel> LeftPanelGroups { get; } = [];
    public ObservableCollection<LiveFeedSelectorItem> FeedSelectorItems { get; } = [];
    public ObservableCollection<LiveFeedSelectorItem> SelectedFeedItems { get; } = [];
    public ObservableCollection<LiveFeedCityGroupViewModel> LiveFeedCityGroups { get; } = [];
    public ObservableCollection<StateTabViewModel> StateTabs { get; } = [];
    [ObservableProperty] private string _selectedState = "Texas";
    [ObservableProperty] private bool _hasMultipleStates;

    public MainViewModel(DataService dataService, YtDlpService ytdlpService)
    {
        _dataService = dataService;
        _ytdlpService = ytdlpService;

        YtDlpAvailable = YtDlpService.IsAvailable();
        if (!YtDlpAvailable)
        {
            Console.WriteLine("⚠ yt-dlp not found. YouTube feeds may fail until yt-dlp is installed.");
        }

        LoadAllData();
        InitTimers();
    }

    private void LoadAllData()
    {
        var sw = PerfLog.Begin("LoadAllData");

        _rawTrafficCams = _dataService.LoadTrafficCameras()
            .OrderBy(c => c.Location).ThenBy(c => c.Name).ToList();

        _rawHlsCams = _dataService.LoadHlsCameras()
            .OrderBy(c => c.Location).ThenBy(c => c.Name).ToList();

        _rawLiveFeeds = _dataService.LoadLiveFeeds();

        CameraCount = _rawHlsCams.Count;
        HlsCount = _rawHlsCams.Count;

        _cachedMapCameras = BuildAllMapCameras();

        PopulateLeftPanel();
        InitializeFeedSelector();

        PerfLog.End("LoadAllData", sw);
    }

    private void PopulateLeftPanel()
    {
        LeftPanelCameras.Clear();

        PanelTitle = "◢ LIVE TRAFFIC CAMS";
        foreach (var cam in _rawHlsCams)
        {
            LeftPanelCameras.Add(CameraItem.FromHls(cam));
        }

        RebuildLeftPanelGroups();
    }

    private void RebuildLeftPanelGroups()
    {
        // Preserve expanded/collapsed state across rebuilds.
        var expandedState = LeftPanelGroups.ToDictionary(
            g => g.GroupKey,
            g => g.IsExpanded,
            StringComparer.OrdinalIgnoreCase);

        LeftPanelGroups.Clear();

        var groups = LeftPanelCameras
            .GroupBy(c => c.GroupKey, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var vm = new CameraGroupViewModel(group.Key)
            {
                IsExpanded = !expandedState.TryGetValue(group.Key, out var wasExpanded) || wasExpanded
            };
            foreach (var cam in group)
            {
                vm.Cameras.Add(cam);
            }
            LeftPanelGroups.Add(vm);
        }
    }

    private void InitializeFeedSelector()
    {
        FeedSelectorItems.Clear();
        _selectionSequence = 0;

        // Always start with one preferred stream on app launch.
        var selectedIds = BuildStartupSelectedIds();

        if (selectedIds.Count == 0)
        {
            selectedIds = new HashSet<string>(
                _rawLiveFeeds.Take(1).Select(f => f.Id),
                StringComparer.OrdinalIgnoreCase);
        }

        _isBulkUpdatingSelection = true;
        for (var i = 0; i < _rawLiveFeeds.Count; i++)
        {
            var feed = _rawLiveFeeds[i];
            var item = new LiveFeedSelectorItem
            {
                Feed = feed,
                SortOrder = i
            };

            item.SelectionChanged += OnFeedSelectionChanged;
            if (selectedIds.Contains(feed.Id))
            {
                item.SetSelectedSilently(true, ++_selectionSequence);
            }
            else
            {
                item.SetSelectedSilently(false);
            }
            FeedSelectorItems.Add(item);
        }

        _isBulkUpdatingSelection = false;

        BuildStateTabs();
        BuildCityGroups();
        SyncSelectedTilesWithSelection(startPlayback: false);
    }

    private HashSet<string> BuildStartupSelectedIds()
    {
        var savedIds = _dataService.LoadSettings().SelectedLiveFeedIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Take(MaxSelectedFeeds)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        savedIds.IntersectWith(_rawLiveFeeds.Select(feed => feed.Id));
        if (savedIds.Count > 0)
        {
            return savedIds;
        }

        var preferredCauseway = _rawLiveFeeds.FirstOrDefault(feed =>
            feed.Name.Contains("Galveston Causeway", StringComparison.OrdinalIgnoreCase) ||
            feed.Id.Contains("causeway", StringComparison.OrdinalIgnoreCase));

        var fallback = preferredCauseway
            ?? _rawLiveFeeds.FirstOrDefault(feed => feed.IsHls && !string.IsNullOrWhiteSpace(feed.Url))
            ?? _rawLiveFeeds.FirstOrDefault(feed => !string.IsNullOrWhiteSpace(feed.Url));

        return fallback == null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>([fallback.Id], StringComparer.OrdinalIgnoreCase);
    }

    private void BuildStateTabs()
    {
        StateTabs.Clear();

        var states = FeedSelectorItems
            .Select(item => item.State)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => !string.Equals(s, "Texas", StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (states.Count == 0)
        {
            states.Add("Texas");
        }

        if (!states.Any(s => string.Equals(s, SelectedState, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedState = states[0];
        }

        foreach (var state in states)
        {
            StateTabs.Add(new StateTabViewModel
            {
                State = state,
                IsActive = string.Equals(state, SelectedState, StringComparison.OrdinalIgnoreCase)
            });
        }

        HasMultipleStates = StateTabs.Count > 1;
    }

    [RelayCommand]
    private void SelectStateTab(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return;
        }

        SelectedState = state;
        foreach (var tab in StateTabs)
        {
            tab.IsActive = string.Equals(tab.State, state, StringComparison.OrdinalIgnoreCase);
        }

        BuildCityGroups();
    }

    private void BuildCityGroups()
    {
        LiveFeedCityGroups.Clear();

        var filtered = FeedSelectorItems
            .Where(item => string.Equals(item.State, SelectedState, StringComparison.OrdinalIgnoreCase));

        var groups = filtered
            .GroupBy(item => item.City, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var cityGroup = new LiveFeedCityGroupViewModel
            {
                City = group.Key
            };

            foreach (var item in group.OrderBy(f => f.SortOrder))
            {
                cityGroup.Feeds.Add(item);
            }

            LiveFeedCityGroups.Add(cityGroup);
        }

        ApplyFeedSelectorGroupExpansion();
    }

    private void ApplyFeedSelectorGroupExpansion()
    {
        if (LiveFeedCityGroups.Count == 0)
        {
            return;
        }

        var expandedAny = false;
        foreach (var group in LiveFeedCityGroups)
        {
            var shouldExpand = group.Feeds.Any(item => item.IsSelected);
            group.IsExpanded = shouldExpand;
            expandedAny |= shouldExpand;
        }

        if (!expandedAny)
        {
            LiveFeedCityGroups[0].IsExpanded = true;
        }
    }


    [RelayCommand]
    private void SelectCamera(CameraItem? camera)
    {
        if (camera == null)
        {
            return;
        }

        SelectedCamera = camera;
        MapFlyToRequested?.Invoke(this, (camera.Lat, camera.Lng));

        // Live cameras (HLS/YouTube) always open in the camera grid window,
        // even if they originate from traffic-cameras.json.
        if (camera.IsLive)
        {
            HideSnapshotOverlay();
            CameraPopoutRequested?.Invoke(this, camera);
            return;
        }

        // Static traffic cameras show the snapshot overlay on the map.
        if (camera.Source == CameraSource.LeftTraffic)
        {
            StartSnapshotOverlay(camera);
            return;
        }

        HideSnapshotOverlay();
        CameraPopoutRequested?.Invoke(this, camera);
    }

    [RelayCommand]
    private void ToggleCycle()
    {
        IsCycleActive = !IsCycleActive;

        if (IsCycleActive)
        {
            if (LeftPanelCameras.Count == 0)
            {
                IsCycleActive = false;
                return;
            }

            _cycleIndex = SelectedCamera != null
                ? Math.Max(0, LeftPanelCameras.ToList().FindIndex(c => c.UniqueId == SelectedCamera.UniqueId))
                : 0;

            if (SelectedCamera == null)
            {
                SelectCamera(LeftPanelCameras[0]);
            }

            var intervalMs = IsLiveFeedMode ? 30000 : 20000;
            _cycleTimer = new Timer(intervalMs);
            _cycleTimer.Elapsed += OnCycleTick;
            _cycleTimer.Start();
        }
        else
        {
            _cycleTimer?.Stop();
            _cycleTimer?.Dispose();
            _cycleTimer = null;
        }
    }

    partial void OnIsCycleActiveChanged(bool value)
    {
        CycleButtonText = value ? "CYCLE ON" : "CYCLE OFF";
    }

    private void OnCycleTick(object? sender, ElapsedEventArgs e)
    {
        if (LeftPanelCameras.Count == 0)
        {
            return;
        }

        _cycleIndex = (_cycleIndex + 1) % LeftPanelCameras.Count;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectCamera(LeftPanelCameras[_cycleIndex]));
    }

    [RelayCommand]
    private void ToggleFeedSelector()
    {
        IsFeedSelectorOpen = !IsFeedSelectorOpen;
    }

    [RelayCommand]
    private void SelectAllFeeds()
    {
        _isBulkUpdatingSelection = true;
        _selectionSequence = 0;
        for (var i = 0; i < FeedSelectorItems.Count; i++)
        {
            var shouldSelect = i < MaxSelectedFeeds;
            FeedSelectorItems[i].SetSelectedSilently(shouldSelect, shouldSelect ? ++_selectionSequence : null);
        }
        _isBulkUpdatingSelection = false;

        FeedSelectionWarning = null;
        SyncSelectedTilesWithSelection();
    }

    [RelayCommand]
    private void ClearSelectedFeeds()
    {
        _isBulkUpdatingSelection = true;
        foreach (var item in FeedSelectorItems)
        {
            item.SetSelectedSilently(false);
        }
        _isBulkUpdatingSelection = false;

        FeedSelectionWarning = null;
        SyncSelectedTilesWithSelection();
    }

    [RelayCommand]
    private void ToggleAlprLayer()
    {
        IsAlprEnabled = !IsAlprEnabled;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsNordTheme = !IsNordTheme;
    }

    [RelayCommand]
    private void ToggleRadioPanel()
    {
        IsRadioPanelOpen = !IsRadioPanelOpen;
    }

    [RelayCommand]
    private void ToggleFullscreen()
    {
        IsFullscreenMode = !IsFullscreenMode;
    }

    [RelayCommand]
    private void ToggleView()
    {
        IsCommandCenterView = !IsCommandCenterView;
    }

    [RelayCommand(CanExecute = nameof(CanExitFullscreen))]
    private void ExitFullscreen()
    {
        if (IsFullscreenMode)
        {
            IsFullscreenMode = false;
        }
    }

    private void OnFeedSelectionChanged(object? sender, EventArgs e)
    {
        if (_isBulkUpdatingSelection || sender is not LiveFeedSelectorItem changedItem)
        {
            return;
        }

        if (changedItem.IsSelected && FeedSelectorItems.Count(i => i.IsSelected) > MaxSelectedFeeds)
        {
            _isBulkUpdatingSelection = true;
            changedItem.SetSelectedSilently(false);
            _isBulkUpdatingSelection = false;

            FeedSelectionWarning = $"You can select up to {MaxSelectedFeeds} feeds.";
            return;
        }

        if (changedItem.IsSelected)
        {
            changedItem.SetSelectionSequence(++_selectionSequence);
        }
        else
        {
            changedItem.SetSelectionSequence(0);
        }

        FeedSelectionWarning = null;
        SyncSelectedTilesWithSelection();
    }

    public void InitializeRightPanelDiagnosticsOnViewLoad()
    {
        if (_rightPanelDiagnosticsInitialized)
        {
            return;
        }

        _rightPanelDiagnosticsInitialized = true;
        if (!FeedSelectorItems.Any(IsValidSelectableFeed))
        {
            RightPanelDiagnosticsStatus = "No valid live-feeds entries available.";
            Console.WriteLine("[RIGHT-PANEL] No playable feeds found in live-feeds.");
            return;
        }

        RightPanelDiagnosticsStatus = $"Inline grid ready for {SelectedFeedCount} selected feed(s).";
        Console.WriteLine($"[RIGHT-PANEL] Inline grid sync requested on view load for {SelectedFeedCount} selected feed(s).");
        SyncSelectedTilesWithSelection(startPlayback: false);
    }

    private void SyncSelectedTilesWithSelection(bool startPlayback = false)
    {
        var selectedItems = FeedSelectorItems
            .Where(i => i.IsSelected)
            .OrderBy(i => i.SortOrder)
            .Take(MaxSelectedFeeds)
            .ToList();

        SelectedFeedItems.Clear();
        foreach (var selectedItem in selectedItems)
        {
            SelectedFeedItems.Add(selectedItem);
        }

        if (selectedItems.Count > 0)
        {
            if (startPlayback)
            {
                RightPanelDiagnosticsStatus = $"Loading {selectedItems.Count} selected feed(s) in inline grid...";
            }
            else
            {
                RightPanelDiagnosticsStatus = $"Prepared {selectedItems.Count} selected feed(s) for inline grid.";
            }
        }
        else
        {
            RightPanelDiagnosticsStatus = "No live feed selected.";
        }

        SelectedFeedCount = selectedItems.Count;
        PersistSelectedFeedIds(selectedItems.Select(item => item.Feed.Id));
        LiveFeedSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsValidSelectableFeed(LiveFeedSelectorItem item)
    {
        return !string.IsNullOrWhiteSpace(item.Feed.Url);
    }

    private void PersistSelectedFeedIds(IEnumerable<string> selectedIds)
    {
        var ids = selectedIds.ToList();

        // Debounce: cancel any pending write and schedule a new one after 1s.
        // This prevents rapid-fire disk writes when the user clicks multiple checkboxes.
        _settingsDebounceCts?.Cancel();
        _settingsDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _settingsDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1000, cts.Token);
                var settings = new AppSettings { SelectedLiveFeedIds = ids };
                _dataService.SaveSettings(settings);
            }
            catch (OperationCanceledException)
            {
                // Debounce cancelled by a newer invocation — expected.
            }
        }, cts.Token);
    }

    partial void OnIsFeedSelectorOpenChanged(bool value)
    {
        if (value)
        {
            ApplyFeedSelectorGroupExpansion();
        }
    }

    public bool TrySelectCameraById(string cameraId)
    {
        if (string.IsNullOrWhiteSpace(cameraId))
        {
            return false;
        }

        var camera = LeftPanelCameras.FirstOrDefault(c => c.UniqueId == cameraId);
        if (camera == null)
        {
            return false;
        }

        SelectCamera(camera);
        return true;
    }

    public bool FocusFeedById(string feedId)
    {
        if (string.IsNullOrWhiteSpace(feedId))
        {
            return false;
        }

        var selectorItem = FeedSelectorItems.FirstOrDefault(i => i.Feed.Id == feedId);
        if (selectorItem == null)
        {
            return false;
        }

        if (!selectorItem.IsSelected)
        {
            if (FeedSelectorItems.Count(i => i.IsSelected) >= MaxSelectedFeeds)
            {
                FeedSelectionWarning = $"You can select up to {MaxSelectedFeeds} feeds.";
                return false;
            }

            selectorItem.IsSelected = true;
        }

        IsFeedSelectorOpen = true;
        return true;
    }

    [RelayCommand]
    private void RemoveFeedFromSelection(string? feedId)
    {
        if (string.IsNullOrWhiteSpace(feedId))
        {
            return;
        }

        var selectorItem = FeedSelectorItems.FirstOrDefault(
            item => string.Equals(item.Feed.Id, feedId, StringComparison.OrdinalIgnoreCase));

        if (selectorItem is { IsSelected: true })
        {
            selectorItem.IsSelected = false;
        }
    }

    partial void OnIsFullscreenModeChanged(bool value)
    {
        ExitFullscreenCommand.NotifyCanExecuteChanged();
    }

    private bool CanExitFullscreen() => IsFullscreenMode;

    private void InitTimers()
    {
        // DispatcherTimer fires on the UI thread, avoiding cross-thread
        // PropertyChanged issues that System.Timers.Timer would cause.
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var chicagoTz = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        _clockTimer.Tick += (_, _) =>
        {
            var chicago = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, chicagoTz);
            CurrentTime = chicago.ToString("M/d/yyyy  HH:mm:ss");

            _refreshCountdown--;
            if (_refreshCountdown <= 0)
            {
                _refreshCountdown = 180;
            }
            RefreshTimerText = $"{_refreshCountdown}s";
        };
        _clockTimer.Start();

        // Cache TTL is 10 minutes — purging every 2 minutes is sufficient.
        _refreshTimer = new Timer(120_000);
        _refreshTimer.Elapsed += (_, _) => _ytdlpService.PurgeExpiredCache();
        _refreshTimer.Start();
    }

    [RelayCommand]
    private void CloseSnapshotOverlay()
    {
        HideSnapshotOverlay();
    }

    private void StartSnapshotOverlay(CameraItem camera)
    {
        _activeSnapshotCamera = camera;
        SnapshotOverlayTitle = camera.Name;
        IsSnapshotOverlayVisible = true;

        RefreshSnapshotOverlay();

        _snapshotRefreshTimer?.Stop();
        _snapshotRefreshTimer?.Dispose();
        _snapshotRefreshTimer = new Timer(180_000); // 3 minutes to match TranStar snapshot cadence.
        _snapshotRefreshTimer.Elapsed += (_, _) => Dispatcher.UIThread.Post(RefreshSnapshotOverlay);
        _snapshotRefreshTimer.Start();
    }

    private void RefreshSnapshotOverlay()
    {
        if (_activeSnapshotCamera == null)
        {
            return;
        }

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SnapshotOverlayImageUrl = _activeSnapshotCamera.BuildSnapshotUrl(timestamp);
    }

    private void HideSnapshotOverlay()
    {
        _snapshotRefreshTimer?.Stop();
        _snapshotRefreshTimer?.Dispose();
        _snapshotRefreshTimer = null;

        _activeSnapshotCamera = null;
        SnapshotOverlayImageUrl = null;
        SnapshotOverlayTitle = string.Empty;
        IsSnapshotOverlayVisible = false;
    }

    public async Task<IReadOnlyList<VisibleStreamCaptureRequest>> EnumerateVisibleStreamCapturesAsync(
        IReadOnlyList<CameraItem> visibleLeftLiveCameras)
    {
        var requests = new List<VisibleStreamCaptureRequest>();

        foreach (var selectedFeed in FeedSelectorItems
                     .Where(item => item.IsSelected)
                     .OrderBy(item => item.SortOrder)
                     .Select(item => item.Feed))
        {
            if (selectedFeed.IsYoutube)
            {
                var resolvedYoutubeUrl = await ResolveCaptureUrlAsync(selectedFeed);
                requests.Add(new VisibleStreamCaptureRequest(
                    selectedFeed.Id,
                    GetFeedRegion(selectedFeed),
                    selectedFeed.Name,
                    StreamCaptureBackend.Mpv,
                    resolvedYoutubeUrl,
                    selectedFeed.Id));
                continue;
            }

            requests.Add(new VisibleStreamCaptureRequest(
                selectedFeed.Id,
                GetFeedRegion(selectedFeed),
                selectedFeed.Name,
                StreamCaptureBackend.Vlc,
                selectedFeed.Url,
                null));
        }

        foreach (var camera in visibleLeftLiveCameras.Where(camera => camera.IsLive))
        {
            requests.Add(new VisibleStreamCaptureRequest(
                camera.UniqueId,
                GetCameraRegion(camera),
                camera.Name,
                StreamCaptureBackend.Vlc,
                camera.StreamUrl,
                null));
        }

        return requests;
    }

    public event EventHandler<CameraItem>? CameraPopoutRequested;
    public event EventHandler<(double Lat, double Lng)>? MapFlyToRequested;
    public event EventHandler? LiveFeedSelectionChanged;

    public IReadOnlyList<CameraItem> AllMapCameras => _cachedMapCameras;

    private List<CameraItem> BuildAllMapCameras()
    {
        return _rawTrafficCams.Select(CameraItem.FromTraffic)
            .Concat(_rawHlsCams.Select(CameraItem.FromHls))
            .Concat(_rawLiveFeeds.Where(f => f.Lat.HasValue && f.Lng.HasValue).Select(CameraItem.FromLiveFeed))
            .ToList();
    }

    public void Dispose()
    {
        _clockTimer?.Stop();
        _cycleTimer?.Dispose();
        _refreshTimer?.Dispose();
        _snapshotRefreshTimer?.Dispose();
        _settingsDebounceCts?.Cancel();
        _settingsDebounceCts?.Dispose();

        foreach (var selectorItem in FeedSelectorItems)
        {
            selectorItem.SelectionChanged -= OnFeedSelectionChanged;
        }

        GC.SuppressFinalize(this);
    }

    private static string GetCameraRegion(CameraItem camera)
    {
        if (camera.Source == CameraSource.LeftHls && !string.IsNullOrWhiteSpace(camera.GroupKey))
        {
            return camera.GroupKey;
        }

        if (!string.IsNullOrWhiteSpace(camera.Location))
        {
            return camera.Location;
        }

        return camera.GroupKey;
    }

    private static string GetFeedRegion(LiveFeed feed)
    {
        if (!string.IsNullOrWhiteSpace(feed.City))
        {
            return feed.City;
        }

        return string.IsNullOrWhiteSpace(feed.Type) ? "LIVE" : feed.Type;
    }

    private async Task<string?> ResolveCaptureUrlAsync(LiveFeed feed)
    {
        if (feed.IsHls)
        {
            return feed.Url;
        }

        var result = await _ytdlpService.ResolveStreamUrlAsync(feed.Url);
        return result.Success ? result.DirectUrl : null;
    }
}

public enum StreamCaptureBackend
{
    Vlc,
    Mpv
}

public sealed record VisibleStreamCaptureRequest(
    string StreamId,
    string Region,
    string CameraName,
    StreamCaptureBackend Backend,
    string? CaptureUrl,
    string? MpvFeedId);

public partial class LiveFeedSelectorItem : ObservableObject
{
    private bool _suppressSelectionChanged;

    public required LiveFeed Feed { get; init; }
    public required int SortOrder { get; init; }

    public string City => string.IsNullOrWhiteSpace(Feed.City) ? "Unknown" : Feed.City.Trim();
    public string State => string.IsNullOrWhiteSpace(Feed.State) ? "Texas" : Feed.State.Trim();
    public string FeedTypeLabel => Feed.IsYoutube ? "YouTube" : Feed.IsHls ? "HLS" : Feed.Type;
    public string DiagnosticsDisplay => $"{Feed.Name} ({FeedTypeLabel})";
    public int SelectionSequence { get; private set; }

    [ObservableProperty] private bool _isSelected;

    public event EventHandler? SelectionChanged;

    public void SetSelectedSilently(bool isSelected, int? selectionSequence = null)
    {
        _suppressSelectionChanged = true;
        IsSelected = isSelected;
        _suppressSelectionChanged = false;

        if (selectionSequence.HasValue)
        {
            SelectionSequence = selectionSequence.Value;
        }
        else if (!isSelected)
        {
            SelectionSequence = 0;
        }
    }

    public void SetSelectionSequence(int selectionSequence)
    {
        SelectionSequence = selectionSequence;
    }

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppressSelectionChanged)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

public partial class LiveFeedCityGroupViewModel : ObservableObject
{
    public required string City { get; init; }
    public ObservableCollection<LiveFeedSelectorItem> Feeds { get; } = [];

    [ObservableProperty]
    private bool _isExpanded = true;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

public partial class StateTabViewModel : ObservableObject
{
    public required string State { get; init; }

    [ObservableProperty]
    private bool _isActive;
}
