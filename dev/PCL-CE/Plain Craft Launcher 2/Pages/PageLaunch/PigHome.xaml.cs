using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Minecraft.Profile;
using PCL.Core.UI;

namespace PCL;

/// <summary>启动页只呈现实例和状态。登录、启动和取消仍由 PageLaunchLeft 管理。</summary>
public partial class PigHome : UserControl
{
    private static readonly Dictionary<string, ImageSource> BlockIcons = new();
    private bool _pending;
    private int _revision;
    private double _width, _height;
    private string _scene = "";
    private bool _illustrated;
    private static bool CanSelect => PageSetupUI.HiddenForceShow || !Config.Preference.Hide.FunctionSelect;
    private static bool CanDownload => PageSetupUI.HiddenForceShow || !Config.Preference.Hide.PageDownload;
    private static bool Launching => ModLaunch.mcLaunchLoader.State == ModBase.LoadState.Loading;
    private static bool Loading => ModMain.frmLaunchLeft?.IsHomeLoading != false ||
        ModInstanceList.mcInstanceListLoader.State == ModBase.LoadState.Loading ||
        ModFolder.mcFolderListLoader.State == ModBase.LoadState.Loading;
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public PigHome()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ModLaunch.mcLaunchLoader.OnStateChangedUi += LaunchStateChanged;
            RefreshHome();
        };
        Unloaded += (_, _) =>
        {
            Picker.IsOpen = false;
            ModLaunch.mcLaunchLoader.OnStateChangedUi -= LaunchStateChanged;
            _revision++;
        };
    }

    private void LaunchStateChanged(ModLoader.LoaderBase loader, ModBase.LoadState state, ModBase.LoadState oldState)
        => RefreshHome();

    // 账号与实例加载器会在同一轮 UI 更新中依次通知，只渲染最终状态。
    internal void RefreshHome()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(RefreshHome);
            return;
        }
        if (!IsLoaded || _pending) return;
        _pending = true;
        Dispatcher.InvokeAsync(() =>
        {
            _pending = false;
            if (IsLoaded) RenderHome();
        }, DispatcherPriority.Background);
    }

    internal void Resize(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        _width = width;
        _height = height;
        var custom = Config.Preference.Homepage.Type != 0;
        // 超宽或很矮的窗口仍保持主体比例。自定义主页在下方使用原有的可用宽度。
        MaxWidth = Math.Clamp(height * 2, 760, 1830);
        width = Math.Min(width, MaxWidth);
        var margin = Math.Clamp(Math.Round(height * .04), 12, 28);
        Margin = new Thickness(0, margin, 0, margin);
        var available = height - 2 * margin;
        var hero = custom ? 166 : Math.Clamp(Math.Round(Math.Min(available * .56, width * .34)), 190, 580);
        Hero.Height = hero;
        // 插画靠右等比显示，保留上下完整画面，避免窄窗口切掉护目镜或狐狸耳朵。
        var aspect = custom ? 3 : 3.8;
        if (_illustrated && Artwork.Background is ImageBrush { ImageSource: { } image })
            aspect = image.Width / image.Height;
        Artwork.Width = Math.Min(width, hero * aspect);
        Strip.Height = Math.Clamp(Math.Round(height * .115), 42, 70);
        Recent.Height = Math.Clamp(available - hero - Strip.Height, 112, Math.Clamp(width * .196, 112, 305));
        Empty.Height = Math.Min(100, Recent.Height);
        var (padding, textWidth) = _illustrated ? (.039, .45) : _scene == "NeoForge" ? (.035, .46) : (.046, .53);
        var inset = Math.Round(Math.Clamp(width * padding, 22, 56));
        Copy.Margin = new Thickness(inset, 0, 0, 0);
        Copy.MaxWidth = Math.Max(0, width * textWidth - inset);
        LastPlayed.FontSize = Math.Clamp(Math.Round(width / 66), 13, 15);
        InstanceTitle.FontSize = Math.Clamp(Math.Round(hero * .12), 24, 39);
        Actions.Margin = new Thickness(0, Math.Clamp(Math.Round(hero * .105), 13, 34), 0, 0);
        Actions.Height = Math.Clamp(Math.Round(hero * .18), 41, 55);
        Play.MinWidth = Math.Clamp(Math.Round(width * .2), 145, 210);
        PlayTitle.FontSize = Math.Clamp(Math.Round(Actions.Height * .38), 16, 20);
        SectionTitle.FontSize = Math.Clamp(Math.Round(width * .022), 17, 22);
        VersionText.MaxWidth = Math.Max(75, Copy.MaxWidth * .26);
        QuickList.MaxHeight = height < 440 ? 174 : 232;
        if (_illustrated) return;
        // 官方比例模型的投影约占画布一半。为狐狸和织机的主体单独留出空间。
        var x = width * (_scene switch { "NeoForge" => .84, "Fabric" => .80, _ => .76 });
        var size = Math.Min(width * (_scene == "NeoForge" ? .26 : .31), hero * .945);
        PigButton.Width = size;
        PigButton.Height = size * 370 / 440;
        Canvas.SetLeft(PigButton, x - size / 2);
        Canvas.SetTop(PigButton, hero * .59 - PigButton.Height / 2);
        Heart.Width = Math.Clamp(size * .085, 14, 26);
        Heart.Height = Heart.Width * .91;
        Canvas.SetLeft(Heart, x - size * .19);
        Canvas.SetTop(Heart, hero * .59 - size * .325);
    }

    private void SetScene(McInstance? selected)
    {
        var key = PigArtwork.HomeKey(selected);
        var image = PigArtwork.HomeImage(key, out bool illustrated);
        if (key != _scene || illustrated != _illustrated)
        {
            _scene = key;
            _illustrated = illustrated;
            ClassicMascot.Visibility = Show(!illustrated);
            Artwork.Background = new ImageBrush(image)
            {
                Stretch = illustrated ? Stretch.UniformToFill : Stretch.Fill,
                AlignmentX = AlignmentX.Right
            };
            RenderOptions.SetBitmapScalingMode(Artwork, illustrated ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);
            var (tint, ink, muted) = illustrated ? key switch
            {
                "NeoForge" => ("#E7EDFF", "#273757", "#425676"),
                "Fabric" => ("#FFF1DA", "#432C28", "#704937"),
                "Forge" => ("#241A29", "#FFF0DA", "#F2D5C3"),
                "Quilt" => ("#242143", "#FEF1FF", "#E3DAF2"),
                "OptiFine" => ("#FFE5DA", "#502439", "#783951"),
                _ => ("#E5F5F5", "#163A42", "#385C61")
            } : key switch
            {
                "Blossom" => ("#FFE8EE", "#302437", "#715765"),
                "Meadow" => ("#E2F6FF", "#152C42", "#47647A"),
                "Castle" or "Quilt" => ("#2D2049", "#FFF4FC", "#EED6F0"),
                "Windmill" or "OptiFine" => ("#FFEED7", "#3B2721", "#794333"),
                "Snow" or "NeoForge" => ("#E4EFFF", "#223452", "#446087"),
                "Vanilla" => ("#E4F5FF", "#142C41", "#42637A"),
                "Forge" => ("#FFEAD6", "#39222C", "#754838"),
                "Fabric" => ("#E3F7EE", "#263934", "#406057"),
                _ => ("#DFF6FC", "#22384E", "#3E6578")
            };
            var baseColor = (Color)ColorConverter.ConvertFromString(tint);
            Matte.Background = new SolidColorBrush(baseColor);
            var fade = new LinearGradientBrush { EndPoint = new Point(1, 0) };
            void Add(double offset, byte alpha) =>
                fade.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B), offset));
            if (illustrated)
            {
                Add(.12, 255);
                Add(.20, 242);
                Add(.33, 204);
                Add(.52, 0);
            }
            else
            {
                Add(0, 255);
                Add(.25, 245);
                Add(key == "NeoForge" ? .385 : .38, 219);
                Add(key switch { "Fabric" => .52, "NeoForge" => .469, _ => .62 }, 0);
            }
            fade.Freeze();
            Veil.Background = fade;
            InstanceTitle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ink));
            LastPlayed.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(muted));
        }
        Resize(_width, _height);
    }

    private static ImageSource Block(string name)
    {
        if (BlockIcons.TryGetValue(name, out var image)) return image;
        var bitmap = new BitmapImage(new Uri($"pack://application:,,,/Plain Craft Launcher 2;component/Images/Blocks/{name}.png"));
        bitmap.Freeze();
        return BlockIcons[name] = bitmap;
    }

    private static (string Name, string Version, string? Icon) Component(McInstance instance)
    {
        var info = instance.Info;
        return instance.state switch
        {
            McInstanceState.Forge => ("Forge", info.Forge, "Anvil"),
            McInstanceState.NeoForge => ("NeoForge", info.NeoForge, "NeoForge"),
            McInstanceState.Fabric => ("Fabric", info.Fabric, "Fabric"),
            McInstanceState.LegacyFabric => ("Legacy Fabric", info.LegacyFabric, "Fabric"),
            McInstanceState.Quilt => ("Quilt", info.Quilt, "Quilt"),
            McInstanceState.LiteLoader => ("LiteLoader", "", "Egg"),
            McInstanceState.OptiFine => ("OptiFine", info.OptiFine, "GrassPath"),
            McInstanceState.Cleanroom => ("Cleanroom", info.Cleanroom, "Cleanroom"),
            McInstanceState.LabyMod => ("LabyMod", info.LabyMod, "LabyMod"),
            McInstanceState.Snapshot => ("快照版", "", null),
            McInstanceState.Old => ("远古版", "", null),
            McInstanceState.Fool => ("愚人节版", "", null),
            McInstanceState.Error => ("实例异常", "", null),
            _ => ("原版", "", null)
        };
    }

    private sealed record Card(McInstance Instance)
    {
        public ImageSource Image => PigArtwork.For(Instance);
        public bool IsCurrent => string.Equals(Instance.PathInstance, ModInstanceList.McMcInstanceSelected?.PathInstance,
            StringComparison.OrdinalIgnoreCase);
        public string Marker => IsCurrent ? "当前" : Instance.IsStar ? "★" : "";
        public string Metadata => IsIncomplete(Instance)
            ? "安装未完成" : $"{Instance.Info.VanillaName}  ·  {Component(Instance).Name}";
        public string FavoriteLabel => Lang.Text(Instance.IsStar ? "Select.Instance.Unfavorite" : "Select.Instance.Favorite");
        public Brush StarFill => Instance.IsStar ? Brushes.White : Brushes.Transparent;
    }

    private static bool IsIncomplete(McInstance instance) =>
        instance.Desc?.StartsWith(ModpackInstallStatus.IncompleteLabel, StringComparison.Ordinal) == true;

    private static DateTime LastUsed(McInstance instance) =>
        DateTime.TryParse(States.Instance.LastPlayed[instance.PathInstance], CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var date) ? date.ToLocalTime() : DateTime.MinValue;

    private static string Usage(McInstance instance)
    {
        if (IsIncomplete(instance)) return "安装未完成 · 请补齐文件";
        var date = LastUsed(instance);
        if (date != DateTime.MinValue) return $"上次游玩 · {date:yyyy-MM-dd HH:mm}";
        var count = States.Instance.LaunchCount[instance.PathInstance];
        return count > 0 ? $"已启动 {count} 次" : "尚未启动";
    }

    private async void RenderHome()
    {
        var revision = ++_revision;
        try
        {
            bool loading = Loading, busy = Launching;
            bool showList = CanSelect && Config.Preference.Homepage.Type == 0;
            var selected = loading ? null : ModInstanceList.McMcInstanceSelected;
            bool addAccount = selected is not null && ProfileService.Current is null;
            SetScene(selected);
            LastPlayed.Text = loading ? "正在读取游戏目录" : selected is null ? "Minecraft Java 版" : Usage(selected);
            InstanceTitle.Text = loading ? Lang.Text("Launch.Home.Instance.Loading") : selected?.Name ?? "暂无游戏实例";
            if (!CanSelect || loading || busy) Picker.IsOpen = false;
            Switch.ToolTip = CanSelect ? $"{InstanceTitle.Text} · 切换实例 (Ctrl+K)" : InstanceTitle.Text;
            Switch.IsHitTestVisible = Switch.Focusable = CanSelect && !busy && !loading;
            Chevron.Visibility = Show(CanSelect && !loading);
            PlayTitle.Text = loading ? Lang.Text("Launch.Home.Button.Loading") : busy ? "启动中…"
                : addAccount ? "添加账号" : selected is not null ? Lang.Text("Launch.Home.Button.Launch")
                : CanDownload ? Lang.Text("Launch.Home.Button.Download") : "暂无实例";
            Play.IsEnabled = !loading && !busy && (selected is not null || CanDownload)
                && (addAccount || ModMain.frmLaunchLeft?.BtnLaunch.IsEnabled == true);
            PlayIcon.Visibility = Show(!loading && !busy && !addAccount);
            PlayTitle.Margin = new Thickness(PlayIcon.Visibility == Visibility.Visible ? 9 : 0, 0, 0, 0);
            OpenFolder.Visibility = Setup.Visibility = Show(selected is not null && CanSelect);
            Setup.IsEnabled = !busy;
            BackgroundPicker.Visibility = Show(PageSetupUI.HiddenForceShow || !Config.Preference.Hide.PageSetup);
            Strip.Visibility = Show(showList);
            Recent.IsEnabled = !busy && !loading;
            Create.IsEnabled = Browse.IsEnabled = !busy && !loading;
            Create.Visibility = LinkDivider.Visibility = Show(CanDownload);
            Specs.Visibility = Show(selected is not null);
            Mods.Visibility = Visibility.Collapsed;
            if (selected is not null)
            {
                var (name, version, icon) = Component(selected);
                VersionText.Text = selected.Info.VanillaName;
                VersionText.ToolTip = VersionText.Text;
                VersionIcon.Source = Block(selected.state == McInstanceState.Snapshot ? "CommandBlock" : "Grass");
                LoaderText.Text = $"{name} {version}".TrimEnd();
                LoaderText.ToolTip = LoaderText.Text;
                LoaderIcon.Visibility = Show(icon != null);
                LoaderIcon.Source = icon is null ? null : Block(icon);
            }
            if (!showList || loading)
            {
                Recent.Visibility = Empty.Visibility = Visibility.Collapsed;
                if (!showList) Recent.ItemsSource = null;
            }
            if (loading) return;

            var all = showList ? AvailableInstances().ToArray() : [];
            var candidates = all.Where(item => !string.Equals(item.PathInstance, selected?.PathInstance,
                StringComparison.OrdinalIgnoreCase)).ToArray();
            BrowseLabel.Text = all.Length > 0 ? $"全部实例 ({all.Length})" : "全部实例";
            // 老实例可能只有启动次数，不把安装时间、文件时间或版本发布日期冒充游玩时间。
            var result = await Task.Run(() =>
            {
                var rows = candidates.Select(item => (Instance: item, Played: LastUsed(item)))
                    .OrderByDescending(row => row.Played).ThenByDescending(row => row.Instance.IsStar)
                    .Take(3).ToArray();
                int? count = null;
                if (selected is not null && selected.state is McInstanceState.Forge or McInstanceState.NeoForge
                    or McInstanceState.Fabric or McInstanceState.LegacyFabric or McInstanceState.Quilt
                    or McInstanceState.Cleanroom or McInstanceState.LiteLoader)
                {
                    try
                    {
                        var folder = Path.Combine(selected.PathIndie, "mods");
                        count = Directory.Exists(folder)
                            ? Directory.EnumerateFiles(folder).Count(ModLocalComp.LocalCompFile.IsModFile) : 0;
                    }
                    catch (Exception e) { ModBase.Log(e, "读取实例模组数量失败"); }
                }
                return (rows, count);
            });
            if (!IsLoaded || revision != _revision || !ReferenceEquals(selected, ModInstanceList.McMcInstanceSelected)) return;
            if (result.count is > 0)
            {
                Mods.Visibility = Visibility.Visible;
                ModCount.Text = $"{result.count} 个模组";
            }
            if (!showList) return;
            var cards = result.rows.Select(row => new Card(row.Instance)).ToList();
            Recent.ItemsSource = cards;
            Recent.Visibility = Show(cards.Count != 0);
            SectionTitle.Text = cards.Count == 0 ? "游戏目录"
                : result.rows.All(row => row.Played != DateTime.MinValue) ? "最近游玩" : "其他实例";
            Empty.Visibility = Show(cards.Count == 0);
            Migrate.Visibility = Show(cards.Count == 0 && CanSelect);
            Migrate.IsEnabled = AddFolder.IsEnabled = !busy;
        }
        catch (Exception ex) { ModBase.Log(ex, "刷新启动页失败", ModBase.LogLevel.Hint); }
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Launching || Loading) return;
        if (ModInstanceList.McMcInstanceSelected is not null && ProfileService.Current is null)
            ModMain.frmMain?.ShowAccountPanel();
        else
            ModMain.frmLaunchLeft?.LaunchButtonClick();
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        OpenPicker();
    }

    private void InstanceName_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        var label = (TextBlock)sender;
        var size = new FormattedText(label.Text, CultureInfo.CurrentUICulture, label.FlowDirection,
            new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch),
            label.FontSize, label.Foreground, VisualTreeHelper.GetDpi(label).PixelsPerDip);
        if (size.Width <= label.ActualWidth + 1) e.Handled = true;
    }

    private static IEnumerable<McInstance> AvailableInstances() => ModInstanceList.mcInstanceList
        .Where(pair => pair.Key != McInstanceCardType.Hidden)
        .SelectMany(pair => pair.Value)
        .Where(item => item.state != McInstanceState.Error && item.displayType != McInstanceCardType.Hidden)
        .DistinctBy(item => item.PathInstance, StringComparer.OrdinalIgnoreCase);

    private Card[] _choices = [];

    internal void OpenPicker()
    {
        if (!IsLoaded || !CanSelect || Launching || Loading) return;
        _choices = AvailableInstances().OrderByDescending(item => item.IsStar)
            .Select(item => new Card(item)).ToArray();
        if (_choices.Length == 0)
        {
            ModMain.frmMain?.PageChange(FormMain.PageType.InstanceList);
            return;
        }
        QuickSearch.Clear();
        FilterPicker();
        ToolTipService.SetIsEnabled(Switch, false);
        Picker.IsOpen = true;
    }

    private void Picker_Opened(object sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (Picker.IsOpen) Keyboard.Focus(QuickSearch);
        }, DispatcherPriority.Input);
    }

    private void Picker_Closed(object sender, EventArgs e)
    {
        _choices = [];
        ToolTipService.SetIsEnabled(Switch, true);
        QuickList.ItemsSource = null;
        if (IsLoaded && !IsKeyboardFocusWithin && Keyboard.FocusedElement == null) Switch.Focus();
    }

    private void QuickSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterPicker();

    private void FilterPicker()
    {
        var terms = QuickSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        SearchHint.Visibility = Show(QuickSearch.Text.Length == 0);
        var matches = terms.Length == 0 ? _choices : _choices.Where(card =>
        {
            var instance = card.Instance;
            var (name, version, _) = Component(instance);
            var haystack = $"{instance.Name} {instance.Info.VanillaName} {name} {version}";
            return terms.All(part => haystack.Contains(part, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
        QuickList.ItemsSource = matches;
        NoMatch.Visibility = Show(matches.Length == 0);
        if (matches.Length == 0) return;
        var index = terms.Length == 0 ? Array.FindIndex(matches, card => card.IsCurrent) : 0;
        QuickList.SelectedIndex = Math.Max(0, index);
        QuickList.ScrollIntoView(QuickList.SelectedItem);
    }

    private void Pick(Card choice)
    {
        Picker.IsOpen = false;
        Switch.Focus();
        Choose(choice.Instance);
    }

    private void PickerRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { IsSelected: true, DataContext: Card row }) Pick(row);
    }

    private void Picker_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Picker.IsOpen = false;
            Switch.Focus();
        }
        else if (PickerLibrary.IsKeyboardFocused) return;
        else if (e.Key == Key.Enter)
        {
            if (QuickList.SelectedItem is Card choice) Pick(choice);
        }
        else if (e.Key is Key.Down or Key.Up && QuickList.Items.Count != 0)
        {
            QuickList.SelectedIndex = Math.Clamp(QuickList.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, QuickList.Items.Count - 1);
            QuickList.ScrollIntoView(QuickList.SelectedItem);
        }
        else return;
        e.Handled = true;
    }

    private void Migrate_Click(object sender, RoutedEventArgs e)
    {
        if (CanSelect && !Launching && !Loading) LauncherMigrationDialog.Show();
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (CanSelect && !Launching && !Loading) PageSelectLeft.AddExistingFolder();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        Picker.IsOpen = false;
        if (CanSelect && !Launching && !Loading) ModMain.frmMain?.PageChange(FormMain.PageType.InstanceList);
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        if (CanDownload && !Launching && !Loading)
            ModMain.frmMain?.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadInstall);
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (CanSelect && ModInstanceList.McMcInstanceSelected is { } instance)
            PageInstanceOverall.OpenVersionFolder(instance);
    }

    private void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (ModInstanceList.McMcInstanceSelected is { } instance) OpenSetup(instance);
    }

    private static void OpenSetup(McInstance instance)
    {
        if (!CanSelect || Launching || Loading) return;
        if (File.Exists(Path.Combine(instance.PathInstance, ".pclignore")))
        {
            HintService.Hint(Lang.Text("Launch.Home.Instance.InstallingCannotSetup"), HintType.Error);
            return;
        }
        instance.Load();
        if (instance.state == McInstanceState.Error)
        {
            HintService.Hint(instance.Desc, HintType.Error);
            return;
        }
        PageInstanceLeft.McInstance = instance;
        ModMain.frmMain?.PageChange(FormMain.PageType.InstanceSetup);
    }

    private static void Choose(McInstance instance)
    {
        if (!CanSelect || Launching || Loading) return;
        if (!new McInstance(instance.PathInstance).Check())
        {
            HintService.Hint($"无法选择实例 {instance.Name}，请在实例库检查文件。", HintType.Error);
            return;
        }
        ModInstanceList.McMcInstanceSelected = instance;
        States.Game.SelectedInstance = instance.Name;
        ModMain.frmLaunchLeft?.RefreshButtonsUI();
        ModMain.frmLaunchLeft?.RefreshPage(false);
        ModMain.frmLaunchRight?.RefreshHome();
    }

    private void Choose_Click(object sender, RoutedEventArgs e) => Choose(((Card)((Button)sender).DataContext).Instance);

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSelect || Launching || Loading) return;
        var instance = ((Card)((Button)sender).DataContext).Instance;
        States.Instance.Starred[instance.PathInstance] = !instance.IsStar;
        ModInstanceList.mcInstanceListForceRefresh = true;
        ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
            ModLoader.LoaderFolderRunType.ForceRun, 1, @"versions\");
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var owner = (Button)sender;
        var instance = ((Card)owner.DataContext).Instance;
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom, Focusable = true };
        void Add(string label, string icon, Action action)
        {
            var item = new MyMenuItem { Header = label, SvgIcon = "lucide/" + icon, Padding = new Thickness(4, 2, 0, 2) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (IsIncomplete(instance))
            Add("定位清单", "list", () => PageSelectRight.OpenInstallReport(instance));
        Add("切换到此实例", "arrow-right-left", () => Choose(instance));
        Add(Lang.Text("Select.Instance.Settings"), "settings", () => OpenSetup(instance));
        Add(Lang.Text("Select.Instance.OpenFolder"), "folder-open", () => PageInstanceOverall.OpenVersionFolder(instance));
        menu.IsOpen = true;
    }

    private void Background_Click(object sender, RoutedEventArgs e) => PigArtwork.OpenPicker(BackgroundPicker);
    private void Pig_Click(object sender, RoutedEventArgs e) => Mascot.SpinOnce();
}
