using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Serilog;
using Wpf.Ui.Appearance;

namespace DbxToGPhotos.App;

public partial class App : Application
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        
        // Prevent PC from sleeping while app is running
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(Path.Combine(Core.Settings.AppPaths.Logs, "log-.txt"), 
                rollingInterval: RollingInterval.Day,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        Log.Information("--- Application Started ---");

        var window = new MainWindow();
        SystemThemeWatcher.Watch(window);
        window.Show();
    }

    private void App_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Fatal(e.Exception, "Dispatcher crash");
        File.WriteAllText("crash.txt", e.Exception.ToString());
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SetThreadExecutionState(ES_CONTINUOUS); // Allow sleep again
        Log.Information("--- Application Exited ---");
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
