using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LgcViewer.App;

internal static class AppDialog
{
    public static MessageBoxResult Show(
        Window owner,
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage image)
        => Show(owner, message, title, buttons, image, MessageBoxResult.None);

    public static MessageBoxResult Show(
        Window owner,
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage image,
        MessageBoxResult defaultResult)
    {
        var dialog = new AppDialogWindow(message, title, buttons, image, defaultResult);
        if (owner.IsVisible)
        {
            dialog.Owner = owner;
        }

        dialog.ShowDialog();
        return dialog.Result;
    }
}

public partial class AppDialogWindow : Window
{
    private readonly MessageBoxButton _buttons;

    public AppDialogWindow(
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        InitializeComponent();
        _buttons = buttons;
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfigureIcon(image);
        ConfigureButtons(buttons, defaultResult);
    }

    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

    private void ConfigureIcon(MessageBoxImage image)
    {
        var (glyph, background, border, foreground) = image switch
        {
            MessageBoxImage.Warning => ("!", "#29FFB020", "#FFFFB020", "#FFFFD37A"),
            MessageBoxImage.Error => ("×", "#29FF5A5F", "#FFFF5A5F", "#FFFF9A9D"),
            MessageBoxImage.Question => ("?", "#29168BFF", "#FF168BFF", "#FF78C4FF"),
            MessageBoxImage.Information => ("i", "#2912A88A", "#FF12A88A", "#FF6AD8C4"),
            _ => ("i", "#29168BFF", "#FF168BFF", "#FF78C4FF")
        };
        IconText.Text = glyph;
        IconBadge.Background = (Brush)new BrushConverter().ConvertFromString(background)!;
        IconBadge.BorderBrush = (Brush)new BrushConverter().ConvertFromString(border)!;
        IconText.Foreground = (Brush)new BrushConverter().ConvertFromString(foreground)!;
    }

    private void ConfigureButtons(MessageBoxButton buttons, MessageBoxResult defaultResult)
    {
        bool IsPrimary(MessageBoxResult result, bool fallback) =>
            defaultResult == MessageBoxResult.None ? fallback : defaultResult == result;

        switch (buttons)
        {
            case MessageBoxButton.OK:
                AddButton("确定", MessageBoxResult.OK, primary: IsPrimary(MessageBoxResult.OK, true), cancel: true);
                break;
            case MessageBoxButton.OKCancel:
                AddButton("取消", MessageBoxResult.Cancel, primary: IsPrimary(MessageBoxResult.Cancel, false), cancel: true);
                AddButton("确定", MessageBoxResult.OK, primary: IsPrimary(MessageBoxResult.OK, true), cancel: false);
                break;
            case MessageBoxButton.YesNo:
                AddButton("否", MessageBoxResult.No, primary: IsPrimary(MessageBoxResult.No, false), cancel: true);
                AddButton("是", MessageBoxResult.Yes, primary: IsPrimary(MessageBoxResult.Yes, true), cancel: false);
                break;
            case MessageBoxButton.YesNoCancel:
                AddButton("取消", MessageBoxResult.Cancel, primary: IsPrimary(MessageBoxResult.Cancel, false), cancel: true);
                AddButton("否", MessageBoxResult.No, primary: IsPrimary(MessageBoxResult.No, false), cancel: false);
                AddButton("是", MessageBoxResult.Yes, primary: IsPrimary(MessageBoxResult.Yes, true), cancel: false);
                break;
        }
    }

    private void AddButton(
        string label,
        MessageBoxResult result,
        bool primary,
        bool cancel)
    {
        var button = new Button
        {
            Content = label,
            MinWidth = 84,
            Height = 34,
            Margin = new Thickness(6, 0, 0, 0),
            Tag = result,
            IsDefault = primary,
            IsCancel = cancel,
            Style = (Style)FindResource(primary ? "PillButton" : "FormButton")
        };
        button.Click += ResultButton_Click;
        ButtonPanel.Children.Add(button);
    }

    private void ResultButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MessageBoxResult result })
        {
            Result = result;
            DialogResult = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Result = GetCloseResult();
        DialogResult = false;
    }

    private MessageBoxResult GetCloseResult() => _buttons switch
    {
        MessageBoxButton.OK => MessageBoxResult.OK,
        MessageBoxButton.YesNo => MessageBoxResult.No,
        _ => MessageBoxResult.Cancel
    };

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Result == MessageBoxResult.None)
        {
            Result = GetCloseResult();
        }

        base.OnClosing(e);
    }
}
