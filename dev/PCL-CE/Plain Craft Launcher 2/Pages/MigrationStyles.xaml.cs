using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PCL.Core.Utils.OS;

namespace PCL;

public partial class MigrationStyles : ResourceDictionary
{
    public MigrationStyles() => InitializeComponent();

    internal static void Apply(Window window)
    {
        window.Resources.MergedDictionaries.Add(new MigrationStyles());
        window.SetResourceReference(FrameworkElement.StyleProperty, "MigrationWindow");
    }

    // 与 FormMain 一样让 DWM 合成透出真实背景。只设置 WindowChrome.CornerRadius 仍会留下不透明的窗口底色。
    private void PrepareFrame(object sender, RoutedEventArgs args)
    {
        var frame = (FrameworkElement)sender;
        if (PresentationSource.FromVisual(frame) is not HwndSource source) return;
        try
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            WindowInterop.ExtendFrameIntoClientArea(source.Handle, -1);
        }
        catch (Win32Exception ex)
        {
            ModBase.Log(ex, "迁移窗口无法启用透明边缘", ModBase.LogLevel.Debug);
            frame.Margin = new Thickness(0);
            frame.Clip = null;
        }
    }

    private void ClipFrame(object sender, SizeChangedEventArgs args)
    {
        var frame = (FrameworkElement)sender;
        frame.Clip = Window.GetWindow(frame)?.WindowState == WindowState.Maximized || frame.Margin.Left == 0
            ? null
            : new RectangleGeometry(new Rect(args.NewSize), 6, 6);
    }

    // 文字和实例说明仍可显示悬停提示，按下时不要将鼠标交给外层复选框。
    private void IgnoreOptionLabelPress(object sender, System.Windows.Input.MouseButtonEventArgs args) =>
        args.Handled = true;

    private void CloseWindow(object sender, RoutedEventArgs args) =>
        Window.GetWindow((DependencyObject)sender)?.Close();

    private void ToggleWindow(object sender, RoutedEventArgs args)
    {
        if (Window.GetWindow((DependencyObject)sender) is { } window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
}
