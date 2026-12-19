using System.Windows;

namespace PPS.App;

public partial class MainWindow
{
    private void ShowEditorUnavailableToast()
    {
        StudioDialogService.ShowToast(this,
            "Open a PDF document first to use the editor.",
            StudioNotificationKind.Info);
    }
}
