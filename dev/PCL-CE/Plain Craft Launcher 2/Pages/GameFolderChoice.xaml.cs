using System.Windows;
using System.Windows.Input;

namespace PCL;

public partial class GameFolderChoice : Window
{
    private readonly IReadOnlyList<GameDirectories.Candidate> _folders;
    internal enum Action { Skip, Copy, UseHere }
    internal Action Choice { get; private set; }
    internal GameDirectories.Candidate Selected => (GameDirectories.Candidate)Folders.SelectedItem;

    internal GameFolderChoice(IReadOnlyList<GameDirectories.Candidate> folders)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(folders.Count == 1 ? 372 : folders.Count == 2 ? 442 : 530, SystemParameters.WorkArea.Height - 32);
        Folders.ItemsSource = _folders = folders;
        Folders.SelectedIndex = 0;
        Destination.Text = GameDirectories.DefaultPath;
        Destination.ToolTip = Destination.Text;
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => Close();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Folders.SelectedItem == null) return;
        Choice = Action.Copy;
        Close();
    }

    private void UseHere_Click(object sender, RoutedEventArgs e)
    {
        if (Folders.SelectedItem == null) return;
        Folders.ItemsSource = new[] { Selected };
        Folders.SelectedIndex = 0;
        Folders.IsEnabled = false;
        Heading.Text = "确认使用原目录？";
        Intro.Text = "启动器将直接使用这里的版本、模组和存档，不会另存一份。";
        DestinationLabel.Text = "这会写入原目录";
        Destination.Text = "将写入缓存和实例设置，现有启动命令也可能生效。请先关闭其他启动器和游戏，只接入可信的目录。";
        Destination.ToolTip = null;
        Actions.Visibility = Visibility.Collapsed;
        Confirmation.Visibility = Visibility.Visible;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        Folders.ItemsSource = _folders;
        Folders.SelectedItem = selected;
        Folders.IsEnabled = true;
        Heading.Text = "你想如何使用已有的游戏？";
        Intro.Text = "选择一个来源。复制时可以挑选版本和存档，原文件会留在原处。";
        DestinationLabel.Text = "这份启动器的默认游戏目录";
        Destination.Text = GameDirectories.DefaultPath;
        Destination.ToolTip = Destination.Text;
        Confirmation.Visibility = Visibility.Collapsed;
        Actions.Visibility = Visibility.Visible;
        UseHere.Focus();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        Choice = Action.UseHere;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (Confirmation.IsVisible) Back_Click(this, e);
        else Close();
    }
}
