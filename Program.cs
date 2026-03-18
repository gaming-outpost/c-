using Avalonia;
using Xilium.CefGlue;
using Xilium.CefGlue.Common;
using Xilium.CefGlue.Common.Shared;

namespace CoastalCommandCenter;

class Program
{
    private static bool _cefInitialized;

    [STAThread]
    public static void Main(string[] args)
    {
        string baseDir = AppContext.BaseDirectory;
        string cefPath = Path.Combine(baseDir, "cef");
        EnsureRootBinariesMatchCefDir(baseDir, cefPath);

        var settings = new CefSettings
        {
            FrameworkDirPath = cefPath,
            ResourcesDirPath = cefPath,
            LocalesDirPath = Path.Combine(cefPath, "locales"),
            CachePath = Path.Combine(baseDir, "cef_cache"),
            LogFile = Path.Combine(baseDir, "debug.log"),
            LogSeverity = CefLogSeverity.Warning,
            MultiThreadedMessageLoop = false,
            // CEF sandbox requires the chrome-sandbox binary to be setuid root,
            // which is impractical for a desktop app. The risk is contained because
            // the browser only loads local map.html — it never navigates to arbitrary URLs.
            NoSandbox = true
        };

        string browserProcessPath = Path.Combine(baseDir, "Xilium.CefGlue.BrowserProcess");
        if (File.Exists(browserProcessPath))
        {
            settings.BrowserSubprocessPath = browserProcessPath;
        }

        try
        {
            CefRuntimeLoader.Initialize(
                settings,
                Array.Empty<KeyValuePair<string, string>>(),
                Array.Empty<CustomScheme>());
            _cefInitialized = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"CEF Initialization failed: {ex.Message}");
            Console.WriteLine($"Expected CEF at: {cefPath}");
            Environment.Exit(1);
        }

        try
        {
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            if (_cefInitialized)
            {
                CefRuntime.Shutdown(false);
            }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void EnsureRootBinariesMatchCefDir(string baseDir, string cefPath)
    {
        if (!Directory.Exists(cefPath))
        {
            return;
        }

        foreach (var sourcePath in Directory.GetFiles(cefPath))
        {
            var targetPath = Path.Combine(baseDir, Path.GetFileName(sourcePath));
            try
            {
                if (!File.Exists(targetPath) ||
                    new FileInfo(targetPath).Length != new FileInfo(sourcePath).Length)
                {
                    File.Copy(sourcePath, targetPath, overwrite: true);
                }
            }
            catch
            {
                // Non-fatal; CEF initialization reports hard failures.
            }
        }
    }
}
