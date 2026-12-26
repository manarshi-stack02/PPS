using System;
using System.Windows;

namespace PPS.App;

public partial class MainWindow
{
    private void OpenHelpDrawer_Click(object sender, RoutedEventArgs e)
    {
        HelpDrawer.OpenDrawer();
    }

    private void HelpDrawer_CloseRequested(object? sender, EventArgs e)
    {
        HelpDrawer.Visibility = Visibility.Collapsed;
        Focus();
    }
}
