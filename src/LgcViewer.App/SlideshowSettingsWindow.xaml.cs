using System.Windows;
using System.Windows.Controls;
using LgcViewer.Core;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class SlideshowSettingsWindow : Window
{
    public SlideshowSettingsWindow(SlideshowOptions options)
    {
        InitializeComponent();
        var normalized = options.Normalize();
        SelectComboTag(IntervalCombo, normalized.Interval.TotalSeconds.ToString("0"));
        SelectComboTag(TransitionCombo, normalized.Transition.ToString());
        LoopCheck.IsChecked = normalized.Loop;
        MusicPathText.Text = normalized.BackgroundMusicPath ?? string.Empty;
        SelectedOptions = normalized;
    }

    public SlideshowOptions SelectedOptions { get; private set; }

    private void ChooseMusicButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择幻灯片背景音乐",
            Filter = "音频文件|*.mp3;*.wav;*.wma;*.m4a;*.aac|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            MusicPathText.Text = dialog.FileName;
        }
    }

    private void ClearMusicButton_Click(object sender, RoutedEventArgs e) => MusicPathText.Clear();

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var seconds = ReadSelectedTag(IntervalCombo, "3");
        var transitionName = ReadSelectedTag(TransitionCombo, nameof(SlideshowTransition.Fade));
        if (!double.TryParse(seconds, out var intervalSeconds))
        {
            intervalSeconds = 3;
        }

        if (!Enum.TryParse<SlideshowTransition>(transitionName, ignoreCase: true, out var transition))
        {
            transition = SlideshowTransition.Fade;
        }

        SelectedOptions = new SlideshowOptions(
            TimeSpan.FromSeconds(intervalSeconds),
            LoopCheck.IsChecked == true,
            transition,
            MusicPathText.Text).Normalize();
        DialogResult = true;
    }

    private static string ReadSelectedTag(ComboBox comboBox, string fallback) =>
        (comboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;

    private static void SelectComboTag(ComboBox comboBox, string tag)
    {
        comboBox.SelectedItem = comboBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            ?? comboBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }
}
