using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using CoastalCommandCenter.Models;
using CoastalCommandCenter.Services;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;

namespace CoastalCommandCenter.Views;

/// <summary>
/// A single OS window that hosts all camera tiles in a managed grid layout.
/// Cameras are added/removed at runtime; the layout reflows automatically.
/// The window is draggable via its title bar as a single unit.
/// </summary>
public partial class CameraGridWindow : Window
{
    private const double TitleBarHeight = 30;

    private readonly VlcPlayerService  _vlcService;
    private readonly MpvPlayerService  _mpvService;
    private readonly Canvas            _canvas;
    private readonly TextBlock         _titleText;

    // Ordered list of active tiles.
    private readonly List<CameraGridTile> _tiles = [];

    // Drag state (title-bar drag moves the whole window).
    private bool   _isDragging;
    private Point  _dragStartPointer;   // pointer position relative to window when drag began
    private PixelPoint _dragStartWindowPos;
    private double _dragScale;          // cached screen scaling during drag

    // Fullscreen state.
    private bool          _isFullscreen;
    private PixelPoint    _restorePos;
    private double        _restoreW;
    private double        _restoreH;

    public event EventHandler? CaptureShortcutPressed;

    // ──────────────────────────────────────────────────────────────────────────
    // Construction
    // ──────────────────────────────────────────────────────────────────────────

    // Public parameterless ctor keeps runtime XAML loading/designer tooling happy.
    public CameraGridWindow() : this(new VlcPlayerService(), new MpvPlayerService())
    {
    }

    public CameraGridWindow(VlcPlayerService vlcService, MpvPlayerService mpvService)
    {
        _vlcService = vlcService;
        _mpvService = mpvService;

        InitializeComponent();

        _canvas    = this.FindControl<Canvas>("CameraCanvas")    ?? throw new InvalidOperationException("CameraCanvas not found.");
        _titleText = this.FindControl<TextBlock>("GridTitleText") ?? throw new InvalidOperationException("GridTitleText not found.");

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        SizeChanged += OnSizeChanged;
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => Reflow();

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    // ──────────────────────────────────────────────────────────────────────────
    // Public API — called by MainWindow
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>Number of camera tiles currently shown.</summary>
    public int TileCount => _tiles.Count;

    public IReadOnlyList<CameraItem> GetVisibleCameras() =>
        _tiles.Select(tile => tile.Camera).ToList();

    /// <summary>Returns <see langword="true"/> if a tile for <paramref name="uniqueId"/> already exists.</summary>
    public bool HasCamera(string uniqueId) =>
        _tiles.Any(t => t.Camera.UniqueId == uniqueId);

    /// <summary>
    /// Adds a camera tile to the grid, then reflows all tiles.
    /// No-op if a tile for this camera is already present.
    /// </summary>
    public void AddCamera(CameraItem camera)
    {
        if (HasCamera(camera.UniqueId))
        {
            // Bring focus to existing tile (visual pulse optional).
            return;
        }

        var tile = new CameraGridTile(camera, _vlcService, _mpvService);
        tile.CloseRequested += Tile_OnCloseRequested;
        _tiles.Add(tile);
        _canvas.Children.Add(tile);

        Reflow();
        UpdateTitle();
    }

    /// <summary>
    /// Removes the tile for <paramref name="uniqueId"/> and reflows remaining tiles.
    /// Hides the window when the last tile is removed.
    /// </summary>
    public void RemoveCamera(string uniqueId)
    {
        var tile = _tiles.FirstOrDefault(t => t.Camera.UniqueId == uniqueId);
        if (tile == null) return;

        tile.CloseRequested -= Tile_OnCloseRequested;
        tile.Teardown();
        _tiles.Remove(tile);
        _canvas.Children.Remove(tile);

        if (_tiles.Count == 0)
        {
            Hide();
        }
        else
        {
            Reflow();
            UpdateTitle();
        }
    }

    /// <summary>Tears down and removes all tiles, then hides the window.</summary>
    public void CloseAll()
    {
        foreach (var tile in _tiles.ToList())
        {
            tile.CloseRequested -= Tile_OnCloseRequested;
            tile.Teardown();
        }

        _tiles.Clear();
        _canvas.Children.Clear();
        Hide();
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Layout
    // ──────────────────────────────────────────────────────────────────────────

    private void Reflow()
    {
        var rects = CameraGridManager.CalculateLayout(_tiles.Count);

        // Use Bounds (actual rendered size) — canvas has no explicit Width/Height,
        // it stretches to fill the window's content area via the Grid row definition.
        double canvasW = _canvas.Bounds.Width;
        double canvasH = _canvas.Bounds.Height;
        if (canvasW <= 0 || canvasH <= 0) return;

        double scaleX = canvasW / CameraGridManager.GridWidth;
        double scaleY = canvasH / CameraGridManager.GridHeight;

        for (int i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            var r    = i < rects.Count ? rects[i] : rects[^1];

            double x = r.X * scaleX;
            double y = r.Y * scaleY;
            double w = r.Width  * scaleX;
            double h = r.Height * scaleY;

            Canvas.SetLeft(tile, x);
            Canvas.SetTop(tile,  y);
            tile.Width  = w;
            tile.Height = h;
        }
    }

    private void UpdateTitle()
    {
        _titleText.Text = $"◢ CAMERA GRID  [{_tiles.Count} camera{(_tiles.Count == 1 ? "" : "s")}]";
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Tile events
    // ──────────────────────────────────────────────────────────────────────────

    private void Tile_OnCloseRequested(object? sender, string uniqueId)
    {
        RemoveCamera(uniqueId);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Title-bar drag (moves the OS window)
    // ──────────────────────────────────────────────────────────────────────────

    private void TitleBar_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _isDragging         = true;
        _dragStartPointer   = e.GetPosition(this);
        _dragStartWindowPos = Position;
        // Cache screen scaling once on press to avoid per-move lookup.
        var screen = Screens.ScreenFromWindow(this);
        _dragScale = screen?.Scaling ?? 1.0;
        e.Pointer.Capture((IInputElement?)sender);
        e.Handled = true;
    }

    private void TitleBar_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging) return;

        var current = e.GetPosition(this);
        var delta   = current - _dragStartPointer;

        var newX = _dragStartWindowPos.X + (int)Math.Round(delta.X * _dragScale);
        var newY = _dragStartWindowPos.Y + (int)Math.Round(delta.Y * _dragScale);

        Position = new PixelPoint(newX, newY);
        e.Handled = true;
    }

    private void TitleBar_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Fullscreen
    // ──────────────────────────────────────────────────────────────────────────

    private void FullscreenButton_OnClick(object? sender, RoutedEventArgs e) => ToggleFullscreen();
    private void CloseButton_OnClick(object? sender, RoutedEventArgs e)      => CloseAll();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.S
            && e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            CaptureShortcutPressed?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; }
        if (e.Key == Key.Escape && _isFullscreen) { ExitFullscreen(); e.Handled = true; }
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen) ExitFullscreen();
        else               EnterFullscreen();
    }

    private void EnterFullscreen()
    {
        _restorePos = Position;
        _restoreW   = Width;
        _restoreH   = Height;

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null) return;

        double scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
        double sw    = screen.Bounds.Width  / scale;
        double sh    = screen.Bounds.Height / scale;

        Width    = sw;
        Height   = sh;
        Position = screen.Bounds.Position;

        _isFullscreen = true;
        // Reflow fires automatically via SizeChanged.
    }

    private void ExitFullscreen()
    {
        Width    = _restoreW;
        Height   = _restoreH;
        Position = _restorePos;

        _isFullscreen = false;
        // Reflow fires automatically via SizeChanged.
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Cleanup
    // ──────────────────────────────────────────────────────────────────────────

    protected override void OnClosed(EventArgs e)
    {
        SizeChanged -= OnSizeChanged;

        foreach (var tile in _tiles)
            tile.Teardown();

        _tiles.Clear();
        base.OnClosed(e);
    }
}

// ══════════════════════════════════════════════════════════════════════════════
// CameraGridTile — one camera cell inside the canvas
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>
/// A self-contained camera tile: VideoView + title bar with close button.
/// Sized and positioned entirely by <see cref="CameraGridWindow"/>.
/// </summary>
internal sealed class CameraGridTile : Panel
{
    public event EventHandler<string>? CloseRequested;

    public CameraItem Camera { get; }

    private readonly VlcPlayerService  _vlcService;
    private readonly MpvPlayerService  _mpvService;
    private readonly VideoView?        _videoView;
    private readonly MpvVideoHost?     _mpvHost;
    private readonly TextBlock         _title;
    private readonly Border            _errorOverlay;
    private readonly TextBlock         _errorText;
    private readonly bool              _usesMpv;
    private MediaPlayer?               _player;

    private const double TileHeaderHeight = 24;

    public CameraGridTile(CameraItem camera, VlcPlayerService vlcService, MpvPlayerService mpvService)
    {
        Camera      = camera;
        _vlcService = vlcService;
        _mpvService = mpvService;
        _usesMpv    = camera.Kind == CameraKind.Youtube;

        Background = Brushes.Black;
        ClipToBounds = true;

        // ── Header bar ──
        var header = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC161B22")),
            Height     = TileHeaderHeight,
            VerticalAlignment = VerticalAlignment.Top
        };

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        _title = new TextBlock
        {
            FontSize          = 10,
            Foreground        = new SolidColorBrush(Color.Parse("#81A1C1")),
            FontWeight        = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin            = new Thickness(6, 0),
            Text              = camera.Name,
            TextTrimming      = TextTrimming.CharacterEllipsis
        };

        var closeBtn = new Button
        {
            Content           = "✕",
            FontSize          = 10,
            Width             = 24,
            Height            = TileHeaderHeight,
            Background        = Brushes.Transparent,
            Foreground        = new SolidColorBrush(Color.Parse("#BF616A")),
            BorderThickness   = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor            = new Cursor(StandardCursorType.Hand)
        };
        closeBtn.Click += (_, _) => CloseRequested?.Invoke(this, Camera.UniqueId);

        Grid.SetColumn(_title,    0);
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(_title);
        headerGrid.Children.Add(closeBtn);
        header.Child = headerGrid;

        // ── Video surface (mpv for YouTube, VLC for everything else) ──
        if (_usesMpv)
        {
            _mpvHost = new MpvVideoHost
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment   = VerticalAlignment.Stretch,
                ClipToBounds        = true
            };
        }
        else
        {
            _videoView = new VideoView
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment   = VerticalAlignment.Stretch,
                ClipToBounds        = true
            };
        }

        // ── Error overlay ──
        _errorText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment   = VerticalAlignment.Center,
            TextAlignment       = TextAlignment.Center,
            TextWrapping        = TextWrapping.Wrap,
            Foreground          = Brushes.White,
            FontSize            = 11,
            Margin              = new Thickness(8)
        };
        _errorOverlay = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#AA000000")),
            IsVisible  = false,
            Child      = _errorText
        };

        Children.Add((Control?)_videoView ?? _mpvHost!);
        Children.Add(_errorOverlay);
        Children.Add(header);

        // Start playback once attached to the visual tree; unsubscribe immediately
        // so the lambda does not keep a reference to the tile alive.
        EventHandler<VisualTreeAttachmentEventArgs>? onAttached = null;
        onAttached = (_, _) =>
        {
            AttachedToVisualTree -= onAttached;
            _ = StartPlaybackAsync();
        };
        AttachedToVisualTree += onAttached;
    }

    private Control VideoSurface => (Control?)_videoView ?? _mpvHost!;

    // Lay out children: video surface fills the tile below the header,
    // header sits on top, error overlay fills the video area.
    protected override Size ArrangeOverride(Size finalSize)
    {
        var videoRect = new Rect(0, TileHeaderHeight, finalSize.Width, Math.Max(0, finalSize.Height - TileHeaderHeight));
        VideoSurface.Arrange(videoRect);
        _errorOverlay.Arrange(videoRect);

        foreach (Control child in Children)
        {
            if (!ReferenceEquals(child, VideoSurface) && !ReferenceEquals(child, _errorOverlay))
                child.Arrange(new Rect(0, 0, finalSize.Width, TileHeaderHeight));
        }

        return finalSize;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Canvas passes Size.Infinity to children during measure.
        // Clamp to a finite size so Avalonia's layout engine doesn't reject the result.
        var finite = new Size(
            double.IsInfinity(availableSize.Width)  ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);

        foreach (Control child in Children)
            child.Measure(finite);

        return finite;
    }

    private async Task StartPlaybackAsync()
    {
        if (_usesMpv)
        {
            // mpv handles YouTube URLs natively via its built-in yt-dlp support.
            var url = Camera.YoutubeUrl ?? Camera.StreamUrl ?? string.Empty;
            if (string.IsNullOrWhiteSpace(url))
            {
                ShowError("No YouTube URL configured.");
                return;
            }

            // Small delay to let the NativeControlHost create its X11 window.
            await Task.Delay(200);

            var windowId = _mpvHost!.NativeWindowId;
            if (windowId == 0)
            {
                ShowError("Native window not ready.");
                return;
            }

            _mpvService.Start(Camera.UniqueId, windowId, url);
            _errorOverlay.IsVisible = false;
            return;
        }

        // VLC path for HLS and other feeds.
        _player = _vlcService.CreateMutedPlayer(disableVideoTitle: true);
        _videoView!.MediaPlayer = _player;

        string? resolvedUrl = Camera.StreamUrl ?? Camera.TxDotUrl;
        if (_player == null) return;

        if (string.IsNullOrWhiteSpace(resolvedUrl))
        {
            ShowError("Stream unavailable.");
            return;
        }

        try
        {
            _vlcService.PlayStream(_player, resolvedUrl, networkCachingMs: 800, suppressVideoTitle: true);
            _errorOverlay.IsVisible = false;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string msg)
    {
        _errorText.Text     = msg;
        _errorOverlay.IsVisible = true;
    }

    /// <summary>Stops playback and cleans up the player/process.</summary>
    public void Teardown()
    {
        if (_usesMpv)
        {
            _mpvService.Stop(Camera.UniqueId);
            return;
        }

        var player = _player;
        _player = null;
        if (player == null) return;

        _videoView!.MediaPlayer = null;
        _vlcService.DestroyPlayer(player);
    }
}
