using System.Windows;
using System.Windows.Documents;

namespace PPS.App;

public partial class PdfPrintPreviewWindow : Window
{
    public bool PrintRequested { get; private set; }

    public PdfPrintPreviewWindow(FixedDocument document, string documentName)
    {
        InitializeComponent();

        DocumentPreviewViewer.Document = document;
        PreviewDocumentText.Text = documentName;
        PreviewPageCountText.Text = document.Pages.Count == 1
            ? "1 page · Preview includes the selected annotation layers"
            : $"{document.Pages.Count} pages · Preview includes the selected annotation layers";
    }

    private void PrintNow_Click(object sender, RoutedEventArgs e)
    {
        PrintRequested = true;
        DialogResult = true;
    }

    private void ClosePreview_Click(object sender, RoutedEventArgs e)
    {
        PrintRequested = false;
        DialogResult = false;
    }
}
