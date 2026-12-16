using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using PCL.Core.Minecraft.Profile;

namespace PCL;

public partial class FormMain
{
    private readonly MyPageLeft _homeLeft = new() { Width = 0 };
    private bool _showingLaunch;
    private IInputElement? _focusBeforeAccount;

    private void NavKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter)) return;
        ((MyRadioButton)sender).SetChecked(true, true, true);
        e.Handled = true;
    }

    internal void RefreshAccount()
    {
        var current = ProfileService.Current;
        if (!_showingLaunch && AccountTitle != null)
            AccountTitle.Text = ModMain.frmLaunchLeft?.AccountHeading ?? "账号与皮肤";
        AccountName.Text = current?.UserName ?? "登录";
        AccountButton.ToolTip = current is null ? "登录或添加账号" : current.UserName + " · 账号与皮肤";
        var skin = current is null ? null : ModMain.frmLoginProfileSkin?.Skin;
        if (skin is null)
        {
            AccountSkin.ClearValue(Image.SourceProperty);
            AccountHat.ClearValue(Image.SourceProperty);
            return;
        }

        // 直接使用现有皮肤加载器的头像及外层，避免标题栏再次请求皮肤。
        AccountSkin.SetBinding(Image.SourceProperty, new Binding(nameof(Image.Source)) { Source = skin.ImgBack });
        AccountHat.SetBinding(Image.SourceProperty, new Binding(nameof(Image.Source)) { Source = skin.ImgFore });
    }

    private void AccountButton_Click(object sender, RoutedEventArgs e)
    {
        if (AccountLayer.Visibility == Visibility.Visible) DismissAccount(sender, e);
        else ShowAccountPanel();
    }

    internal void ShowAccountPanel()
    {
        if (AccountLayer.Visibility != Visibility.Visible)
            _focusBeforeAccount = Keyboard.FocusedElement;
        AccountTitle.Text = _showingLaunch ? "启动进度" : ModMain.frmLaunchLeft?.AccountHeading ?? "账号与皮肤";
        AccountLayer.Visibility = Visibility.Visible;
        AccountLayer.Focus();
        AccountBody.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    internal void ShowLaunchProgress(bool launching)
    {
        if (_showingLaunch == launching) return;
        _showingLaunch = launching;
        if (launching) ShowAccountPanel();
        else DismissAccount(this, EventArgs.Empty);
    }

    private void DismissAccount(object sender, EventArgs e)
    {
        if (AccountLayer.Visibility != Visibility.Visible) return;
        if (!_showingLaunch) ModMain.frmLaunchLeft?.CancelAccountEdit();
        AccountLayer.Visibility = Visibility.Hidden;
        if (_focusBeforeAccount is UIElement { IsVisible: true, IsEnabled: true } element) element.Focus();
        else AccountButton.Focus();
        _focusBeforeAccount = null;
    }
}
