using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace PPS.App;

public partial class MainWindow
{
    private Border? _editorUnavailableToast;
    private DispatcherTimer? _editorUnavailableToastTimer;

    private void ShowEditorUnavailableToast()
    {
        if (_editorUnavailableToast == null)
        {
            if (Content is not Grid root)
                return;

            _editorUnavailableToast = new Border
            {
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 54, 12, 0),
                Padding = new Thickness(16, 10, 16, 10),
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromRgb(22, 36, 61)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(242, 92, 67)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 3,
                    Opacity = 0.22
                },
                Child = new TextBlock
                {
                    Text = "Open a PDF document first to use the editor.",
                    Foreground = Brushes.White,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                IsHitTestVisible = false
            };

            Grid.SetColumn(_editorUnavailableToast, 1);
            Panel.SetZIndex(_editorUnavailableToast, 1000);
            root.Children.Add(_editorUnavailableToast);

            _editorUnavailableToastTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(2800)
            };
            _editorUnavailableToastTimer.Tick += (_, _) =>
            {
                _editorUnavailableToastTimer.Stop();
                if (_editorUnavailableToast != null)
                    _editorUnavailableToast.Visibility = Visibility.Collapsed;
            };
        }

        _editorUnavailableToast.Visibility = Visibility.Visible;
        _editorUnavailableToastTimer!.Stop();
        _editorUnavailableToastTimer.Start();
    }
}
