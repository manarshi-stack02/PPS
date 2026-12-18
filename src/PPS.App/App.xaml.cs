using System;
using System.Threading.Tasks;
using System.Windows;

namespace PPS.App;

public partial class App : System.Windows.Application
{
    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        var splash = new SplashWindow();
        splash.Show();

        await Task.Delay(TimeSpan.FromMilliseconds(1600));

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();

        splash.Close();
    }
}
