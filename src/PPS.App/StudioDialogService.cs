using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace PPS.App;

public enum StudioNotificationKind { Info, Success, Warning, Error }

/// <summary>Studio Navy &amp; Crimson in-app notifications and confirmations.</summary>
public static class StudioDialogService
{
    private static readonly ConditionalWeakTable<Window, ToastHost> Hosts = new();

    public static void ShowToast(Window? owner, string message,
        StudioNotificationKind kind = StudioNotificationKind.Info,
        string? actionText = null, Action? action = null, TimeSpan? duration = null)
    {
        owner ??= System.Windows.Application.Current?.MainWindow;
        if (owner == null) return;
        if (!owner.Dispatcher.CheckAccess())
        {
            owner.Dispatcher.BeginInvoke(new Action(() =>
                ShowToast(owner, message, kind, actionText, action, duration)));
            return;
        }
        Hosts.GetValue(owner, window => new ToastHost(window))
            .Show(message, kind, actionText, action, duration ?? TimeSpan.FromSeconds(5));
    }

    public static bool Confirm(Window? owner, string title, string message,
        string confirmText = "Continue", string cancelText = "Cancel")
    {
        var dialog = CreateDialog(owner, title, message, confirmText, cancelText, true);
        return dialog.ShowDialog() == true;
    }

    public static void ShowNotice(Window? owner, string title, string message)
    {
        CreateDialog(owner, title, message, "Close", null, false).ShowDialog();
    }

    private static Window CreateDialog(Window? owner, string title, string message,
        string acceptText, string? cancelText, bool showCancel)
    {
        Brush Resolve(string key, Color fallback)
        {
            if (owner?.TryFindResource(key) is Brush local) return local;
            return new SolidColorBrush(fallback);
        }

        var surface = Resolve("SurfaceBrush", Color.FromRgb(248, 250, 252));
        var foreground = Resolve("TextPrimaryBrush", Color.FromRgb(15, 27, 47));
        var secondary = Resolve("TextSecondaryBrush", Color.FromRgb(100, 116, 139));
        var dialog = new Window
        {
            Title = title, Width = 470, SizeToContent = SizeToContent.Height, MinHeight = 185,
            MaxHeight = 520, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, WindowStartupLocation = owner == null
                ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Background = surface, Foreground = foreground, Owner = owner
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,14) };
        header.Children.Add(new Border
        {
            Width = 4, Height = 25, CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromRgb(209,37,52)),
            Margin = new Thickness(0,0,11,0)
        });
        header.Children.Add(new TextBlock
        {
            Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold,
            Foreground = foreground, VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(header,0);
        layout.Children.Add(header);

        var body = new TextBlock
        {
            Text = message, FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            Foreground = secondary, Margin = new Thickness(0,0,0,22)
        };
        Grid.SetRow(body,1);
        layout.Children.Add(body);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (showCancel)
        {
            var cancel = new Button
            {
                Content = cancelText ?? "Cancel", MinWidth = 96, Padding = new Thickness(15,7,15,7),
                Margin = new Thickness(0,0,9,0), IsCancel = true
            };
            if (owner?.TryFindResource("SecondaryButtonStyle") is Style cancelStyle)
                cancel.Style = cancelStyle;
            cancel.Click += (_,_) => dialog.DialogResult = false;
            buttons.Children.Add(cancel);
        }
        var accept = new Button { Content = acceptText, MinWidth = 110, Padding = new Thickness(15,7,15,7), IsDefault = true };
        if (owner?.TryFindResource("PrimaryButtonStyle") is Style acceptStyle)
            accept.Style = acceptStyle;
        else
        {
            accept.Background = new SolidColorBrush(Color.FromRgb(209,37,52));
            accept.Foreground = Brushes.White;
        }
        accept.Click += (_,_) => dialog.DialogResult = true;
        buttons.Children.Add(accept);
        Grid.SetRow(buttons,2);
        layout.Children.Add(buttons);

        dialog.Content = new Border
        {
            Background = surface, BorderBrush = Resolve("BorderBrush", Color.FromRgb(226,232,240)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(13),
            Padding = new Thickness(22),
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.24 },
            Child = layout
        };
        return dialog;
    }

    private sealed class ToastHost
    {
        private readonly Border _chrome;
        private readonly TextBlock _message;
        private readonly Button _actionButton;
        private readonly DispatcherTimer _timer;
        private Action? _action;

        public ToastHost(Window owner)
        {
            var root = owner.Content as Panel;
            if (root == null)
                throw new InvalidOperationException("PPS notification host requires a Panel window root.");

            _message = new TextBlock
            {
                FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, MaxWidth = 410
            };
            _message.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var icon = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Color.FromRgb(209,37,52)),
                Margin = new Thickness(0,0,10,0),
                Child = new TextBlock
                {
                    Text = "i", FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            _actionButton = new Button
            {
                Visibility = Visibility.Collapsed, MinWidth = 90, Padding = new Thickness(10,5,10,5),
                Margin = new Thickness(12,0,0,0), FontSize = 11
            };
            if (owner.TryFindResource("SecondaryButtonStyle") is Style actionStyle)
                _actionButton.Style = actionStyle;
            _actionButton.Click += (_,_) => { var callback = _action; Hide(); callback?.Invoke(); };

            var close = new Button
            {
                Content = "×", Width = 26, Height = 26, Padding = new Thickness(0),
                Margin = new Thickness(8,0,0,0), Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), FontSize = 17, Cursor = System.Windows.Input.Cursors.Hand,
                Foreground = new SolidColorBrush(Color.FromRgb(100,116,139)), ToolTip = "Dismiss notification"
            };
            close.Click += (_,_) => Hide();

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(icon,0); Grid.SetColumn(_message,1); Grid.SetColumn(_actionButton,2); Grid.SetColumn(close,3);
            grid.Children.Add(icon); grid.Children.Add(_message); grid.Children.Add(_actionButton); grid.Children.Add(close);

            _chrome = new Border
            {
                Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14,14,14,0),
                Padding = new Thickness(14,10,10,10), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1), MaxWidth = 620, MinWidth = 300, Child = grid,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 16, ShadowDepth = 3, Opacity = 0.22 }
            };
            _chrome.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            _chrome.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            Panel.SetZIndex(_chrome, int.MaxValue);
            if (root is Grid rootGrid)
            {
                Grid.SetRow(_chrome,0); Grid.SetColumn(_chrome,0);
                Grid.SetRowSpan(_chrome,Math.Max(1,rootGrid.RowDefinitions.Count));
                Grid.SetColumnSpan(_chrome,Math.Max(1,rootGrid.ColumnDefinitions.Count));
            }
            root.Children.Add(_chrome);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _timer.Tick += (_,_) => Hide();
            owner.Closed += (_,_) => Hide();
        }

        public void Show(string message, StudioNotificationKind kind, string? actionText, Action? action, TimeSpan duration)
        {
            _message.Text = message;
            _action = action;
            _actionButton.Content = actionText ?? "";
            _actionButton.Visibility = action != null && !string.IsNullOrWhiteSpace(actionText)
                ? Visibility.Visible : Visibility.Collapsed;
            var accent = kind == StudioNotificationKind.Warning
                ? Color.FromRgb(242,92,67) : Color.FromRgb(209,37,52);
            _chrome.BorderBrush = new SolidColorBrush(accent);
            _chrome.Visibility = Visibility.Visible;
            _timer.Stop();
            _timer.Interval = duration < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : duration;
            _timer.Start();
        }

        private void Hide()
        {
            _timer.Stop();
            _action = null;
            _chrome.Visibility = Visibility.Collapsed;
        }
    }
}
