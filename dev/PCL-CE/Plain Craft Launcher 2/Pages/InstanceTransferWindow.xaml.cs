using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCL.Core.App;
using PCL.Core.UI;

namespace PCL;

public partial class InstanceTransferWindow : Window
{
    private readonly List<(CheckBox Pick, TransferSelection Item, TextBlock Note)> _rows = [];
    private readonly Dictionary<TransferData, CheckBox> _choices = [];
    private readonly Dictionary<TransferSelection, InstancePreferences> _custom = [];
    private readonly ManualResetEventSlim _gate = new(true);
    private CancellationTokenSource? _job;
    private TransferPlan? _plan;
    private string _sourcePath = "";
    private int _sourceType;
    private bool _done;
    public string? RefreshPath { get; private set; }

    private static readonly (TransferData Key, string Title, string Hint)[] Categories =
    [
        (TransferData.Mods, "模组", "只复制选中的本地模组，不会下载你已删掉的模组。"),
        (TransferData.Config, "模组配置", "复制模组的设置文件。保存在世界里的设置会跟随存档。"),
        (TransferData.Worlds, "存档", "复制完整世界。切到「按文件」可以单独选择要保留的世界。"),
        (TransferData.Packs, "资源包与光影", "复制本地资源包、材质包和光影包。"),
        (TransferData.Game, "游戏设置与服务器", "复制按键、画面等游戏设置和多人服务器列表。"),
        (TransferData.Maps, "地图与投影", "复制小地图记录、路径点和建筑投影文件。"),
        (TransferData.Scripts, "整合包脚本与资源", "复制整合包的脚本、配方和资源。脚本可以运行代码，请确认来源可信。"),
        (TransferData.Media, "截图与录像", "复制游戏截图和回放文件。录制内容可能占用较多空间。"),
        (TransferData.Backups, "备份", "复制备份目录中的历史副本。当前世界请在「存档」中选择。")
    ];

    private static CheckBox CategoryBox(TransferData key, string title, string hint)
    {
        var box = new CheckBox { Content = title, Tag = key, ToolTip = hint };
        ToolTipService.SetPlacement(box, PlacementMode.Bottom);
        return box;
    }

    public InstanceTransferWindow(string? instance = null, bool history = false)
    {
        InitializeComponent();
        MinWidth = Math.Min(MinWidth, SystemParameters.WorkArea.Width - 24);
        MinHeight = Math.Min(MinHeight, SystemParameters.WorkArea.Height - 32);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 32);
        Preferences.UseDropDown();
        ShowDirectoryTail(Source, SourcePreview);
        ShowDirectoryTail(Target, TargetPreview);
        Target.Text = GameDirectories.DefaultPath;
        DefaultTarget.ToolTip = GameDirectories.DefaultPath;
        // 常规入口不预填与默认目标相同的来源。实例右键入口仍保留指定版本。
        if (instance != null || !string.Equals(ModFolder.mcFolderSelected, Target.Text, StringComparison.OrdinalIgnoreCase))
            Source.Text = ModFolder.mcFolderSelected ?? "";
        foreach (var (key, title, hintText) in Categories)
        {
            var check = CategoryBox(key, title, hintText);
            check.IsChecked = _batchData.HasFlag(key);
            check.Checked += CategoryChanged;
            check.Unchecked += CategoryChanged;
            _choices.Add(key, check);
            DataTypes.Children.Add(check);
        }
        RefreshContents();
        Source.TextChanged += (_, _) => ResetRows();
        SourceType.SelectionChanged += (_, _) => ResetRows();
        Loaded += async (_, _) =>
        {
            if (history) ShowHistory();
            else if (instance != null) await Scan(instance);
        };
    }

    // 仅缩短非编辑状态下的显示。输入框、悬停提示、复制和实际迁移始终使用原始路径。
    private static void ShowDirectoryTail(TextBox input, TextBlock preview)
    {
        void Refresh()
        {
            preview.Visibility = Visibility.Collapsed;
            // WPF 仍会为 "" 打开只有边框的提示。清空或编辑路径时撤掉提示。
            var path = input.Text;
            bool showPath = !input.IsKeyboardFocusWithin && !string.IsNullOrWhiteSpace(path);
            input.ToolTip = showPath ? path : null;
            if (!showPath || input.ActualWidth <= 0) return;
            var width = input.ActualWidth - input.Padding.Left - input.Padding.Right - 4;
            var face = new Typeface(input.FontFamily, input.FontStyle, input.FontWeight, input.FontStretch);
            bool Fits(string value) => new FormattedText(value, input.Language.GetEquivalentCulture(),
                FlowDirection.LeftToRight, face, input.FontSize, input.Foreground,
                VisualTreeHelper.GetDpi(input).PixelsPerDip).WidthIncludingTrailingWhitespace <= width;
            if (Fits(path)) return;

            var root = Path.GetPathRoot(path) ?? "";
            var parts = path[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return;
            var tail = parts[^1];
            for (int i = parts.Length - 2; i > 0; i--)
            {
                var next = parts[i] + "\\" + tail;
                if (!Fits(root + "…\\" + next)) break;
                tail = next;
            }
            preview.Text = root + "…\\" + tail;
            preview.Visibility = Visibility.Visible;
        }
        input.TextChanged += (_, _) => Refresh();
        input.SizeChanged += (_, _) => Refresh();
        input.IsKeyboardFocusWithinChanged += (_, _) => Refresh();
        Refresh();
    }

    // 首次选择只提供候选目录。扫描、预览、确认继续共用常规复制流程。
    internal static void OpenCopy(string source, string target)
    {
        var window = new InstanceTransferWindow { Owner = ModMain.frmMain };
        window.Source.Text = source;
        window.Target.Text = target;
        window.Loaded += async (_, _) => await window.Scan(null);
        window.ShowDialog();
        if (window.RefreshPath is { } path) PageSelectLeft.RefreshAfterMigration(path);
    }

    private static string Size(long bytes) => bytes >= 1073741824 ? $"{bytes / 1073741824d:N2} GiB" :
        bytes >= 1048576 ? $"{bytes / 1048576d:N1} MiB" : $"{bytes / 1024d:N1} KiB";

    private void SetView(FrameworkElement view, string heading, string status)
    {
        foreach (var element in new FrameworkElement[] { Editor, History, Review })
            element.Visibility = element == view ? Visibility.Visible : Visibility.Collapsed;
        Back.Content = view == History || _done ? "返回迁移" : "返回修改";
        Back.Visibility = view == Editor ? Visibility.Collapsed : Visibility.Visible;
        Next.Visibility = view == History ? Visibility.Collapsed : Visibility.Visible;
        HistoryButton.Visibility = view == History ? Visibility.Collapsed : Visibility.Visible;
        Heading.Text = heading;
        Status.Text = status;
    }

    private async Task Run(Func<CancellationToken, IProgress<string>, Task> work, bool pause = false, bool cancel = true)
    {
        if (_job != null) return;
        _gate.Set();
        using var cts = _job = new CancellationTokenSource();
        Editor.IsEnabled = History.IsEnabled = HistoryButton.IsEnabled = Next.IsEnabled = Back.IsEnabled = false;
        Meter.Visibility = Visibility.Visible;
        Meter.IsIndeterminate = true;
        Pause.Content = "暂停";
        Pause.Visibility = pause ? Visibility.Visible : Visibility.Collapsed;
        CancelTask.Visibility = cancel ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = "正在核对文件，请稍候…";
        var progress = new Progress<string>(text =>
        {
            if (_job != cts) return;
            Status.Text = text;
            var parts = text.Split(' ', 3);
            if (parts.Length >= 2 && parts[1].Split('/') is [var n, var total] &&
                int.TryParse(n, out int count) && int.TryParse(total, out int max) && max > 0)
            {
                Meter.IsIndeterminate = false;
                Meter.Value = 100d * count / max;
            }
            if (text.StartsWith("提交已验证"))
                Pause.Visibility = CancelTask.Visibility = Visibility.Collapsed;
        });
        try { await work(cts.Token, progress); }
        catch (OperationCanceledException) { Status.Text = "任务已停止。已暂存的迁移可从「迁移记录」继续。"; }
        catch (Exception ex)
        {
            Status.Text = "未完成  ·  " + ex.Message;
            if (pause && Review.IsVisible)
            {
                _done = true;
                Next.Content = "查看迁移记录";
            }
        }
        finally
        {
            _job = null;
            Editor.IsEnabled = History.IsEnabled = HistoryButton.IsEnabled = Next.IsEnabled = Back.IsEnabled = true;
            Pause.Visibility = CancelTask.Visibility = Meter.Visibility = Visibility.Collapsed;
        }
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_gate.IsSet) { _gate.Reset(); Pause.Content = "继续"; }
        else { _gate.Set(); Pause.Content = "暂停"; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { _job?.Cancel(); _gate.Set(); }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_job != null)
        {
            e.Cancel = true;
            Status.Text = "任务尚未结束，请先取消或等待提交完成。";
        }
        else _gate.Dispose();
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        var path = SystemDialogs.SelectFolder("选择来源目录", Source.Text);
        if (path.Length > 0) Source.Text = path;
    }

    private void Target_Click(object sender, RoutedEventArgs e)
    {
        var path = SystemDialogs.SelectFolder("选择已有游戏目录或空目录", Target.Text);
        if (path.Length > 0) Target.Text = path;
    }

    private void DefaultTarget_Click(object sender, RoutedEventArgs e) => Target.Text = GameDirectories.DefaultPath;

    private string TargetDirectory()
    {
        if (string.IsNullOrWhiteSpace(Target.Text)) throw new InvalidDataException("请先选择目标目录。");
        return LauncherMigration.LocalDirectory(Target.Text.Trim());
    }

    private void ResetRows()
    {
        _sourcePath = "";
        Rows.Children.Clear();
        _rows.Clear();
        _custom.Clear();
        RefreshContents();
        RowScroll.ScrollToTop();
        Empty.Visibility = Visibility.Visible;
        EmptyTitle.Text = "扫描后选择要迁移的实例";
        EmptyHint.Text = "指定来源并点击「扫描」。扫描和预览期间不会写入游戏文件。";
        CountLabel.Text = "来源实例";
        SelectAll.IsEnabled = ClearSelection.IsEnabled = false;
        Status.Text = "迁入实例默认开启隔离。同名时保留两份，共享依赖冲突时停止。";
    }

    // 未接入的历史实例不能调用 McInstance.Load（会初始化配置）。仅从版本清单识别封面。
    private static string SourceCover(TransferSelection item)
    {
        try
        {
            var json = LauncherMigration.ReadJson(TransferGuard.Under(item.InstancePath, item.Id + ".json"));
            if (json == null) return "Islands";
            var names = (json["libraries"] as JsonArray)?.OfType<JsonObject>()
                .Select(lib => lib["name"]?.ToString() ?? "").ToArray() ?? [];
            bool Has(string prefix) => names.Any(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (Has("net.neoforged:")) return "NeoForge";
            if (Has("net.minecraftforge:forge:") || Has("net.minecraftforge:fmlloader:")) return "Forge";
            if (Has("org.quiltmc:quilt-loader:")) return "Quilt";
            if (Has("net.fabricmc:fabric-loader:") || Has("net.legacyfabric:")) return "Fabric";
            if (Has("optifine:OptiFine:")) return "OptiFine";
            if (json["type"]?.ToString() == "snapshot") return "Snapshot";
            if (json["mainClass"]?.ToString() == "net.minecraft.client.main.Main") return "Vanilla";
        }
        catch (Exception ex) when (LauncherMigration.IsReadError(ex)) { /* 无法识别时使用通用封面。 */ }
        return "Islands";
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await Scan(null);
    private Task Scan(string? selected) => Run(async (token, _) =>
    {
        ResetRows();
        _sourcePath = Source.Text.Trim();
        if (_sourcePath.Length == 0)
        {
            Status.Text = "请先选择来源目录。";
            return;
        }
        Status.Text = "正在只读扫描来源目录…";
        _sourceType = SourceType.SelectedIndex;
        var sourceKind = new[] { "Folder", "PL", "PCL", "HMCL", "Minecraft", "Single" }[_sourceType];
        var warnings = new List<string>();
        var covers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var items = await Task.Run(() =>
        {
            List<TransferSelection> found = [];
            var path = LauncherMigration.LocalDirectory(_sourcePath);
            if (sourceKind == "Single")
            {
                var version = new DirectoryInfo(path);
                var root = version.Parent?.Name.Equals("versions", StringComparison.OrdinalIgnoreCase) == true
                    ? version.Parent.Parent!.FullName : path;
                var options = TransferSettings.ReadInstance(path);
                found.Add(new TransferSelection(root, version.Name) { InstancePath = path, Options = options, SourceFingerprint = TransferGuard.SourceFingerprint(path, version.Name),
                    RunningDirectory = options.RunningDirectory ?? (options.Isolated == false ? root : path),
                    ConfirmedData = options.Isolated == true && options.RunningDirectory == null });
            }
            else
            {
                var scan = LauncherMigration.Scan(path, sourceKind, includeShared: true, forTransfer: true);
                warnings.AddRange(scan.Warnings);
                foreach (var folder in scan.Folders.Values)
                    foreach (var id in folder.Instances.Keys)
                    {
                        token.ThrowIfCancellationRequested();
                        found.Add(InstanceTransfer.Select(folder, id, scan.Global));
                    }
            }
            foreach (var item in found)
            {
                token.ThrowIfCancellationRequested();
                covers[item.InstancePath] = SourceCover(item);
            }
            return found;
        }, token);
        token.ThrowIfCancellationRequested();
        Empty.Visibility = Visibility.Collapsed;
        // 实例库已经解析过的实例沿用主界面的封面。
        if (ModInstanceList.mcInstanceListLoader.State == ModBase.LoadState.Finished)
            foreach (var group in ModInstanceList.mcInstanceList.Values)
                foreach (var loaded in group)
                    covers[Path.TrimEndingDirectorySeparator(loaded.PathInstance)] = PigArtwork.Key(loaded);
        foreach (var item in items)
        {
            var name = new TextBlock { Text = item.Id, FontSize = 14, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            var note = new TextBlock { FontSize = 12, Margin = new Thickness(0,3,0,0),
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(name);
            label.Children.Add(note);
            var art = new Border { Width = 68, Height = 40, CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,10,0),
                Background = new ImageBrush(PigArtwork.Get(covers.GetValueOrDefault(item.InstancePath, "Islands")))
                    { Stretch = Stretch.UniformToFill } };
            RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.NearestNeighbor);
            var content = new DockPanel();
            content.Children.Add(art);
            content.Children.Add(label);
            var pick = new CheckBox { Content = content, ToolTip = item.InstancePath, IsChecked = selected == item.Id };
            System.Windows.Automation.AutomationProperties.SetName(pick, item.Id);
            var modify = new Button { Content = "调整", Padding = new Thickness(10,4,10,4), MinHeight = 30,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = "调整 " + item.Id + " 的数据位置与内容" };
            modify.Click += (_, _) => OpenAdjustment(item, note);
            var row = new DockPanel();
            DockPanel.SetDock(modify, Dock.Right);
            row.Children.Add(modify);
            row.Children.Add(pick);
            var background = new Border { Child = row, Style = (Style)FindResource("RowBackground") };
            void SelectionChanged(object sender, RoutedEventArgs e)
            {
                background.Tag = pick.IsChecked == true ? "Selected" : null;
                if (!_selectingAll) Counts();
            }
            pick.Checked += SelectionChanged;
            pick.Unchecked += SelectionChanged;
            background.Tag = pick.IsChecked == true ? "Selected" : null;
            Rows.Children.Add(background);
            _rows.Add((pick, item, note));
            Describe(item, note);
        }
        if (items.Count == 0)
        {
            EmptyTitle.Text = "未发现可迁移的实例";
            EmptyHint.Text = "请检查来源类型和路径。游戏目录下应包含 versions 文件夹。";
            Empty.Visibility = Visibility.Visible;
        }
        SelectAll.IsEnabled = ClearSelection.IsEnabled = items.Count > 0;
        Counts();
        Status.Text = (items.Count > 0 ? "已完成只读扫描。请核对数据位置与目标目录。" : "未发现可用版本，请确认来源类型和路径。") +
            (warnings.Count > 0 ? "\n" + string.Join("\n", warnings) : "");
    });

    private void Describe(TransferSelection item, TextBlock note)
    {
        var label = !item.ConfirmedData ? "需确认数据位置" :
            item.RunningDirectory == item.InstancePath ? "独立数据" : "共享或自定义数据";
        note.Text = $"{label}{(item.FileSelection != null ? " · 已单独设置" : "")}  ·  {item.RunningDirectory ?? item.SourceRoot}";
        note.ToolTip = note.Text;
        note.SetResourceReference(TextBlock.ForegroundProperty, item.ConfirmedData ? "ColorBrushGray2" : "ColorBrush2");
    }

    private void Counts()
    {
        CountLabel.Text = $"已选 {_rows.Count(r => r.Pick.IsChecked == true)} / {_rows.Count} 个实例";
        RefreshContents();
    }
    private bool _selectingAll;
    private void SelectRows(bool selected)
    {
        _selectingAll = true;
        try { foreach (var row in _rows) row.Pick.IsChecked = selected; }
        finally { _selectingAll = false; Counts(); }
    }
    private void All_Click(object sender, RoutedEventArgs e) => SelectRows(true);
    private void Clear_Click(object sender, RoutedEventArgs e) => SelectRows(false);

    private void SetBatchSelection(TransferSelection item)
    {
        item.Preferences = _custom.GetValueOrDefault(item, Preferences.Selected);
        item.Data = item.FileSelection?.Data ?? _batchData;
        if (item.Preferences != InstancePreferences.None) item.Data |= TransferData.Preferences;
    }

    private void Batch_Click(object sender, RoutedEventArgs e)
    {
        // 批量操作不把一个实例的文件名套用到另一个实例，也不展开半选分类。
        var updates = _choices.Where(p => p.Value.Visibility == Visibility.Visible && p.Value.IsChecked != null)
            .Select(p => (p.Key, Value: p.Value.IsChecked == true)).ToList();
        foreach (var (key, value) in updates)
            _batchData = value ? _batchData | key : _batchData & ~key;
        _custom.Clear();
        foreach (var row in _rows)
        {
            if (row.Item.FileSelection is { } files)
                foreach (var (key, value) in updates)
                    if (key != TransferData.Worlds && files.CategoryState(key) != null)
                        files.SetCategory(key, value);
            Describe(row.Item, row.Note);
        }
        RefreshContents();
        Status.Text = "已应用批量设置。保留各实例的存档、额外文件和部分勾选的分类。";
    }

    private bool Adjust(TransferSelection item)
    {
        var window = new Window
        {
            Owner = this, Title = "调整迁移内容", Width = Math.Min(640, ActualWidth), Height = Math.Min(730, ActualHeight),
            MinWidth = Math.Min(480, ActualWidth), MinHeight = Math.Min(440, ActualHeight),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        MigrationStyles.Apply(window);
        var panel = new DockPanel { Margin = new Thickness(20,14,20,16) };
        var heading = new TextBlock { Text = item.Id, ToolTip = item.Id, FontWeight = FontWeights.SemiBold, FontSize = 18,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0,0,0,12) };
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        var body = new StackPanel { Margin = new Thickness(0,0,8,0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,14,0,0) };
        var save = new Button { Content = "确认数据来源与内容", Style = (Style)window.FindResource("Primary") };
        actions.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0,0,8,0) });
        actions.Children.Add(save);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        var scroll = new ScrollViewer { Content = body, Style = (Style)window.FindResource("MigrationScroll") };
        panel.Children.Add(new Border { Style = (Style)window.FindResource("Card"), Padding = new Thickness(16,6,8,12), Child = scroll });
        window.Content = panel;
        void Label(string text) => body.Children.Add(new TextBlock { Text = text,
            Style = (Style)window.FindResource("Section"), Margin = new Thickness(0,12,0,7) });
        Label("迁入后的实例名");
        var name = new TextBox { Text = item.TargetId };
        body.Children.Add(name);
        Label("实际存档和模组所在目录");
        var dir = new TextBox { Text = item.RunningDirectory ?? "" };
        body.Children.Add(dir);
        var buttons = new WrapPanel { Margin = new Thickness(0,8,0,0) };
        body.Children.Add(buttons);
        var view = new TransferViewSwitch();
        var clear = new Button { Content = "全不选", Style = (Style)window.FindResource("Quiet"), IsEnabled = false };
        var contentHeading = new DockPanel { Margin = new Thickness(0,10,0,6) };
        DockPanel.SetDock(clear, Dock.Right);
        contentHeading.Children.Add(clear);
        contentHeading.Children.Add(new TextBlock { Text = "本实例迁移内容", Style = (Style)window.FindResource("Section"),
            Margin = new Thickness(0,0,12,0) });
        contentHeading.Children.Add(view);
        body.Children.Add(contentHeading);

        var localPreferences = new InstancePreferencePicker
        {
            Selected = _custom.GetValueOrDefault(item, Preferences.Selected),
            Margin = new Thickness(0, 0, 0, 6)
        };
        body.Children.Add(localPreferences);
        var categories = new UniformGrid { Columns = 2 };
        var tree = new TransferFileTree { Height = 210 };
        var hint = new TextBlock { Style = (Style)window.FindResource("Caption"), Margin = new Thickness(0,6,0,0) };
        body.Children.Add(categories);
        body.Children.Add(tree);
        body.Children.Add(hint);
        // 目录树负责自己的滚动。预留下方说明的位置，避免普通尺寸下出现两条滚动条。
        scroll.ScrollChanged += (_, args) =>
        {
            if (args.OriginalSource != scroll || !tree.IsVisible || scroll.ViewportHeight <= 0) return;
            double top = tree.TranslatePoint(new Point(), body).Y;
            tree.Height = Math.Clamp(Math.Floor(scroll.ViewportHeight - top - hint.DesiredSize.Height - 2), 120, 300);
        };

        TransferFileSelection? draft = null;
        bool changing = false;
        int request = 0;
        void Refresh()
        {
            bool files = view.Files;
            tree.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
            categories.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
            localPreferences.Visibility = categories.Visibility;
            categories.IsEnabled = clear.IsEnabled = save.IsEnabled = draft != null;
            if (draft == null) return;
            changing = true;
            try
            {
                foreach (CheckBox choice in categories.Children)
                    choice.IsChecked = draft.CategoryState((TransferData)choice.Tag);
            }
            finally { changing = false; }
            hint.Text = !draft.Independent ? "共享或自定义目录下的存档请在「按文件」中逐个勾选。"
                : files ? "存档按整个世界迁移。请只选择确认属于此实例的内容。"
                : "切到「按文件」可逐个选择存档、子目录和其他文件。";
            if (files) tree.Bind(draft);
        }
        void Change(object sender, RoutedEventArgs e)
        {
            if (changing || draft == null || sender is not CheckBox { Tag: TransferData key, IsChecked: bool value }) return;
            try { draft.SetCategory(key, value); Refresh(); }
            catch (Exception ex) { hint.Text = ex.Message; }
        }
        foreach (var (key, title, hintText) in Categories)
        {
            var choice = CategoryBox(key, title, hintText);
            choice.Checked += Change;
            choice.Unchecked += Change;
            categories.Children.Add(choice);
        }
        view.ShowFiles(SelectionView.Files || !item.ConfirmedData);
        view.Changed += (_, _) => Refresh();
        clear.Click += (_, _) =>
        {
            draft?.Clear();
            Refresh();
        };
        void Invalidate()
        {
            request++;
            draft = null;
            tree.Bind(null);
            hint.Text = string.IsNullOrWhiteSpace(dir.Text) ? "请先选择实际存档和模组所在目录。" : "请点击「重新读取」核对目录。";
            Refresh();
        }
        async void ListData(bool reread = false)
        {
            var last = draft;
            Invalidate();
            if (string.IsNullOrWhiteSpace(dir.Text)) return;
            var current = request;
            hint.Text = "正在读取目录…";
            try
            {
                var data = LauncherMigration.LocalDirectory(dir.Text.Trim());
                var source = FileSource(item, data, _batchData);
                var previous = last ?? item.FileSelection;
                var files = !reread && previous != null && !previous.Append &&
                    string.Equals(data, previous.Root, StringComparison.OrdinalIgnoreCase)
                    ? previous.Clone() : await Task.Run(() => TransferFileSelection.Open(source, append: false));
                if (current != request) return;
                if (reread && previous != null) files.Clear();
                draft = files;
                Refresh();
                if (reread && previous != null) hint.Text = "已重新读取目录，请重新选择要迁移的内容。";
            }
            catch (Exception ex) { if (current == request) hint.Text = ex.Message; }
        }
        void Option(string title, Func<string> resolve, bool reread = false)
        {
            var b = new Button { Content = title, Margin = new Thickness(0,0,8,5) };
            b.Click += (_, _) =>
            {
                var path = resolve();
                if (path.Length == 0) return;
                dir.Text = path;
                ListData(reread);
            };
            buttons.Children.Add(b);
        }
        dir.TextChanged += (_, _) => Invalidate();
        Option("版本目录", () => item.InstancePath);
        Option("共享根目录", () => item.SourceRoot);
        Option("浏览…", () => SystemDialogs.SelectFolder("选择运行目录", dir.Text));
        Option("重新读取", () => dir.Text, reread: true);
        ListData();
        window.Closed += (_, _) => request++;
        save.Click += (_, _) =>
        {
            if (draft == null) return;
            try { TransferGuard.Name(name.Text.Trim()); }
            catch (Exception ex) { hint.Text = ex.Message; return; }
            item.TargetId = name.Text.Trim();
            item.RunningDirectory = draft.Root;
            item.ConfirmedData = true;
            item.FileSelection = draft;
            item.Extras.Clear();
            item.Worlds = draft.Independent ? null : new(StringComparer.OrdinalIgnoreCase);
            _custom[item] = localPreferences.Selected;
            window.DialogResult = true;
        };
        return window.ShowDialog() == true;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        _plan = null;
        _done = false;
        Next.Content = "查看预览";
        SetView(Editor, "选择实例与迁移内容", "修改后请重新预览。");
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_done) { ShowHistory(); return; }
        if (Editor.IsVisible) await Run(Preview);
        else await Run(Commit, pause: true);
    }

    private async Task Preview(CancellationToken token, IProgress<string> progress)
    {
        _plan = null;
        var items = _rows.Where(r => r.Pick.IsChecked == true).Select(r => r.Item).ToList();
        if (string.IsNullOrWhiteSpace(Source.Text)) throw new InvalidOperationException("请先选择来源目录。");
        if (items.Count == 0 || _sourcePath != Source.Text.Trim() || SourceType.SelectedIndex != _sourceType)
            throw new InvalidOperationException("请先扫描当前来源并选择实例。");
        var target = TargetDirectory();
        if (SelectionView.Files && _visibleFiles == null)
            throw new InvalidOperationException("请先确认当前实例的数据目录，并等待读取完成。");
        foreach (var item in items)
        {
            SetBatchSelection(item);
            item.ExistingTarget = false;
        }
        // 新任务只复制本地文件。旧任务的恢复和撤销仍按原记录处理。
        var plan = await Task.Run(() => InstanceTransfer.Prepare(target, items, move: false, allowDownload: false,
            token: token, progress: progress), token);
        var text = new StringBuilder($"迁入  ·  {target}\n\n");
        foreach (var item in items)
        {
            text.AppendLine($"{item.Id}  →  {item.TargetId}  ·  独立实例");
            text.AppendLine("来源    " + item.InstancePath).AppendLine("数据    " + (item.RunningDirectory ?? "跳过"));
            var keep = item.IncludedPreferences;
            var defaults = InstancePreferences.All & ~keep;
            if (keep != InstancePreferences.None)
                text.AppendLine("按来源保留    " + InstancePreferencePicker.Names(keep) + "（仅限可识别项）");
            if (defaults != InstancePreferences.None)
                text.AppendLine("使用默认值    " + InstancePreferencePicker.Names(defaults));
            DescribeFiles(text, plan, item);
            var prefix = $@"versions\{item.TargetId}\saves\";
            var worlds = plan.Files.Where(f => f.Relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Relative[prefix.Length..].Split('\\')[0]).Distinct().ToList();
            text.AppendLine("存档    " + (worlds.Count > 0 ? string.Join("、", worlds) : "本次无存档"));
            text.AppendLine();
        }
        text.AppendLine($"计划处理 {plan.Files.Count:N0} 个文件，目标盘可用 {Size(plan.Available)}。");
        text.AppendLine("仅复制本地文件，保留原实例。同名实例会另存。");
        if (plan.NeedsRepair) text.AppendLine("部分运行文件缺失或无法校验，新实例可能无法启动。");
        if (plan.Warnings.Count > 0) text.AppendLine().AppendLine(string.Join("\n", plan.Warnings));
        token.ThrowIfCancellationRequested();
        _plan = plan;
        Summary.Text = $"{items.Count} 个实例    ·    新增 {Size(plan.AddedSize)}    ·    复用 {Size(plan.ReusedSize)}" +
            (plan.NeedsRepair ? "    ·    部分依赖待修复" : "");
        Details.Text = text.ToString();
        Details.ScrollToHome();
        Next.Content = "确认复制";
        SetView(Review, "核对迁移清单", "请先关闭游戏、其他启动器及可能写入这些目录的程序。");
    }

    private async Task Commit(CancellationToken token, IProgress<string> progress)
    {
        var plan = _plan ?? throw new InvalidOperationException("请重新预览。");
        var id = await Task.Run(() => TransferJournal.Execute(plan, progress, token, _gate));
        _done = true;
        Next.Content = "查看迁移记录";
        var label = plan.NeedsRepair ? "已复制，部分依赖待修复" : "已完成文件校验与迁移";
        Summary.Text = plan.NeedsRepair ? "请先修复缺失依赖。来源仍保留。" : "已核对目标文件。来源仍保留。";
        SetView(Review, label, $"操作记录  {id}");
        Details.Text = $"已保存到 {plan.Target}\n来源仍保留。\n\n" + Details.Text;
        // 只刷新当前目录，跨目录迁移不改变用户已选的目录和实例。
        if (string.Equals(ModFolder.mcFolderSelected?.TrimEnd('\\'), plan.Target, StringComparison.OrdinalIgnoreCase))
            RefreshPath = ModFolder.mcFolderSelected;
    }

    private void History_Click(object sender, RoutedEventArgs e) => ShowHistory();

    private void ShowHistory()
    {
        SetView(History, "迁移记录", "");
        NoRecords.Visibility = Visibility.Collapsed;
        Records.Children.Clear();
        try
        {
            foreach (var row in TransferJournal.History())
            {
                Records.Children.Add(new TextBlock { Text = row.Summary, FontSize = 14, LineHeight = 23,
                    Margin = new Thickness(0,6,0,10) });
                var buttons = new WrapPanel();
                Records.Children.Add(buttons);
                void ActionButton(string label, string warning, bool resume, Action<CancellationToken,IProgress<string>> action)
                {
                    var button = new Button { Content = label, Margin = new Thickness(0,0,8,4) };
                    if (resume) button.Style = (Style)FindResource("Primary");
                    buttons.Children.Add(button);
                    button.Click += async (_, _) =>
                    {
                        if (MessageBox.Show(this, row.Summary + "\n\n" + warning, label, MessageBoxButton.OKCancel,
                            MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                        await Run(async (token, progress) =>
                        {
                            await Task.Run(() => action(token, progress));
                            ShowHistory();
                            RefreshPath = ModFolder.mcFolderSelected;
                            Status.Text = label + "已完成。";
                        }, resume, resume);
                    };
                }
                if (row.CanResume) ActionButton("继续迁移", "将重新核对暂存文件并完成提交。如已允许联网，将继续补齐依赖。", true,
                    (token, progress) => TransferJournal.Resume(row.Id, progress, token, _gate));
                if (row.CanArchive) ActionButton("归档源实例", "确认迁入版可以正常使用后再继续。原版本将移到原磁盘的 .piglauncher-transfer 目录，暂时从实例库移除。共享文件会保留。", false,
                    (_, _) => TransferJournal.Archive(row.Id));
                if (row.CanUndo) ActionButton("撤销迁移", "将恢复已归档的来源，迁入的实例或新增数据将移入目标盘归档。共享依赖保留，发现其他改动时停止。", false,
                    (_, _) => TransferJournal.Undo(row.Id));
                var divider = new Border { Height = 1, Margin = new Thickness(0,12,0,8) };
                divider.SetResourceReference(Border.BackgroundProperty, "ColorBrushGray7");
                Records.Children.Add(divider);
            }
            if (Records.Children.Count == 0) NoRecords.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
