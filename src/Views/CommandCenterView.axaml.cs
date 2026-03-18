using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using CoastalCommandCenter.Models;
using CoastalCommandCenter.Services;
using CoastalCommandCenter.ViewModels;

namespace CoastalCommandCenter.Views;

public partial class CommandCenterView : UserControl
{
    private readonly EmbeddedCameraGrid _floatingFeedGrid;
    private readonly EmbeddedCameraGrid _dockedFeedGrid;

    private CommandCenterViewModel? _vm;

    public CommandCenterView()
    {
        InitializeComponent();

        // Placeholder grids — will be replaced with real ones once services are injected.
        _floatingFeedGrid = null!;
        _dockedFeedGrid = null!;
    }

    /// <summary>
    /// Full constructor used by MainWindow which passes shared player services.
    /// </summary>
    public CommandCenterView(VlcPlayerService vlcService, MpvPlayerService mpvService)
    {
        InitializeComponent();

        _floatingFeedGrid = new EmbeddedCameraGrid(vlcService, mpvService);
        _floatingFeedGrid.TileCloseRequested += FeedGrid_OnTileCloseRequested;

        _dockedFeedGrid = new EmbeddedCameraGrid(vlcService, mpvService);
        _dockedFeedGrid.TileCloseRequested += FeedGrid_OnTileCloseRequested;

        var floatingHost = this.FindControl<Border>("FloatingFeedGridHost");
        if (floatingHost != null) floatingHost.Child = _floatingFeedGrid;

        var dockedHost = this.FindControl<Border>("DockedFeedGridHost");
        if (dockedHost != null) dockedHost.Child = _dockedFeedGrid;

        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>
    /// The Grid that the map browser should be reparented into.
    /// </summary>
    public Grid MapHost => this.FindControl<Grid>("CommandCenterMapHost")!;

    // ── Map script execution (delegated from toolbar buttons) ─────────

    /// <summary>Raised when a geo toolbar button needs to execute a map script.</summary>
    public event EventHandler<string>? MapScriptRequested;

    // ── DataContext wiring ────────────────────────────────────────────

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not CommandCenterViewModel vm) return;
        if (ReferenceEquals(_vm, vm)) return;

        if (_vm != null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        _vm = vm;
        _vm.PropertyChanged += OnVmPropertyChanged;

        SyncFeedGrid();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommandCenterViewModel.FeedsPanelState))
        {
            UpdateDockedLayout();
            SyncFeedGrid();
        }
    }

    // ── Docked layout toggling ────────────────────────────────────────

    private void UpdateDockedLayout()
    {
        if (_vm == null) return;

        var isDocked = _vm.IsLiveFeedsDocked;
        var grid = ContentGrid;
        grid.ColumnDefinitions[3].Width = isDocked ? new GridLength(8) : new GridLength(0);
        grid.ColumnDefinitions[4].Width = isDocked ? new GridLength(420) : new GridLength(0);

        var splitter = this.FindControl<GridSplitter>("DockedSplitter");
        if (splitter != null) splitter.IsVisible = isDocked;

        var panel = this.FindControl<Border>("DockedFeedPanel");
        if (panel != null) panel.IsVisible = isDocked;
    }

    // ── Feed grid sync ────────────────────────────────────────────────

    public void SyncFeedGrid()
    {
        if (_vm == null || _floatingFeedGrid == null || _dockedFeedGrid == null) return;

        var feeds = _vm.Main.FeedSelectorItems
            .Where(i => i.IsSelected)
            .OrderBy(i => i.SortOrder)
            .Take(MainViewModel.MaxSelectedFeeds)
            .Select(i => i.Feed)
            .ToList();

        if (_vm.IsLiveFeedsFloating)
        {
            _floatingFeedGrid.SyncFeeds(feeds);
            _dockedFeedGrid.ClearAll();
        }
        else if (_vm.IsLiveFeedsDocked)
        {
            _dockedFeedGrid.SyncFeeds(feeds);
            _floatingFeedGrid.ClearAll();
        }
        else
        {
            _floatingFeedGrid.ClearAll();
            _dockedFeedGrid.ClearAll();
        }
    }

    private void FeedGrid_OnTileCloseRequested(object? sender, string feedId)
    {
        _vm?.Main.RemoveFeedFromSelectionCommand.Execute(feedId);
    }

    // ── Camera selection from left pane ───────────────────────────────

    private void CameraList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm == null) return;
        if (sender is ListBox lb && lb.SelectedItem is CameraItem camera)
        {
            lb.SelectedItem = null;
            _vm.Main.SelectCameraCommand.Execute(camera);
        }
    }

    // ── Geo toolbar button handlers ──────────────────────────────────

    private void ZoomIn_Click(object? sender, RoutedEventArgs e)
        => MapScriptRequested?.Invoke(this, "window.CoastalMap?.zoomIn();");

    private void ZoomOut_Click(object? sender, RoutedEventArgs e)
        => MapScriptRequested?.Invoke(this, "window.CoastalMap?.zoomOut();");

    private void ResetView_Click(object? sender, RoutedEventArgs e)
        => MapScriptRequested?.Invoke(this, "window.CoastalMap?.resetView();");

    // ── Teardown ─────────────────────────────────────────────────────

    public void Teardown()
    {
        if (_vm != null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        DataContextChanged -= OnDataContextChanged;

        if (_floatingFeedGrid != null)
        {
            _floatingFeedGrid.TileCloseRequested -= FeedGrid_OnTileCloseRequested;
            _floatingFeedGrid.Teardown();
        }

        if (_dockedFeedGrid != null)
        {
            _dockedFeedGrid.TileCloseRequested -= FeedGrid_OnTileCloseRequested;
            _dockedFeedGrid.Teardown();
        }
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
