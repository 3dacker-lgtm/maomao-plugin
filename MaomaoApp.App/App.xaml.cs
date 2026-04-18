using System.IO;
using System.Windows;

namespace MaomaoApp.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    internal static void LogAppError(string message)
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var logPath = Path.Combine(baseDir, "app.log");
            var line = $"{DateTimeOffset.Now:O} [App] {message.Replace(Environment.NewLine, " ").Trim()}\n";
            File.AppendAllText(logPath, line);
        }
        catch
        {
            // Ignore logging failures.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogException(args.Exception, "DispatcherUnhandledException");
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                LogException(ex, "UnhandledException");
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogException(args.Exception, "UnobservedTaskException");
            args.SetObserved();
        };
    }

    private static void LogException(Exception ex, string source)
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var logPath = Path.Combine(baseDir, "app.log");
            var message = ex.Message.Replace(Environment.NewLine, " ").Trim();
            var line = $"{DateTimeOffset.Now:O} [{source}] {ex.GetType().Name}: {message}\n";
            File.AppendAllText(logPath, line);
        }
        catch
        {
            // Ignore logging failures.
        }
    }
}


