using PPS.App.Services;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;

namespace PPS.App;

/// <summary>
/// Slide-over help drawer shared by all PPS workspaces. It reads the same
/// packaged EULA text used by the installer and first-run acceptance window.
/// </summary>
public partial class HelpDrawer : UserControl
{
    public event EventHandler? CloseRequested;

    private bool _helpContentInitialized;

    public HelpDrawer()
    {
        InitializeComponent();
    }

    public void OpenDrawer()
    {
        LoadDrawerContent();
        Visibility = Visibility.Visible;
        Focusable = true;
        Focus();
        Keyboard.Focus(this);
    }

    private void HelpDrawer_Loaded(object sender, RoutedEventArgs e)
    {
        LoadDrawerContent();
        Focusable = true;
        Focus();
    }

    private void LoadDrawerContent()
    {
        if (_helpContentInitialized)
            return;

        var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        FooterProductText.Text = $"PPS — Personal PDF Studio • v{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

        try
        {
            EulaTextBox.Text = TermsAcceptanceService.LoadTermsText();
        }
        catch (Exception exception)
        {
            EulaTextBox.Text =
                "The PPS EULA could not be loaded.\n\n" +
                "The required file, PPS_Terms_and_Conditions.txt, should be installed beside PPS.exe.\n\n" +
                "Please repair or reinstall PPS. Details: " + exception.Message;
        }

        _helpContentInitialized = true;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        RequestClose();
    }

    private void OutsideOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RequestClose();
    }

    private void HelpDrawer_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        RequestClose();
    }

    private void RequestClose()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void FooterLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            var uri = e.Uri;
            var isMail = string.Equals(uri.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase);
            var isGitHub = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase);

            if (isMail || isGitHub)
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Help links must never prevent the drawer or PPS from remaining usable.
        }
        finally
        {
            e.Handled = true;
        }
    }
}
