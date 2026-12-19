using System.IO;
using PCL.Core.App;
using PCL.Core.UI;
using PCL.Network;

namespace PCL;

internal static class LauncherMigrationDialog
{
    private static bool _scanning;

    private static bool _startupReady, _instancesReady, _offered;

    internal static void StartupDialogsFinished()
    {
        _startupReady = true;
        TryOfferHistory();
    }

    internal static void StartupInstancesLoaded()
    {
        _instancesReady = true;
        TryOfferHistory();
    }

    private static void TryOfferHistory()
    {
        if (_offered || !_startupReady || !_instancesReady || !GameDirectories.OfferHistory) return;
        _offered = true;
        ShowHistoryFolders(automatic: true);
    }

    internal static async void ShowHistoryFolders(bool automatic = false)
    {
        if (_scanning || (!automatic && Busy())) return;
        _scanning = true;
        try
        {
            var folders = await Task.Run(GameDirectories.FindHistory);
            var main = ModMain.frmMain;
            if (main == null || !main.IsVisible) return;
            if (folders.Count == 0)
            {
                States.Game.HistoryReviewed = true;
                if (!automatic) HintService.Hint("没有待接入的历史目录。也可以选择「添加已有文件夹」。", HintType.Info);
                return;
            }
            if (Busy()) return;
            var window = new GameFolderChoice(folders) { Owner = main };
            window.ShowDialog();
            States.Game.HistoryReviewed = true;
            if (window.Choice == GameFolderChoice.Action.Skip || Busy()) return;
            var selected = window.Selected;
            if (window.Choice == GameFolderChoice.Action.Copy)
            {
                InstanceTransferWindow.OpenCopy(selected.Location, GameDirectories.DefaultPath);
                return;
            }

            // 已明确原地使用。复核来源并备份，对此入口不导入其他启动器的设置。
            var root = TransferGuard.Root(selected.Location);
            var name = selected.Name.IndexOfAny(['>', '|']) < 0 ? selected.Name : new DirectoryInfo(root).Name;
            var folder = new LauncherMigration.GameFolder(root + "\\", name);
            var migration = new LauncherMigration { Selected = folder };
            migration.Folders.Add(folder.Path, folder);
            foreach (var dir in new DirectoryInfo(TransferGuard.Under(root, "versions")).EnumerateDirectories())
                folder.Instances.Add(dir.Name, new());
            var result = migration.Apply([folder], global: false, overwrite: false, switchFolder: true);
            if (result.Active != null)
            {
                PageSelectLeft.RefreshAfterMigration(result.Active);
                HintService.Hint("已接入游戏目录，原版本保留在原处。", HintType.Success);
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "接入历史游戏目录失败", ModBase.LogLevel.Debug);
            ModMain.MyMsgBox("请确认目录仍存在、配置可读，且没有使用目录联接。\n" + ex.Message, "无法接入游戏目录", isWarn: true);
        }
        finally { _scanning = false; }
    }

    private static bool Busy()
    {
        if (!ModWatcher.hasRunningMinecraft && ModLaunch.mcLaunchLoader.State != ModBase.LoadState.Loading &&
            ModInstanceList.mcInstanceListLoader.State != ModBase.LoadState.Loading &&
            ModFolder.mcFolderListLoader.State != ModBase.LoadState.Loading &&
            !ModNet.HasDownloadingTask(true)) return false;
        HintService.Hint("请关闭游戏并等待启动、下载和实例加载结束。", HintType.Info);
        return true;
    }

    public static void Show(string? instance = null, bool history = false)
    {
        if (_scanning || Busy()) return;
        var window = new InstanceTransferWindow(instance, history) { Owner = ModMain.frmMain };
        window.ShowDialog();
        if (window.RefreshPath is { } path) PageSelectLeft.RefreshAfterMigration(path);
    }

    public static async void UseInPlace()
    {
        if (_scanning || Busy()) return;
        int? choice = ModMain.MyMsgBoxSelect([
            new MyListItem { Title = "PCL / PCL CE", Info = "启动器目录及本机共享设置（注册表或 AppData）", Height = 52 },
            new MyListItem { Title = "HMCL", Info = "启动器目录及本机共享游戏目录列表", Height = 52 },
            new MyListItem { Title = "Minecraft 官方启动器", Info = "选择含 launcher_profiles 文件的 .minecraft 目录", Height = 52 },
            new MyListItem { Title = "PigLauncher", Info = "导入旧版或另一份 PL 的本地设置", Height = 52 },
            new MyListItem { Title = "已有游戏目录", Info = "选择含 versions 的游戏目录", Height = 52 }
        ], "沿用原目录", "选择目录", "取消");
        if (choice == null) return;

        _scanning = true;
        try
        {
            string source = choice switch { 0 => "PCL", 1 => "HMCL", 2 => "Minecraft", 3 => "PL", _ => "Folder" };
            var initial = source == "Minecraft" && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIGLAUNCHER_TEST_ROOT"))
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft")
                : ModBase.exePath;
            var root = SystemDialogs.SelectFolder(source == "Minecraft" ? "选择官方启动器的游戏目录" :
                $"选择 {source} 启动器所在目录，或仅选择游戏目录", initial);
            if (string.IsNullOrWhiteSpace(root)) return;
            var plan = await Task.Run(() => LauncherMigration.Scan(root, source, includeShared: true));
            string warnings = string.Join("\n", plan.Warnings.Take(4));
            if (plan.Warnings.Count > 4) warnings += $"\n另有 {plan.Warnings.Count - 4} 条提示。";

            var folders = plan.Folders.Values.OrderByDescending(f => f == plan.Selected).ToList();
            var options = folders.Select(f => new MyListItem
            {
                Title = $"{f.Name}  ·  {f.Instances.Count} 个实例",
                Info = f.Path, ToolTip = f.Path, Height = 52, Type = MyListItem.CheckType.CheckBox, Checked = true
            }).ToList();
            int globalIndex = options.Count;
            if (plan.GlobalPreview.Length > 0)
                options.Add(new MyListItem
                {
                    Title = "全局设置", Info = plan.GlobalPreview, ToolTip = plan.GlobalPreview,
                    Height = 52, Type = MyListItem.CheckType.CheckBox, Checked = true
                });
            if (options.Count == 0)
            {
                ModMain.MyMsgBox("未找到可迁移的设置或有效的游戏目录。请检查启动器类型和所选目录。\n" + warnings, "未找到配置");
                return;
            }
            var picks = ModMain.MyMsgBoxMultiSelect(options, $"选择要迁移的 {source} 配置", "查看预览", "取消");
            if (picks == null) return;
            bool global = picks.Contains(globalIndex);
            var chosen = folders.Where((_, index) => picks.Contains(index)).ToList();
            var preview = new List<string>();
            if (global)
            {
                var settings = plan.Global;
                string memory = settings.MemoryMode switch
                {
                    0 => "自动分配内存",
                    1 when settings.MemoryTick is { } tick => $"内存上限 {PageSetupLaunch.GetRamFromTick(tick):0.#} GiB",
                    _ => ""
                };
                string window = settings.WindowMode switch
                {
                    0 => "全屏", 1 => "默认窗口", 2 => "跟随启动器", 4 => "最大化",
                    3 when settings.Width != null && settings.Height != null => $"{settings.Width} × {settings.Height}",
                    _ => ""
                };
                preview.Add($"全局设置包含{plan.GlobalPreview}。\n" +
                    string.Join("  ·  ", new[] { memory, window }.Where(s => s.Length > 0)));
            }
            if (chosen.Count > 0)
            {
                var active = chosen[0];
                var instances = chosen.SelectMany(f => f.Instances.Values).ToList();
                preview.Add($"复用 {chosen.Count} 个目录、{instances.Count} 个实例，切换到 {active.Name}" +
                    (active.SelectedInstance is { } id ? $" 中的 {id}。" : "。"));
                preview.Add($"版本隔离开启 {instances.Count(o => o.Isolated == true)} 个，关闭 {instances.Count(o => o.Isolated == false)} 个。" +
                    $"有独立内存配置的实例共 {instances.Count(o => o.MemoryMode is 0 or 1)} 个。");
                preview.Add("存档和模组留在原处。原目录将写入缓存和实例设置，已有的 PCL CE 实例设置（含启动命令）仍会生效。请先关闭其他启动器，只复用可信目录。");
            }
            if (warnings.Length > 0) preview.Add(warnings);
            preview.Add("不复制账号、命令或 Java 路径。选择“仅补缺”会保留冲突设置，“使用来源”会覆盖同项。");
            var answer = ModMain.MyMsgBox(string.Join("\n\n", preview), "确认迁移", "仅补缺", "使用来源", "取消");
            if (answer is not (1 or 2) || Busy()) return;
            ModAnimation.AniControlEnabled++;
            LauncherMigration.Result result;
            try
            {
                result = plan.Apply(chosen, global, answer == 2, switchFolder: true);
                if (global)
                {
                    ModMain.frmSetupLaunch?.Reload();
                    ModMain.frmSetupGameManage?.Reload();
                }
            }
            finally { ModAnimation.AniControlEnabled--; }
            if (result.Active != null) PageSelectLeft.RefreshAfterMigration(result.Active);
            HintService.Hint($"新增 {result.Added} 个目录，更新 {result.Updated} 项设置，保留 {result.Kept} 组冲突设置。", HintType.Success);
        }
        catch (Exception ex)
        {
            ModMain.MyMsgBox($"迁移未完成。请检查目录是否仍存在、配置格式和读写权限。\n{ex.GetType().Name}",
                "无法迁移配置", isWarn: true);
        }
        finally { _scanning = false; }
    }
}
