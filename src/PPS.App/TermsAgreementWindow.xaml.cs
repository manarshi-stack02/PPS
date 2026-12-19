using System;
using System.Windows;
using PPS.App.Services;

namespace PPS.App;

public partial class TermsAgreementWindow : Window
{
    private readonly bool _requireAcceptance;
    private bool _termsLoaded;

    public TermsAgreementWindow() : this(requireAcceptance: true)
    {
    }

    public TermsAgreementWindow(bool requireAcceptance)
    {
        InitializeComponent();
        _requireAcceptance = requireAcceptance;

        try
        {
            TermsTextBox.Text = TermsAcceptanceService.LoadTermsText();
            _termsLoaded = true;
        }
        catch (Exception ex)
        {
            TermsTextBox.Text = string.Empty;
            TermsLoadErrorText.Text =
                $"The required Terms file could not be loaded.\n\n{TermsAcceptanceService.TermsFileName}\n\n{ex.Message}\n\nRestore the file beside PPS.App.exe or reinstall PPS.";
            TermsLoadErrorText.Visibility = Visibility.Visible;
            AgreementCheckBox.IsEnabled = false;
            AcceptButton.IsEnabled = false;
        }

        if (!_requireAcceptance)
        {
            Title = "PPS - View Terms & Conditions";
            WindowHeading.Text = "Terms & Conditions";
            WindowSubtitle.Text = "Review the current PPS End-User Licence Agreement.";
            AcceptanceFooter.Visibility = Visibility.Collapsed;
            ViewOnlyFooter.Visibility = Visibility.Visible;
        }
    }

    private void AgreementCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        AcceptButton.IsEnabled =
            _requireAcceptance && _termsLoaded && AgreementCheckBox.IsChecked == true;
    }

    private void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_requireAcceptance || !_termsLoaded || AgreementCheckBox.IsChecked != true)
            return;

        if (!TermsAcceptanceService.TryRecordAcceptance(out var error))
        {
            MessageBox.Show(
                this,
                error ?? "PPS could not save the Terms acceptance record.",
                "PPS - Terms Acceptance",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        DialogResult = true;
    }

    private void DeclineButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void ViewCloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
