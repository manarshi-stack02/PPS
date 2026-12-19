using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PPS.App.Themes;
using PPS.App.Services;

namespace PPS.App;

public partial class App : System.Windows.Application
{
    private const string InstanceMutexName = @"Local\PPS.PersonalPdfStudio.Instance";
    private const string OpenPipeName = "PPS.PersonalPdfStudio.Open";

    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Logs");

    private static readonly string StartupLogPath =
        Path.Combine(LogDirectory, "startup.log");

    private bool _isSmokeTest;
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private CancellationTokenSource? _pipeServerCancellation;
    private Task? _pipeServerTask;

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

        var requestedPdfPaths = GetRequestedPdfPaths(e.Args);

        Log(_isSmokeTest
            ? "WPF Startup event entered in smoke-test mode."
            : $"WPF Startup event entered. PDF arguments: {requestedPdfPaths.Length}.");

        try
        {
            // A second launch (for example, double-clicking another PDF) forwards
            // the file paths to the already-running PPS window rather than showing
            // another empty Home workspace.
            if (!_isSmokeTest && !AcquireSingleInstance())
            {
                var forwarded = TryForwardOpenRequest(requestedPdfPaths);
                Log(forwarded
                    ? "External PDF open request forwarded to the existing PPS instance."
                    : "Could not forward the external open request to the existing PPS instance.");

                Shutdown(forwarded ? 0 : 1);
                return;
            }

            // Prevent WPF from shutting down while the first-launch agreement is visible.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            if (!EnsureTermsAccepted())
            {
                Log("Startup stopped because the current Terms version was not accepted.");
                Shutdown(0);
                return;
            }

            ThemeManager.Initialize();

            var mainWindow = new MainWindow();

            // Apply the synchronously loaded saved-theme surface directly before
            // Show() so the native window never paints with the opposite theme.
            if (Resources["StartupWindowBackgroundBrush"] is Brush startupBackground)
                mainWindow.Background = startupBackground;

            Log("MainWindow constructed with the saved theme background.");

            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            if (requestedPdfPaths.Length > 0)
            {
                mainWindow.Loaded += (_, _) =>
                {
                    Log($"Opening {requestedPdfPaths.Length} PDF document(s) from the Windows file association.");
                    mainWindow.HandleExternalOpenRequest(requestedPdfPaths);
                };
            }

            if (_isSmokeTest && requestedPdfPaths.Length > 0)
            {
                mainWindow.ExternalPdfReady += openedPath =>
                {
                    Log($"SMOKE TEST PASSED: PDF opened in its reader tab: {openedPath}");
                    mainWindow.Close();
                    Shutdown(0);
                };
            }
            else if (_isSmokeTest)
            {
                mainWindow.Loaded += (_, _) =>
                {
                    Log("SMOKE TEST PASSED: MainWindow reached Loaded.");
                    mainWindow.Close();
                    Shutdown(0);
                };
            }

            if (!_isSmokeTest)
                StartOpenRequestPipeServer();

            mainWindow.Show();
            mainWindow.Activate();
            Log("MainWindow shown.");
        }
        catch (Exception ex)
        {
            ReportFatalError("PPS could not open its main window.", ex);
        }
    }

    private bool EnsureTermsAccepted()
    {
        try
        {
            // Fail closed if the bundled licence file is missing, even if a previous
            // acceptance record exists. This protects portable deployments as well.
            if (!File.Exists(TermsAcceptanceService.TermsFilePath))
            {
                StudioDialogService.ShowNotice(
                    System.Windows.Application.Current?.MainWindow,
                    "Terms & Conditions unavailable",
                    $"PPS cannot start because the required Terms file is missing:\n{TermsAcceptanceService.TermsFilePath}\n\nRestore PPS_Terms_and_Conditions.txt beside PPS.App.exe or reinstall PPS.");
                Log("Startup blocked because PPS_Terms_and_Conditions.txt is missing.");
                return false;
            }

            if (TermsAcceptanceService.HasAcceptedCurrentVersion())
            {
                Log($"Terms version {TermsAcceptanceService.CurrentTermsVersion} was previously accepted.");
                return true;
            }

            Log($"Showing mandatory Terms agreement for version {TermsAcceptanceService.CurrentTermsVersion}.");
            var termsWindow = new TermsAgreementWindow(requireAcceptance: true);
            var accepted = termsWindow.ShowDialog() == true;

            if (!accepted || !TermsAcceptanceService.HasAcceptedCurrentVersion())
            {
                Log("The user declined or closed the Terms agreement.");
                return false;
            }

            Log("The current Terms version was accepted and saved.");
            return true;
        }
        catch (Exception ex)
        {
            Log($"Could not complete the mandatory Terms agreement: {ex}");
            StudioDialogService.ShowNotice(
                System.Windows.Application.Current?.MainWindow,
                "Terms agreement could not be completed",
                $"PPS could not load or save the Terms & Conditions agreement. The application will close.\n\n{ex.Message}");
            return false;
        }
    }

    private bool AcquireSingleInstance()
    {
        _instanceMutex = new Mutex(initiallyOwned: false, name: InstanceMutexName);

        try
        {
            _ownsInstanceMutex = _instanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous PPS process ended unexpectedly; this instance now owns it.
            _ownsInstanceMutex = true;
        }

        Log(_ownsInstanceMutex
            ? "This process owns the PPS single-instance mutex."
            : "Another PPS process is already running.");

        return _ownsInstanceMutex;
    }

    private static string[] GetRequestedPdfPaths(string[] arguments)
    {
        return arguments
            .Where(argument =>
                !string.IsNullOrWhiteSpace(argument) &&
                !string.Equals(argument, "--smoke-test", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetExtension(argument), ".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(argument =>
            {
                try
                {
                    return Path.GetFullPath(argument.Trim().Trim('"'));
                }
                catch
                {
                    return string.Empty;
                }
            })
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool TryForwardOpenRequest(string[] filePaths)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                OpenPipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly);

            // Connect waits briefly if the existing PPS process is still creating
            // its named-pipe listener after acquiring the mutex.
            client.Connect(10000);

            using var writer = new StreamWriter(
                client,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 1024,
                leaveOpen: true)
            {
                AutoFlush = true
            };

            writer.WriteLine(JsonSerializer.Serialize(filePaths));
            return true;
        }
        catch (Exception ex)
        {
            Log($"Could not forward an open request: {ex.Message}");
            return false;
        }
    }

    private void StartOpenRequestPipeServer()
    {
        _pipeServerCancellation = new CancellationTokenSource();
        _pipeServerTask = Task.Run(
            () => ListenForOpenRequestsAsync(_pipeServerCancellation.Token));

        Log("External PDF open request listener started.");
    }

    private async Task ListenForOpenRequestsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var pipeServer = new NamedPipeServerStream(
                    OpenPipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipeServer.WaitForConnectionAsync(cancellationToken);

                using var reader = new StreamReader(
                    pipeServer,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: true);

                var message = await reader.ReadLineAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(message))
                    continue;

                var filePaths = JsonSerializer.Deserialize<string[]>(message) ?? [];

                await Dispatcher.InvokeAsync(() =>
                {
                    if (MainWindow is PPS.App.MainWindow ppsWindow)
                    {
                        ppsWindow.HandleExternalOpenRequest(filePaths);
                        Log($"Existing PPS window handled {filePaths.Length} external PDF request(s).");
                    }
                }, DispatcherPriority.Normal, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (IOException ex)
            {
                Log($"External open pipe I/O error: {ex.Message}");
            }
            catch (Exception ex)
            {
                Log($"External open pipe error: {ex}");
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _pipeServerCancellation?.Cancel();
            _pipeServerCancellation?.Dispose();

            if (_ownsInstanceMutex)
            {
                _instanceMutex?.ReleaseMutex();
                Log("PPS single-instance mutex released.");
            }

            _instanceMutex?.Dispose();
        }
        catch (Exception ex)
        {
            Log($"Error while releasing PPS single-instance resources: {ex.Message}");
        }

        base.OnExit(e);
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
            StudioDialogService.ShowNotice(
                System.Windows.Application.Current?.MainWindow,
                "PPS startup error",
                $"{heading}\n\nA diagnostic log was saved here:\n{StartupLogPath}\n\n{exception}");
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
