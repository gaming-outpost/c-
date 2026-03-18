using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CoastalCommandCenter.ViewModels;

public enum LiveFeedsPanelState
{
    Hidden,
    Floating,
    DockedRight
}

public sealed record SavedViewItem(string Name, double Lat, double Lng, int Zoom);

public partial class CommandCenterViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;

    public CommandCenterViewModel(MainViewModel main)
    {
        _main = main;
        _main.PropertyChanged += OnMainPropertyChanged;
    }

    public MainViewModel Main => _main;

    // ── Feed panel state ──────────────────────────────────────────────
    [ObservableProperty] private LiveFeedsPanelState _feedsPanelState = LiveFeedsPanelState.Hidden;

    public bool IsLiveFeedsPanelVisible => FeedsPanelState != LiveFeedsPanelState.Hidden;
    public bool IsLiveFeedsFloating => FeedsPanelState == LiveFeedsPanelState.Floating;
    public bool IsLiveFeedsDocked => FeedsPanelState == LiveFeedsPanelState.DockedRight;
    public bool IsLiveFeedsButtonActive => FeedsPanelState != LiveFeedsPanelState.Hidden;

    partial void OnFeedsPanelStateChanged(LiveFeedsPanelState value)
    {
        OnPropertyChanged(nameof(IsLiveFeedsPanelVisible));
        OnPropertyChanged(nameof(IsLiveFeedsFloating));
        OnPropertyChanged(nameof(IsLiveFeedsDocked));
        OnPropertyChanged(nameof(IsLiveFeedsButtonActive));
    }

    // ── Status bar ────────────────────────────────────────────────────
    [ObservableProperty] private string _statusLat = "29.2499";
    [ObservableProperty] private string _statusLon = "-94.8543";
    [ObservableProperty] private string _statusZoom = "13";
    [ObservableProperty] private string _statusHeading = "111";
    [ObservableProperty] private string _statusElevation = "0m";
    [ObservableProperty] private string _statusCameraId = "--";
    [ObservableProperty] private string _statusFeedType = "--";
    [ObservableProperty] private string _statusHlsConnection = "Standby";

    // ── Layers ────────────────────────────────────────────────────────
    [ObservableProperty] private bool _layerTrafficCameras = true;
    [ObservableProperty] private bool _layerPublicLiveFeeds = true;
    [ObservableProperty] private bool _layerBorderCrossings;
    [ObservableProperty] private bool _layerRail;
    [ObservableProperty] private bool _layerWeather;
    [ObservableProperty] private bool _layerUtilities;

    // ── Left pane section collapse ────────────────────────────────────
    [ObservableProperty] private bool _isSearchSectionExpanded = true;
    [ObservableProperty] private bool _isSavedViewsSectionExpanded = true;
    [ObservableProperty] private bool _isLayersSectionExpanded = true;
    [ObservableProperty] private bool _isCamerasSectionExpanded = true;

    // ── Search ────────────────────────────────────────────────────────
    [ObservableProperty] private string _searchQuery = "";

    // ── Saved views ───────────────────────────────────────────────────
    public ObservableCollection<SavedViewItem> SavedViews { get; } =
    [
        new("Galveston Coast", 29.28, -94.82, 12),
        new("El Paso Border", 31.74, -106.44, 13),
        new("Houston Core", 29.76, -95.37, 11),
        new("Abilene Corridor", 32.45, -99.73, 10)
    ];

    // ── Events ────────────────────────────────────────────────────────
    public event EventHandler<(double Lat, double Lng, int Zoom)>? FlyToRequested;

    // ── Commands ──────────────────────────────────────────────────────

    [RelayCommand]
    private void ToggleLiveFeedsPanel()
    {
        FeedsPanelState = FeedsPanelState == LiveFeedsPanelState.Hidden
            ? LiveFeedsPanelState.Floating
            : LiveFeedsPanelState.Hidden;
    }

    [RelayCommand]
    private void DockLiveFeeds() => FeedsPanelState = LiveFeedsPanelState.DockedRight;

    [RelayCommand]
    private void FloatLiveFeeds() => FeedsPanelState = LiveFeedsPanelState.Floating;

    [RelayCommand]
    private void CloseLiveFeeds() => FeedsPanelState = LiveFeedsPanelState.Hidden;

    [RelayCommand]
    private void FlyToSavedView(SavedViewItem? view)
    {
        if (view != null)
            FlyToRequested?.Invoke(this, (view.Lat, view.Lng, view.Zoom));
    }

    [RelayCommand]
    private void ToggleSearchSection() => IsSearchSectionExpanded = !IsSearchSectionExpanded;

    [RelayCommand]
    private void ToggleSavedViewsSection() => IsSavedViewsSectionExpanded = !IsSavedViewsSectionExpanded;

    [RelayCommand]
    private void ToggleLayersSection() => IsLayersSectionExpanded = !IsLayersSectionExpanded;

    [RelayCommand]
    private void ToggleCamerasSection() => IsCamerasSectionExpanded = !IsCamerasSectionExpanded;

    // ── Internal ──────────────────────────────────────────────────────

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.SelectedCamera))
            return;

        var cam = _main.SelectedCamera;
        if (cam == null)
            return;

        StatusCameraId = cam.UniqueId;
        StatusFeedType = cam.IsLive ? "LIVE" : "Static";
        StatusHlsConnection = cam.IsLive ? "HLS Online" : "Snapshot";
        StatusLat = cam.Lat.ToString("F4", CultureInfo.InvariantCulture);
        StatusLon = cam.Lng.ToString("F4", CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        _main.PropertyChanged -= OnMainPropertyChanged;
    }
}
