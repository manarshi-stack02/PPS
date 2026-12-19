using System;
using System.IO;
using System.Security;
using System.Windows;

namespace PPS.App.Terms;

public partial class TermsDialog : Window
{
    private readonly bool _requireAcceptance;
    private bool _termsLoaded;

    public TermsDialog(bool requireAcceptance = true)
    {
        InitializeComponent();
        _requireAcceptance = requireAcceptance;

        try
        {
            TermsTextBox.Text = TermsAcceptanceService.LoadTermsText();
            _termsLoaded = true;
        }
        catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is SecurityException)
        {
            TermsTextBox.Text =
                "The PPS Terms and Conditions file could not be loaded.\r\n\r\n" +
                "PPS cannot continue until the required Terms file is restored.\r\n\r\n" +
                ex.Message;

            StatusText.Text =
                "Required file missing or unreadable. Restore " +
                TermsAcceptanceService.TermsFileName +
                " beside the PPS executable, then restart PPS.";
            StatusText.Visibility = Visibility.Visible;
            _termsLoaded = false;
        }

        if (_requireAcceptance)
        {
            AcceptanceCheckBox.Visibility = Visibility.Visible;
            DeclineButton.Visibility = Visibility.Visible;
            AcceptButton.Content = "Accept & Continue";
            AcceptButton.IsEnabled = false;
        }
        else
        {
            AcceptanceCheckBox.Visibility = Visibility.Collapsed;
            DeclineButton.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "Close";
            AcceptButton.IsEnabled = true;
            AcceptButton.IsDefault = true;
        }
    }

    private void AcceptanceCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_requireAcceptance)
            AcceptButton.IsEnabled = _termsLoaded && AcceptanceCheckBox.IsChecked == true;
    }

    private void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_requireAcceptance)
        {
            DialogResult = true;
            return;
        }

        if (!_termsLoaded || AcceptanceCheckBox.IsChecked != true)
            return;

        try
        {
            TermsAcceptanceService.RecordCurrentTermsAcceptance();
            DialogResult = true;
        }
        catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is SecurityException)
        {
            StatusText.Text =
                "PPS could not save your acceptance record. Check write access to " +
                "your Local AppData folder, then try again.";
            StatusText.Visibility = Visibility.Visible;

            MessageBox.Show(
                this,
                "Your acceptance could not be saved, so PPS will not continue.\r\n\r\n" +
                ex.Message,
                "PPS - Unable to Save Acceptance",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void DeclineButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
