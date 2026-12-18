using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PPS.App;

public partial class App : System.Windows.Application
{
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Logs");

    private static readonly string StartupLogPath =
        Path.Combine(LogDirectory, "startup.log");

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        try
        {
            // Start the main application window directly while diagnosing
            // first-run startup. The branded splash can be re-enabled once
            // the installed application has been verified on Windows.
            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();
            mainWindow.Activate();
        }
        catch (Exception ex)
        {
            WriteStartupLog(ex);

            MessageBox.Show(
                $"PPS could not start.\n\nA diagnostic log was saved to:\n{StartupLogPath}\n\nError: {ex.Message}",
                "PPS - Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(-1);
        }
    }

    protected override void OnDispatcherUnhandledException(
        DispatcherUnhandledExceptionEventArgs e)
    {
        WriteStartupLog(e.Exception);

        MessageBox.Show(
            $"PPS encountered an unexpected error.\n\nA diagnostic log was saved to:\n{StartupLogPath}\n\nError: {e.Exception.Message}",
            "PPS - Application Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
        Shutdown(-1);
    }

    private static void WriteStartupLog(Exception exception)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            File.AppendAllText(
                StartupLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{exception}\n\n");
        }
        catch
        {
            // Do not mask the original application startup error.
        }
    }
}
