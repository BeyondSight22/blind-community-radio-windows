using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace BlindCommunityRadio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Report(args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Report(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Report(args.Exception);
            args.SetObserved();
        };
        base.OnStartup(e);
    }

    private static void Report(Exception? ex)
    {
        var message = ex?.ToString() ?? "Unknown error.";
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BlindCommunityRadio");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{message}\n\n");
        }
        catch
        {
            // The message box below is the fallback report.
        }
        MessageBox.Show(
            "Blind Community Radio ran into a problem.\n\n" +
            (ex?.Message ?? "Unknown error.") +
            "\n\nDetails were written to crash.log in the BlindCommunityRadio folder under LocalAppData.",
            "Blind Community Radio problem",
            MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
