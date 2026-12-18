using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using PPS.App.Themes;

namespace PPS.App;

public partial class App : System.Windows.Application
{
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Logs");

    private static readonly string StartupLogPath =
        Path.Combine(LogDirectory, "startup.log");

    private bool _isSmokeTest;

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        DispatcherUnhandledException += Current_DispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        Log("App object created.");
    }

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        _isSmokeTest = e.Args.Any(
            arg => string.Equals(arg, "--smoke-test", StringComparison.OrdinalIgnoreCase));

        Log(_isSmokeTest
            ? "WPF Startup event entered in smoke-test mode."
            : "WPF Startup event entered.");

        try
        {
            ThemeManager.Initialize();

            var mainWindow = new MainWindow();
            Log("MainWindow constructed.");

            MainWindow = mainWindow;

            if (_isSmokeTest)
            {
                mainWindow.Loaded += (_, _) =>
                {
                    Log("SMOKE TEST PASSED: MainWindow reached Loaded.");
                    mainWindow.Close();
                    Shutdown(0);
                };
            }

            mainWindow.Show();
            mainWindow.Activate();
            Log("MainWindow shown.");
        }
        catch (Exception ex)
        {
            ReportFatalError("PPS could not open its main window.", ex);
        }
    }

    private void Current_DispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        Log("Dispatcher exception received.");
        ReportFatalError("PPS encountered an unexpected user-interface error.", e.Exception);
        e.Handled = true;
    }

    private void CurrentDomain_UnhandledException(
        object sender,
        UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception
            ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown process error.");

        Log($"Process-level unhandled exception. IsTerminating={e.IsTerminating}");
        WriteException(exception);
    }

    private void TaskScheduler_UnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs e)
    {
        Log("Unobserved task exception received.");
        WriteException(e.Exception);
        e.SetObserved();
    }

    private void ReportFatalError(string heading, Exception exception)
    {
        WriteException(exception);

        if (_isSmokeTest)
        {
            Log("SMOKE TEST FAILED during startup.");
            Shutdown(-1);
            return;
        }

        try
        {
            MessageBox.Show(
                $"{heading}\n\nA diagnostic log was saved here:\n{StartupLogPath}\n\n{exception}",
                "PPS - Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Logging remains available if a UI message cannot be shown.
        }

        Shutdown(-1);
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            File.AppendAllText(
                StartupLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never prevent the application from starting.
        }
    }

    private static void WriteException(Exception exception)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            File.AppendAllText(
                StartupLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] EXCEPTION{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Do not mask the original exception.
        }
    }
}
