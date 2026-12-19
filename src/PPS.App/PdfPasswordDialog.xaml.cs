using System.Windows;
using System.Windows.Input;

namespace PPS.App;

public partial class PdfPasswordDialog : Window
{
    public string Password => PasswordInput.Password;

    public PdfPasswordDialog(bool passwordWasRejected)
    {
        InitializeComponent();

        RetryMessage.Visibility = passwordWasRejected
            ? Visibility.Visible
            : Visibility.Collapsed;

        Loaded += (_, _) => PasswordInput.Focus();
    }

    private void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            DialogResult = true;
            e.Handled = true;
        }
    }
}
