using Microsoft.Win32;
using PPS.App.Themes;
using System.IO;
using System.Windows;

namespace PPS.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        UpdateThemeButton();
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Toggle();
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        ThemeButton.Content = ThemeManager.IsDark
            ? "Light theme"
            : "Dark theme";
    }

    private void OpenPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open PDF Document",
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            SelectedDocumentText.Text = Path.GetFileName(dialog.FileName);
            SelectedDocumentText.ToolTip = dialog.FileName;

            var readerWindow = new PdfReaderWindow(dialog.FileName)
            {
                Owner = this
            };

            readerWindow.Show();
            DocumentStatusText.Text = "PDF opened in PPS Reader · Offline";
        }
    }
}
