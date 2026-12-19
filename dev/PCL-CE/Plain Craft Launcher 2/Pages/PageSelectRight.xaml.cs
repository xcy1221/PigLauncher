using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCL.Core.Minecraft.Profile;
using Microsoft.VisualBasic.FileIO;
using PCL.Core.App;
using PCL.Core.App.Configuration;
using PCL.Core.App.Configuration.Storage;
using FileSystem = Microsoft.VisualBasic.FileIO.FileSystem;
using PCL.Core.App.Localization;
using PCL.Core.UI;

namespace PCL;

public partial class PageSelectRight
{
    private const int normalDelay = 75; // 正常输入延迟0.075秒
    private const int quickDelay = 50; // 清空搜索框延迟0.05秒
    private bool isRefreshing;
    private Window? _owner;

    private DateTime lastInputTime = DateTime.MinValue;
    private DispatcherTimer reloadTimer;

    // 窗口属性
    /// <summary>
    ///     是否显示隐藏的 Minecraft 实例。
    /// </summary>
    public bool showHidden = false;

    public PageSelectRight()
    {
        InitializeComponent();
        PanVerSearchBox.HintText = Lang.Text("Select.Instance.Search.Hint");
        System.Windows.Automation.AutomationProperties.SetName(PanVerSearchBox.TextBox, PanVerSearchBox.HintText);
        PanVerSearchBox.TextBox.ToolTip = Lang.Text("Select.Instance.Search.ToolTip") + "  ·  Ctrl+F";
        ComboGrouping.SelectedIndex = Math.Clamp(Config.Preference.InstanceListGrouping, 0, 3);
        ComboGrouping.SelectionChanged += ComboGrouping_SelectionChanged;
        ComboFilter.SelectionChanged += ComboGrouping_SelectionChanged;
        PanVerSearchBox.TextChanged += PanVerSearchBox_TextChanged;
        Loaded += PageSelectRight_Loaded;
        Unloaded += PageSelectRight_Unloaded;
        LoaderInit();
    }

    // 窗口基础
    private void PageSelectRight_Loaded(object sender, RoutedEventArgs e)
    {
        ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
            ModLoader.LoaderFolderRunType.RunOnUpdated, 1, @"versions\");
        PanBack.ScrollToHome();

        reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(normalDelay) };
        reloadTimer.Tick += ReloadTimer_Tick;
        _owner = Window.GetWindow(this);
        if (_owner != null) _owner.PreviewKeyDown += Library_KeyDown;
    }

    private void PanVerSearchBox_TextChanged(object sender, EventArgs e)
    {
        if (reloadTimer is null) return;
        // 记录最后一次输入时间
        lastInputTime = DateTime.Now;

        isRefreshing = false;

        // 动态调整延迟时间
        if (string.IsNullOrWhiteSpace(PanVerSearchBox.Text))
        {
            if (reloadTimer.Interval.TotalMilliseconds != quickDelay)
                reloadTimer.Interval = TimeSpan.FromMilliseconds(quickDelay);
        }
        else if (reloadTimer.Interval.TotalMilliseconds != normalDelay)
        {
            reloadTimer.Interval = TimeSpan.FromMilliseconds(normalDelay);
        }


        if (!reloadTimer.IsEnabled) reloadTimer.Start();
    }

    private void ReloadTimer_Tick(object sender, EventArgs e)
    {
        // 检查是否超过当前设定的延迟时间没有新输入
        var elapsed = (DateTime.Now - lastInputTime).TotalMilliseconds;
        var currentDelay = reloadTimer.Interval.TotalMilliseconds;

        if (elapsed >= currentDelay && ModInstanceList.mcInstanceListLoader.State == ModBase.LoadState.Finished &&
            !isRefreshing)
        {
            isRefreshing = true;

            // 确保在UI线程执行刷新
            Dispatcher.BeginInvoke(new Action(() =>
            {
                PanBack.ScrollToHome();
                McInstanceListUI(ModInstanceList.mcInstanceListLoader);
                isRefreshing = false;
            }));
            reloadTimer.Stop();
        }
    }

    private void PageSelectRight_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_owner != null) _owner.PreviewKeyDown -= Library_KeyDown;
        _owner = null;
        // 清理计时器
        if (reloadTimer is not null)
        {
            reloadTimer.Stop();
            reloadTimer.Tick -= ReloadTimer_Tick;
            reloadTimer = null;
        }
    }

    private void Library_KeyDown(object sender, KeyEventArgs e)
    {
        if (!FilterBar.IsVisible || !FilterBar.IsEnabled || !ModMain.frmMain.IsInstanceListPage ||
            ModMain.frmMain.PanMsg.Children.Count != 0 || ModMain.frmMain.AccountLayer.IsVisible) return;

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            PanVerSearchBox.TextBox.Focus();
            PanVerSearchBox.TextBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && PanVerSearchBox.IsKeyboardFocusWithin && PanVerSearchBox.Text.Length > 0)
        {
            PanVerSearchBox.Text = "";
            e.Handled = true;
        }
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e)
    {
        // 仅重置搜索和筛选，保留用户选择的分组方式。
        PanVerSearchBox.Text = "";
        ComboFilter.SelectedIndex = 0;
        PanVerSearchBox.TextBox.Focus();
    }

    private void ExitHidden_Click(object sender, RoutedEventArgs e)
    {
        showHidden = false;
        ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
            ModLoader.LoaderFolderRunType.ForceRun, 1, @"versions\");
    }

    private void BtnAddFolder_Click(object sender, RoutedEventArgs e) =>
        PageSelectLeft.AddExistingFolder();

    private void LoaderInit()
    {
        PageLoaderInit(Load, PanLoad, PanAllBack, null, ModInstanceList.mcInstanceListLoader,
            a => this.McInstanceListUI((ModLoader.LoaderTask<string, int>)a),
            autoRun: false);
    }

    private void Load_Click(object sender, MouseButtonEventArgs e)
    {
        if (ModInstanceList.mcInstanceListLoader.State == ModBase.LoadState.Failed)
            ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
                ModLoader.LoaderFolderRunType.ForceRun, 1, @"versions\");
    }

    #region 结果 UI 化

    private void ComboGrouping_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComboGrouping.SelectedIndex < 0 || ComboFilter.SelectedIndex < 0) return;
        if (sender == ComboGrouping)
            Config.Preference.InstanceListGrouping = ComboGrouping.SelectedIndex;
        reloadTimer?.Stop();
        PanBack.ScrollToHome();
        if (ModInstanceList.mcInstanceListLoader.State == ModBase.LoadState.Finished)
            McInstanceListUI(ModInstanceList.mcInstanceListLoader);
    }

    internal static IEnumerable<(McInstanceCardType? Type, string Title, List<McInstance> Instances)> BuildInstanceGroups(
        Dictionary<McInstanceCardType, List<McInstance>> source, bool hidden, int mode)
    {
        var cards = source.ToArray().Where(card => (card.Key == McInstanceCardType.Hidden) == hidden).ToArray();
        if (mode is < 1 or > 3)
        {
            foreach (var card in cards) yield return (card.Key, "", card.Value);
            yield break;
        }

        var instances = cards.SelectMany(card => card.Value)
            .DistinctBy(instance => instance.PathInstance, StringComparer.OrdinalIgnoreCase).ToList();
        if (mode == 3)
        {
            yield return (null, hidden ? "隐藏实例" : "全部实例", OrderInstances(instances));
            yield break;
        }

        var groups = instances.GroupBy(instance => GetInstanceGroupName(instance, mode))
            .OrderByDescending(group => mode == 1 ? group.Max(instance => instance.releaseTime) : DateTime.MinValue)
            .ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase);
        foreach (var group in groups)
            yield return (null, group.Key, OrderInstances(group));
    }

    private static List<McInstance> OrderInstances(IEnumerable<McInstance> instances) => instances
        .OrderByDescending(instance => instance.IsStar)
        .ThenByDescending(instance => instance.releaseTime)
        .ThenBy(instance => instance.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static string GetInstanceGroupName(McInstance instance, int mode)
    {
        if (instance.state == McInstanceState.Error) return Lang.Text("Select.Instance.Card.Error");
        var info = instance.Info;
        if (mode == 1)
            return string.IsNullOrWhiteSpace(info.VanillaName) || info.VanillaName == "Unknown"
                ? "未知版本" : info.VanillaName;
        if (info.HasNeoForge) return "NeoForge";
        if (info.HasForge) return "Forge";
        if (info.HasCleanroom) return "Cleanroom";
        if (info.HasQuilt) return "Quilt";
        if (info.HasLegacyFabric) return "Legacy Fabric";
        if (info.HasFabric) return "Fabric";
        if (info.HasLiteLoader) return "LiteLoader";
        if (instance.state == McInstanceState.LabyMod || info.HasLabyMod) return "LabyMod";
        if (info.HasOptiFine) return "OptiFine";
        return "原版";
    }

    private void McInstanceListUI(ModLoader.LoaderTask<string, int> loader)
    {
        try
        {
            PanMain.Children.Clear();
            var searchText = PanVerSearchBox.Text.Trim();
            var words = searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var hasInstances = ModInstanceList.mcInstanceList.ToArray()
                .Any(c => (c.Key == McInstanceCardType.Hidden) == showHidden && c.Value.Count > 0);
            var filter = ComboFilter.SelectedIndex;
            var isFiltered = filter > 0 || words.Length > 0;
            var matchCount = 0;

            bool Matches(McInstance instance)
            {
                if (filter == 1 && !instance.IsStar ||
                    filter == 2 && !IsIncomplete(instance) ||
                    filter == 3 && instance.state != McInstanceState.Error) return false;

                if (words.Length == 0) return true;
                var description = $"{instance.Name} {instance.Desc} {InstanceDescription(instance)} {instance.GetDefaultDescription()}";
                return words.All(term => description.Contains(term, StringComparison.CurrentCultureIgnoreCase));
            }

            foreach (var group in BuildInstanceGroups(ModInstanceList.mcInstanceList, showHidden, ComboGrouping.SelectedIndex))
            {
                var filteredInstances = group.Instances.Where(Matches).ToList();
                if (filteredInstances.Count == 0) continue;
                matchCount += filteredInstances.Count;

                #region 确认卡片名称

                var cardName = "";
                switch (group.Type)
                {
                    case null:
                    {
                        cardName = group.Title;
                        break;
                    }
                    case McInstanceCardType.OriginalLike:
                    {
                        cardName = Lang.Text("Select.Instance.Card.Regular");
                        break;
                    }
                    case McInstanceCardType.API:
                    {
                        var isForgeExists = false;
                        var isNeoForgeExists = false;
                        var isFabricExists = false;
                        var isQuiltExists = false;
                        var isLiteExists = false;
                        var isCleanroomExists = false;
                        var isLabyModExists = false;
                        foreach (var instance in group.Instances)
                        {
                            if (!instance.IsLoaded)
                                instance.Load();
                            if (instance.Info.HasFabric)
                                isFabricExists = true;
                            if (instance.Info.HasQuilt)
                                isQuiltExists = true;
                            if (instance.Info.HasLiteLoader)
                                isLiteExists = true;
                            if (instance.Info.HasForge)
                                isForgeExists = true;
                            if (instance.Info.HasNeoForge)
                                isNeoForgeExists = true;
                            if (instance.Info.HasCleanroom)
                                isCleanroomExists = true;
                            if (instance.state == McInstanceState.LabyMod || instance.Info.HasLabyMod)
                                isLabyModExists = true;
                        }

                        if ((isLiteExists ? 1 : 0) + (isForgeExists ? 1 : 0) + (isFabricExists ? 1 : 0) +
                            (isNeoForgeExists ? 1 : 0) + (isQuiltExists ? 1 : 0) + (isCleanroomExists ? 1 : 0) +
                            (isLabyModExists ? 1 : 0) > 1)
                            cardName = Lang.Text("Select.Instance.Card.Modable");
                        else if (isForgeExists)
                            cardName = Lang.Text("Select.Instance.Card.Forge");
                        else if (isNeoForgeExists)
                            cardName = Lang.Text("Select.Instance.Card.NeoForge");
                        else if (isCleanroomExists)
                            cardName = Lang.Text("Select.Instance.Card.Cleanroom");
                        else if (isLabyModExists)
                            cardName = Lang.Text("Select.Instance.Card.LabyMod");
                        else if (isLiteExists)
                            cardName = Lang.Text("Select.Instance.Card.LiteLoader");
                        else if (isQuiltExists)
                            cardName = Lang.Text("Select.Instance.Card.Quilt");
                        else
                            cardName = Lang.Text("Select.Instance.Card.Fabric");

                        break;
                    }
                    case McInstanceCardType.Error:
                    {
                        cardName = Lang.Text("Select.Instance.Card.Error");
                        break;
                    }
                    case McInstanceCardType.Hidden:
                    {
                        cardName = Lang.Text("Select.Instance.Card.Hidden");
                        break;
                    }
                    case McInstanceCardType.Rubbish:
                    {
                        cardName = Lang.Text("Select.Instance.Card.LessUsed");
                        break;
                    }
                    case McInstanceCardType.Star:
                    {
                        cardName = Lang.Text("Select.Instance.Card.Favorites");
                        break;
                    }
                    case McInstanceCardType.Fool:
                    {
                        cardName = Lang.Text("Select.Instance.Card.AprilFools");
                        break;
                    }

                    default:
                    {
                        throw new ArgumentException($"未知的卡片种类（{group.Type}）");
                    }
                }

                #endregion

                // 建立控件
                var cardTitle = $"{cardName} ({Lang.Number(filteredInstances.Count, "N0")})";
                var newCard = new MyCard
                {
                    Title = cardTitle, Margin = new Thickness(0, 0, 0, 14),
                    CornerRadius = new CornerRadius(12)
                };
                var newStack = new StackPanel
                {
                    Margin = new Thickness(9, MyCard.SwapedHeight, 9, -9),
                    VerticalAlignment = VerticalAlignment.Top, RenderTransform = new TranslateTransform(0d, 0d),
                    Tag = filteredInstances
                };
                newCard.Children.Add(newStack);
                newCard.SwapControl = newStack;
                PanMain.Children.Add(newCard);

                // 确定卡片是否展开
                void PutMethod(StackPanel stack)
                {
                    foreach (var item in (IEnumerable)stack.Tag)
                        stack.Children.Add(McVersionListItem((McInstance)item));
                }

                if (words.Length == 0 && filter == 0 &&
                    group.Type is McInstanceCardType.Rubbish or McInstanceCardType.Error or McInstanceCardType.Fool)
                {
                    newCard.IsSwapped = true;
                    newCard.InstallMethod = PutMethod;
                }
                else
                {
                    MyCard.StackInstall(ref newStack, PutMethod);
                }
            }

            // 若只有一个卡片，则强制展开
            if (PanMain.Children.Count == 1 && ((MyCard)PanMain.Children[0]).IsSwapped)
                ((MyCard)PanMain.Children[0]).IsSwapped = false;

            var hasResults = PanMain.Children.Count > 0;
            var title = showHidden ? Lang.Text("Select.Instance.Card.Hidden") : "实例库";
            LabLibraryTitle.Text = isFiltered && hasInstances ? $"{title} · {matchCount}" : title;
            FilterBar.Visibility = hasInstances ? Visibility.Visible : Visibility.Collapsed;
            BtnReset.Visibility = hasResults && isFiltered ? Visibility.Visible : Visibility.Collapsed;
            PanBack.Visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
            PanEmpty.Visibility = hasResults ? Visibility.Collapsed : Visibility.Visible;
            BtnEmptyReset.Visibility = !hasResults && hasInstances ? Visibility.Visible : Visibility.Collapsed;
            BtnExitHidden.Visibility = showHidden && !hasInstances ? Visibility.Visible : Visibility.Collapsed;
            BtnAddFolder.Visibility = !showHidden && !hasInstances ? Visibility.Visible : Visibility.Collapsed;
            BtnEmptyDownload_Loaded();

            if (!hasInstances)
            {
                LabEmptyTitle.Text = Lang.Text(showHidden ? "Select.Instance.Hidden.EmptyTitle" : "Select.Instance.Empty.Title");
                LabEmptyContent.Text = showHidden
                    ? Lang.Text("Select.Instance.Hidden.EmptyMessage")
                    : "已有游戏可直接添加 .minecraft 文件夹，或从左侧导入整合包。";
            }
            else if (!hasResults)
            {
                LabEmptyTitle.Text = Lang.Text(showHidden ? "Select.Instance.Hidden.EmptySearchTitle" : "Select.Instance.EmptySearch.Title");
                LabEmptyContent.Text = words.Length > 0
                    ? Lang.Text(showHidden ? "Select.Instance.Search.NoHiddenResult" : "Select.Instance.Search.NoResult", searchText)
                    : filter switch
                    {
                        1 => "点击实例旁的星标，即可在这里查看收藏。",
                        2 => "当前文件夹下没有待补齐的实例。",
                        3 => "当前文件夹下没有错误实例。",
                        _ => Lang.Text("Select.Instance.Search.EmptyInput")
                    };
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(
                ex,
                Lang.Text("Select.Instance.Error.UiUpdate"),
                ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Select.Instance.Error.UiUpdate"));
        }
    }

    internal static bool IsIncomplete(McInstance instance) =>
        instance.Desc?.StartsWith(ModpackInstallStatus.IncompleteLabel, StringComparison.Ordinal) == true;

    internal static string InstanceDescription(McInstance instance)
    {
        if (instance.state == McInstanceState.Error)
            return string.IsNullOrWhiteSpace(instance.Desc) ? Lang.Text("Select.Instance.Card.Error") : instance.Desc;

        var info = instance.Info;
        var parts = new List<string> { info.VanillaName };
        if (info.HasNeoForge) parts.Add("NeoForge " + info.NeoForge);
        else if (info.HasForge) parts.Add("Forge " + info.Forge);
        else if (info.HasCleanroom) parts.Add("Cleanroom " + info.Cleanroom);
        else if (instance.state == McInstanceState.LabyMod || info.HasLabyMod) parts.Add("LabyMod " + info.LabyMod);
        else if (info.HasQuilt) parts.Add("Quilt " + info.Quilt);
        else if (info.HasLegacyFabric) parts.Add("Legacy Fabric " + info.LegacyFabric);
        else if (info.HasFabric) parts.Add("Fabric " + info.Fabric);
        if (info.HasLiteLoader) parts.Add("LiteLoader");
        if (info.HasOptiFine) parts.Add("OptiFine " + info.OptiFine);
        if (parts.Count == 1)
            parts.Add(instance.state switch
            {
                McInstanceState.Snapshot => "快照版",
                McInstanceState.Old => Lang.Text("Select.Instance.Description.Old"),
                McInstanceState.Fool => Lang.Text("Select.Instance.Card.AprilFools"),
                _ => "原版"
            });
        return string.Join("  ·  ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    // 自定义图标仍属于实例；将它叠放在类型插画上，不覆盖加载器标识。
    internal static ImageSource? CustomLogo(McInstance instance)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instance.Logo)) return null;
            string path;
            if (instance.Logo.EndsWith(@"PCL\Logo.png", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(instance.PathInstance, "PCL", "Logo.png");
            else if (States.Instance.IsLogoCustom[instance.PathInstance])
                path = instance.Logo;
            else
                return null;
            var bitmap = new MyBitmap(path);
            using (bitmap.pic) return (ImageSource)bitmap;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, Lang.Text("Select.Instance.Error.IconLoad"), ModBase.LogLevel.Debug);
            return null;
        }
    }

    public static MyListItem McVersionListItem(McInstance mcInstance)
    {
        var error = mcInstance.state == McInstanceState.Error;
        var incomplete = IsIncomplete(mcInstance);
        var description = InstanceDescription(mcInstance);
        var userNote = !error && !string.IsNullOrWhiteSpace(mcInstance.Desc);
        var item = new MyListItem
        {
            Title = mcInstance.Name, Info = description, Height = userNote ? 82 : 70,
            FontSize = 15, PaddingLeft = 116, MinPaddingRight = 156, Tag = mcInstance,
            Focusable = true, Cursor = Cursors.Hand,
            SnapsToDevicePixels = true, Type = MyListItem.CheckType.Clickable,
            ToolTip = new TextBlock
            {
                MaxWidth = 420, TextWrapping = TextWrapping.Wrap,
                Text = mcInstance.Name + Environment.NewLine + description +
                       (userNote ? Environment.NewLine + mcInstance.Desc : "")
            }
        };
        ToolTipService.SetInitialShowDelay(item, 650);
        System.Windows.Automation.AutomationProperties.SetName(item, mcInstance.Name + " " + description);
        item.LabTitle.FontWeight = FontWeights.SemiBold;
        item.LabInfo.Opacity = error ? 1 : .74;
        if (error) item.LabInfo.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushRedDark");
        if (userNote)
        {
            var note = new TextBlock
            {
                Text = mcInstance.Desc.ReplaceLineEndings(" "), FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
                Margin = new Thickness(4, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, incomplete ? "ColorBrushRedDark" : "ColorBrushGray2");
            item.RowDefinitions[3].Height = new GridLength(28);
            Grid.SetColumn(note, 4);
            Grid.SetRow(note, 3);
            item.Children.Add(note);
        }

        var current = new Border
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(3, 0, 0, 0),
            IsHitTestVisible = false
        };
        current.SetResourceReference(Border.BackgroundProperty, "ColorBrush8");
        current.SetResourceReference(Border.BorderBrushProperty, "ColorBrush3");
        Grid.SetColumnSpan(current, 6);
        Grid.SetRowSpan(current, 4);
        item.Children.Insert(0, current);

        var art = new Border
        {
            Width = 102, Height = 48, CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Background = new ImageBrush(PigArtwork.For(mcInstance)) { Stretch = Stretch.UniformToFill }
        };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.NearestNeighbor);
        if (CustomLogo(mcInstance) is { } logo)
        {
            var badge = new Border
            {
                Width = 26, Height = 26, Padding = new Thickness(2), Margin = new Thickness(3),
                CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Child = new Image { Source = logo }
            };
            badge.SetResourceReference(Border.BackgroundProperty, "ColorBrushWhite");
            art.Child = badge;
        }
        Grid.SetColumn(art, 1);
        Grid.SetRowSpan(art, 4);
        item.Children.Add(art);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Button ActionButton(string label, object content, double width)
        {
            var button = new Button
            {
                Height = 34, Width = width, Content = content, Padding = new Thickness(0), ToolTip = label
            };
            button.SetResourceReference(StyleProperty, "LibraryAction");
            System.Windows.Automation.AutomationProperties.SetName(button, label + " " + mcInstance.Name);
            actions.Children.Add(button);
            return button;
        }
        var star = new System.Windows.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.45, StrokeLineJoin = PenLineJoin.Round,
            Data = Geometry.Parse("M12 2.5 15.1 8.8 22 9.8 17 14.7 18.2 21.5 12 18.3 5.8 21.5 7 14.7 2 9.8 8.9 8.8Z")
        };
        star.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, mcInstance.IsStar ? "ColorBrush3" : "ColorBrushGray2");
        if (mcInstance.IsStar) star.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ColorBrush3");
        var favorite = ActionButton(Lang.Text(mcInstance.IsStar ? "Select.Instance.Unfavorite" : "Select.Instance.Favorite"), star, 34);
        favorite.Click += (_, _) =>
        {
            States.Instance.Starred[mcInstance.PathInstance] = !mcInstance.IsStar;
            ModInstanceList.mcInstanceListForceRefresh = true;
            ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
                ModLoader.LoaderFolderRunType.ForceRun, 1, @"versions\");
        };
        var actionText = error ? Lang.Text("Common.Action.OpenFolder") : incomplete ? "定位清单" : Lang.Text("Main.Tab.Launch");
        var primary = ActionButton(actionText, actionText, 78);
        primary.Margin = new Thickness(2, 0, 2, 0);
        primary.Click += (_, _) =>
        {
            if (error) PageInstanceOverall.OpenVersionFolder(mcInstance);
            else if (incomplete) OpenInstallReport(mcInstance);
            else LaunchInstance(mcInstance);
        };
        var ellipsis = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,2 A1.6,1.6 0 1 0 3.2,2 A1.6,1.6 0 1 0 0,2 M6,2 A1.6,1.6 0 1 0 9.2,2 A1.6,1.6 0 1 0 6,2 M12,2 A1.6,1.6 0 1 0 15.2,2 A1.6,1.6 0 1 0 12,2")
        };
        ellipsis.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ColorBrushGray2");
        var more = ActionButton("更多操作", ellipsis, 34);
        void OpenMenu()
        {
            // 让菜单先处理 Esc，避免主窗口退回首页后菜单仍然悬浮。
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom, Focusable = true };
            void Add(string title, string icon, Action action)
            {
                var entry = new MyMenuItem { Header = title, SvgIcon = icon };
                entry.Click += (_, _) => action();
                menu.Items.Add(entry);
            }
            if (!error)
            {
                Add(Lang.Text("Select.Instance.Settings"), "lucide/settings", () => OpenSettings(mcInstance));
                Add("复制为新实例", "lucide/folder-open", () => LauncherMigrationDialog.Show(mcInstance.Name));
                if (incomplete)
                    Add(Lang.Text("Launch.Home.Button.Launch"), "lucide/play", () => LaunchInstance(mcInstance));
            }
            Add(Lang.Text("Select.Instance.OpenFolder"), "lucide/folder-open", () => PageInstanceOverall.OpenVersionFolder(mcInstance));
            menu.Items.Add(new Separator());
            Add(Lang.Text("Common.Action.Delete"), "lucide/trash-2", () => DeleteVersion(item, mcInstance));
            menu.IsOpen = true;
        }
        more.Click += (_, _) => OpenMenu();
        Grid.SetColumn(actions, 5);
        Grid.SetRowSpan(actions, 4);
        item.Children.Add(actions);
        item.Loaded += (_, _) =>
        {
            var selected = mcInstance == ModInstanceList.McMcInstanceSelected;
            current.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            primary.SetResourceReference(StyleProperty, selected ? "LibraryPrimary" : "LibrarySecondary");
        };
        item.Click += (_, e) => Item_Click(item, e);
        item.KeyDown += (_, e) =>
        {
            if (!item.IsKeyboardFocused) return;
            if (e.Key is Key.Enter or Key.Space) Item_Click(item, e);
            else if (e.Key == Key.Apps || ((e.Key == Key.F10 || e.SystemKey == Key.F10) &&
                                          Keyboard.Modifiers == ModifierKeys.Shift)) OpenMenu();
            else return;
            e.Handled = true;
        };
        item.MouseRightButtonUp += (_, _) =>
        {
            OpenMenu();
        };
        return item;
    }

    private static void OpenSettings(McInstance instance)
    {
        PageInstanceLeft.McInstance = instance;
        ModMain.frmMain.PageChange(FormMain.PageType.InstanceSetup);
    }

    internal static void OpenInstallReport(McInstance instance)
    {
        var folder = Path.Combine(instance.PathInstance, "PCL");
        var report = Path.Combine(folder, ModpackInstallStatus.ManualDownloadReportName);
        if (!File.Exists(report)) report = Path.Combine(folder, ModpackInstallStatus.FailureReportName);
        if (File.Exists(report)) ModBase.OpenExplorer(report);
        else PageInstanceOverall.OpenVersionFolder(instance);
    }

    internal static void LaunchInstance(McInstance instance)
    {
        if (ModLaunch.mcLaunchLoader.State == ModBase.LoadState.Loading)
        {
            HintService.Hint(Lang.Text("Minecraft.Launch.Error.AlreadyLaunching"), HintType.Error);
            return;
        }
        if (File.Exists(Path.Combine(instance.PathInstance, ".pclignore")))
        {
            HintService.Hint(Lang.Text("Launch.Home.Instance.InstallingCannotLaunch"), HintType.Error);
            return;
        }
        if (ProfileService.Current is null)
        {
            ModMain.frmMain.ShowAccountPanel();
            return;
        }
        if (ModLaunch.McLaunchStart(new ModLaunch.McLaunchOptions { instance = instance }))
            ModMain.frmMain.PageChange(FormMain.PageType.Launch);
    }

    #endregion

    #region 页面事件

    // 点击选项
    public static void Item_Click(MyListItem sender, EventArgs e)
    {
        var instance = (McInstance)sender.Tag;
        if (new McInstance(instance.PathInstance).Check())
        {
            // 正常实例
            ModInstanceList.McMcInstanceSelected = instance;
            States.Game.SelectedInstance = ModInstanceList.McMcInstanceSelected.Name;
            if (ModMain.frmMain.pageCurrent == FormMain.PageType.InstanceList)
                ModMain.frmMain.PageChange(FormMain.PageType.Launch);
            else
                ModMain.frmMain.PageBack();
        }
        else
        {
            // 错误实例
            PageInstanceOverall.OpenVersionFolder(instance);
        }
    }

    private void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        ModMain.frmMain.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadInstall);
    }

    // 修改此代码时，同时修改 PageInstanceOverall 中的代码
    public static void DeleteVersion(MyListItem item, McInstance mcInstance)
    {
        try
        {
            var isShiftPressed = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
            var isHintIndie = mcInstance.state != McInstanceState.Error &&
                              (mcInstance.PathIndie ?? "") != (ModFolder.mcFolderSelected ?? "");
            var confirmMsg = isShiftPressed
                ? Lang.Text("Select.Instance.Delete.ConfirmPermanentMessage", mcInstance.Name)
                : Lang.Text("Select.Instance.Delete.ConfirmMessage", mcInstance.Name);
            var confirmFullMsg = confirmMsg +
                                 (isHintIndie ? "\r\n" + Lang.Text("Select.Instance.Delete.IsolatedWarning") : "");
            switch (ModMain.MyMsgBox(confirmFullMsg, Lang.Text("Select.Instance.Delete.ConfirmTitle"),
                        button2: Lang.Text("Common.Action.Cancel"), isWarn: true))
            {
                case 1:
                {
                    ModBase.IniClearCache(Path.Combine(mcInstance.PathIndie, "options.txt"));
                    ((DynamicCacheConfigStorage)ConfigService.GetProvider(ConfigSource.GameInstance)).InvalidateCache(
                        mcInstance.PathInstance);
                    if (isShiftPressed)
                    {
                        ModBase.DeleteDirectory(mcInstance.PathInstance);
                        HintService.Hint(Lang.Text("Select.Instance.Delete.PermanentSuccess", mcInstance.Name),
                            HintType.Success);
                    }
                    else
                    {
                        FileSystem.DeleteDirectory(mcInstance.PathInstance, UIOption.AllDialogs,
                            RecycleOption.SendToRecycleBin);
                        HintService.Hint(Lang.Text("Select.Instance.Delete.RecycleBinSuccess", mcInstance.Name),
                            HintType.Success);
                    }

                    break;
                }
                case 2:
                {
                    return;
                }
            }

            // 从 UI 中移除
            if ((mcInstance.displayType == McInstanceCardType.Hidden || !mcInstance.IsStar) &&
                ModMain.frmSelectRight?.BtnReset.Visibility != Visibility.Visible)
            {
                // 仅出现在当前卡片
                var parent = (StackPanel)item.Parent;
                if (parent.Children.Count > 2) // 当前的项目与一个占位符
                {
                    // 删除后还有剩
                    var card = (MyCard)parent.Parent;
                    card.Title = card.Title.Replace($"({Lang.Number(parent.Children.Count - 1, "N0")})",
                        $"({Lang.Number(parent.Children.Count - 2, "N0")})"); // 有一个占位符
                    parent.Children.Remove(item);
                    if (ModInstanceList.McMcInstanceSelected is not null && (mcInstance.PathInstance ?? "") ==
                        (ModInstanceList.McMcInstanceSelected.PathInstance ?? ""))
                        // 删除当前实例就更改选择
                        ModInstanceList.McMcInstanceSelected = (McInstance)((MyListItem)parent.Children[0]).Tag;
                    ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
                        ModLoader.LoaderFolderRunType.UpdateOnly, 1, @"versions\");
                }
                else
                {
                    // 删除后没剩了
                    ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
                        ModLoader.LoaderFolderRunType.ForceRun, 1, @"versions\");
                }
            }
            else
            {
                // 刷新收藏分组与筛选后的匹配数量。
                ModLoader.LoaderFolderRun(ModInstanceList.mcInstanceListLoader, ModFolder.mcFolderSelected,
                    ModLoader.LoaderFolderRunType.ForceRun, 1, @"versions\");
            }
        }
        catch (OperationCanceledException ex)
        {
            ModBase.Log(ex, $"删除实例 {mcInstance.Name} 被主动取消");
        }
        catch (Exception ex)
        {
            ModBase.Log(
                ex,
                Lang.Text("Select.Instance.Error.Delete", mcInstance.Name),
                ModBase.LogLevel.Msgbox,
                userSummary: Lang.Text("Select.Instance.Error.Delete", mcInstance.Name));
        }
    }

    public void BtnEmptyDownload_Loaded()
    {
        var allowDownload = (!Config.Preference.Hide.PageDownload || PageSetupUI.HiddenForceShow) && !showHidden;
        var emptyFolder = FilterBar.Visibility == Visibility.Collapsed;
        BtnNewInstance.Visibility = allowDownload && !emptyFolder ? Visibility.Visible : Visibility.Collapsed;
        BtnEmptyDownload.Visibility = allowDownload && emptyFolder ? Visibility.Visible : Visibility.Collapsed;
    }

    #endregion
}
