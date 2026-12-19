using System.Windows;
using System.Windows.Input;
using PCL.Core.App;
using PCL.Core.App.Localization;

namespace PCL;

public partial class PageSpeedRight
{
    public PageSpeedRight()
    {
        InitializeComponent();
        Loaded += (_, _) => Init();
    }

    private void Init()
    {
        PanBack.ScrollToHome();
        RefreshEmptyState();
    }

    internal void RefreshEmptyState()
    {
        EmptyCard.Visibility = PanMain.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (EmptyCard.Visibility == Visibility.Collapsed) return;
        EmptyMessage.Text = Lang.IsChineseMainland ? "暂无下载任务" : Lang.Text("Download.Comp.List.NoMatchingResults");
        DownloadActions.Visibility = Config.Preference.Hide.PageDownload && !PageSetupUI.HiddenForceShow
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TransferHistory_Click(object sender, MouseButtonEventArgs e) =>
        LauncherMigrationDialog.Show(history: true);

    private void Browse_Click(object sender, MouseButtonEventArgs e)
    {
        if (Config.Preference.Hide.PageDownload && !PageSetupUI.HiddenForceShow) return;
        ModMain.frmMain.PageChange(FormMain.PageType.Download, sender == BrowsePacks
            ? FormMain.PageSubType.DownloadPack : FormMain.PageSubType.DownloadInstall);
    }
}
