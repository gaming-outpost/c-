using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CoastalCommandCenter.Services;
using CoastalCommandCenter.ViewModels;
using CoastalCommandCenter.Views;

namespace CoastalCommandCenter;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var swStartup = PerfLog.Begin("App startup");

            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            var dataService = new DataService();
            var vlcService = new VlcPlayerService();
            var ytdlpService = new YtDlpService();
            var mpvService = new MpvPlayerService();

            var swVm = PerfLog.Begin("MainViewModel construction");
            var vm = new MainViewModel(dataService, ytdlpService);
            PerfLog.End("MainViewModel construction", swVm);

            var mainWindow = new MainWindow(vlcService, mpvService)
            {
                DataContext = vm
            };
            desktop.MainWindow = mainWindow;

            PerfLog.End("App startup", swStartup);

            desktop.ShutdownRequested += (_, _) =>
            {
                vm.Dispose();
                vlcService.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
