using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;
using PCL.Core.App;
using PCL.Core.App.IoC;
using PCL.Core.Minecraft.Profile;
using PCL.Core.Minecraft.Profile.Models;
using PCL.Core.UI.Theme;

internal static partial class Checks
{
    // 使用隔离目录中的 apphost，避免启动器的游戏目录扫描触及开发环境。
    private static void UiChecks()
    {
        var root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        if (!ModBase.exePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the checks from an app directory inside PIGLAUNCHER_TEST_ROOT.");
        Lifecycle.CurrentApplication = System.Windows.Application.Current;
        ThemeService.ApplyGrayResources();
        ThemeService.ApplyColorResources();
        Config.Preference.Pig.Enabled = true;
        Config.Preference.Pig.UseIllustrations = true;
        Config.Preference.Pig.Rotate = false;
        Config.Preference.Pig.HomeScene = "";
        States.System.LastVersion = ModBase.versionCode;
        var game = Path.Combine(Root, "app", ".minecraft");
        States.Game.FolderChoiceMade = true;
        States.Game.Folders = ".minecraft>" + game + "\\";
        States.Game.SelectedFolder = game + "\\";
        States.Game.SelectedInstance = "雪松小屋";
        ModInstanceList.mcInstanceListForceRefresh = true;
        Config.Preference.Hide.FunctionSelect = false;
        var fixtures = new[] {
            ("雪松小屋", "1.21.1", "net.neoforged:neoforge:21.1.72"), ("丰收物语", "1.21.1", "net.fabricmc:fabric-loader:0.16.9"),
            ("原版生存", "1.21.1", ""), ("机械动力", "1.21.1", "net.minecraftforge:forge:1.21.1-52.0.1"),
            ("星夜织梦", "1.21.1", "org.quiltmc:quilt-loader:0.27.0-beta.1"), ("落日小径", "1.21.1", "optifine:OptiFine:1.21.1_HD_U_J1"),
            ("旧日工坊", "1.8.9", "net.legacyfabric:intermediary:1.8.9"), ("轻量山谷", "1.12.2", "com.mumfrey:liteloader:1.12.2")
        };
        foreach (var (name, version, loader) in fixtures)
        {
            var dir = Path.Combine(game, "versions", name);
            Directory.CreateDirectory(dir);
            States.Instance.LastPlayed[dir + "\\"] = "";
            File.WriteAllText(Path.Combine(dir, name + ".json"), JsonSerializer.Serialize(new
            {
                id = name, type = "release", clientVersion = version, releaseTime = "2024-08-08T00:00:00Z",
                time = "2024-08-08T00:00:00Z", mainClass = "net.minecraft.client.main.Main", assets = "17",
                // 使用完整版本清单，避免 LiteLoader 被当作需要额外原版目录的旧式继承实例。
                logging = new { },
                libraries = loader == "" ? [] : new[] { new { name = loader } },
                arguments = new { game = loader.StartsWith("net.neoforged")
                    ? new[] { "--fml.neoForgeVersion", "21.1.72", "--fml.mcVersion", "1.21.1" } : [], jvm = Array.Empty<string>() }
            }));
        }

        Run("ui-embedded-scene-pairs", () =>
        {
            foreach (var name in new[] { "Blossom", "Meadow", "Castle", "Windmill", "Snow", "Islands",
                         "Vanilla", "Forge", "Fabric", "NeoForge", "Quilt", "Snapshot", "OptiFine" })
            foreach (var wide in new[] { false, true })
            {
                var uri = $"{ModBase.pathImage}PigArtwork/{name}{(wide ? "-Wide" : "")}.png";
                var bitmap = new BitmapImage(new Uri(uri));
                Require(bitmap.PixelHeight == (wide ? 164 : 88));
                Require(bitmap.PixelWidth == (wide ? 480 : name == "NeoForge" ? 280 : 224));
            }
        });

        Run("ui-startup-and-profile", () =>
        {
            // 导航控件会把异常转成提示，单看窗口能否构造成功会漏报。
            Exception? navigationError = null;
            void ObserveNavigation(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
            {
                if (e.Exception is NullReferenceException && e.Exception.TargetSite?.DeclaringType == typeof(FormMain))
                    navigationError ??= e.Exception;
            }
            FormMain form;
            AppDomain.CurrentDomain.FirstChanceException += ObserveNavigation;
            try { form = new FormMain(); }
            finally { AppDomain.CurrentDomain.FirstChanceException -= ObserveNavigation; }
            if (navigationError != null)
                throw new InvalidOperationException("Main window navigation failed during startup.", navigationError);
            Require(((MyRadioButton)form.FindName("BtnTitleSelect0")).Checked);
            Require(((Grid)form.FindName("AccountLayer")).Visibility == Visibility.Hidden);
            ModSetup.UiLogoType(1);
            var content = (Grid)form.Content;
            form.Content = null;
            var surface = (Grid)form.FindName("PanForm");
            surface.HorizontalAlignment = HorizontalAlignment.Left;
            surface.VerticalAlignment = VerticalAlignment.Top;
            var panel = (Grid)form.FindName("PanMain");
            var title = (Grid)form.FindName("PanTitle");
            var home = (PigHome)ModMain.frmLaunchRight!.FindName("Home");
            var launch = ModMain.frmLaunchLeft!;
            surface.Background = (Brush)form.FindResource("ColorBrushBackground");
            surface.Opacity = panel.Opacity = title.Opacity = 1;
            using var host = new HwndSource(new HwndSourceParameters("PigLauncher UI checks")
            {
                Width = 1800, Height = 1100, WindowStyle = unchecked((int)0x80000000)
            });
            host.RootVisual = content;

            void Layout(int width, int height)
            {
                surface.Width = panel.Width = width;
                surface.Height = height;
                panel.Height = height - title.Height;
                surface.Measure(new Size(width, height));
                surface.Arrange(new Rect(0, 0, width, height));
                surface.UpdateLayout();
            }
            Layout(1000, 668);
            WaitUntil(() => ((ItemsControl)home.FindName("Recent")).Items.Count == 3);
            Require(ModInstanceList.McMcInstanceSelected.state == McInstanceState.NeoForge);
            Require(((TextBlock)home.FindName("InstanceTitle")).Text == "雪松小屋");
            Require(((TextBlock)home.FindName("LoaderText")).Text.StartsWith("NeoForge"));
            Require(((TextBlock)home.FindName("PlayTitle")).Text == "添加账号");
            Require(((TextBlock)home.FindName("SectionTitle")).Text == "其他实例");
            var instances = ModInstanceList.mcInstanceList.Values.SelectMany(values => values).ToArray();
            foreach (var invalid in instances.Where(i => i.state == McInstanceState.Error))
                throw new InvalidOperationException($"Invalid UI fixture {invalid.Name}: {invalid.Desc}");
            foreach (var instance in instances)
                States.Instance.LastPlayed[instance.PathInstance] = DateTime.UtcNow.AddDays(-1).ToString("O");
            var fabric = instances.First(i => i.state == McInstanceState.Fabric);
            States.Instance.LastPlayed[fabric.PathInstance] = DateTime.UtcNow.ToString("O");
            launch.RefreshButtonsUI();
            WaitUntil(() => ((TextBlock)home.FindName("SectionTitle")).Text == "最近游玩");
            foreach (var (w, h) in new[] { (1000, 668), (790, 450), (1780, 1080) })
            {
                Layout(w, h);
                SaveUi(surface, "home-" + w);
            }
            Layout(1000, 668);
            var picker = (System.Windows.Controls.Primitives.Popup)home.FindName("Picker");
            ((Button)home.FindName("Switch")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => picker.IsOpen);
            var search = (TextBox)home.FindName("QuickSearch");
            var listbox = (ListBox)home.FindName("QuickList");
            Require(listbox.Items.Count == fixtures.Length);
            search.Text = "1.21.1 Fabric";
            Require(listbox.Items.Count == 1 && listbox.SelectedIndex == 0);
            search.Text = "No such instance";
            Require(listbox.Items.Count == 0 && ((TextBlock)home.FindName("NoMatch")).Visibility == Visibility.Visible);
            picker.IsOpen = false;
            var account = (Button)form.FindName("AccountButton");
            var overlay = (Grid)form.FindName("AccountLayer");
            ((Button)home.FindName("Play")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(overlay.Visibility == Visibility.Visible);
            WaitUntil(() => ModMain.frmLoginProfile?.FindName("NewOffline") is Button { IsVisible: true });
            Require(((TextBlock)form.FindName("AccountTitle")).Text == "添加账号");
            Layout(1000, 668);
            SaveUi(surface, "account");
            account.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(overlay.Visibility == Visibility.Hidden);
            var uuid = ProfileUi.GetOfflineUuid("PigTester");
            var profile = new McProfile
            {
                ProfileType = ProfileType.Offline, UserName = "PigTester", Uuid = uuid,
                ClientToken = uuid, AccessToken = uuid, ProfileId = Guid.NewGuid().ToString("N")
            };
            ProfileService.Add(profile);
            try
            {
                launch.RefreshPage(false);
                WaitUntil(() => ((TextBlock)form.FindName("AccountName")).Text == "PigTester" &&
                                ((TextBlock)home.FindName("PlayTitle")).Text == "启动游戏");
                Layout(1000, 668);
                SaveUi(surface, "ready");
                var recent = (ItemsControl)home.FindName("Recent");
                var row = (ContentPresenter)recent.ItemContainerGenerator.ContainerFromIndex(0);
                var select = Descendants<Button>(row).First();
                select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => ((TextBlock)home.FindName("LoaderText")).Text.StartsWith("Fabric"));
                Require(ModInstanceList.McMcInstanceSelected == fabric);
                Layout(1000, 668);
                SaveUi(surface, "fabric");
                CheckHomeIllustrations(home, surface, instances);
                Config.Preference.Hide.FunctionSelect = true;
                PageSetupUI.HiddenRefresh();
                WaitUntil(() => recent.Visibility == Visibility.Collapsed);
                Require(account.Visibility == Visibility.Visible);
            }
            finally
            {
                Config.Preference.Hide.FunctionSelect = false;
                ProfileService.Remove(profile);
                launch.RefreshPage(false);
            }
            PageSetupUI.HiddenRefresh();
            // 未提交的第三方登录表单关闭后，应清空输入，后续目标不能继承前一次表单。
            PageLoginAuth.draggedAuthServer = "https://fixture.invalid";
            PageLoginAuth.draggedAuthServerOAuthSupported = false;
            launch.RefreshPage(false, ModLaunch.McLoginType.Auth);
            WaitUntil(() => ModMain.frmLoginAuth?.IsLoaded == true);
            var pass = (PasswordBox)ModMain.frmLoginAuth!.FindName("TextPass");
            pass.Password = "test-only";
            account.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(pass.Password.Length == 0 && !ProfileService.IsCreatingProfile);

            var selected = ModInstanceList.McMcInstanceSelected;
            ModInstanceList.McMcInstanceSelected = null!;
            launch.RefreshButtonsUI();
            WaitUntil(() => ((TextBlock)home.FindName("PlayTitle")).Text == "下载游戏");
            Require(((Button)home.FindName("Play")).IsEnabled);
            ModInstanceList.McMcInstanceSelected = selected;
            launch.RefreshButtonsUI();
            WaitUntil(() => ((TextBlock)home.FindName("InstanceTitle")).Text == selected.Name);

            var list = new StackPanel { Background = surface.Background, Width = 720,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            foreach (var instance in instances)
            {
                var item = PageSelectRight.McVersionListItem(instance);
                var thumbnail = item.Children.OfType<Border>().Select(b => b.Background).OfType<ImageBrush>().Single();
                var key = instance.state switch
                {
                    McInstanceState.Original => "Vanilla", McInstanceState.LegacyFabric => "Fabric",
                    McInstanceState.LiteLoader => "Islands", _ => instance.state.ToString()
                };
                Require(IsArtwork(thumbnail.ImageSource, key));
                list.Children.Add(item);
            }
            host.RootVisual = list;
            WaitUntil(() => list.IsLoaded);
            list.Measure(new Size(720, 1000));
            list.Arrange(new Rect(0, 0, 720, list.DesiredSize.Height));
            SaveUi(list, "library");
            var settings = new PageSetupPig { Width = 770, Height = 520,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            host.RootVisual = settings;
            WaitUntil(() => settings.IsLoaded);
            settings.UpdateLayout();
            Require(((Panel)settings.FindName("SceneChoices")).Children.Count == 7);
            SaveUi(settings, "settings");
            var illustrations = (MyCheckBox)settings.FindName("CheckIllustrations");
            var rotate = (MyCheckBox)settings.FindName("CheckRotate");
            var stage = (Grid)settings.FindName("PreviewStage");
            var backdrop = (Border)settings.FindName("Backdrop");
            ImageSource Preview() => ((ImageBrush)backdrop.Background).ImageSource;
            Require(illustrations.Checked == true && !stage.IsVisible && !rotate.IsEnabled && Preview() is CroppedBitmap);
            illustrations.SetChecked(false, true);
            WaitUntil(() => !Config.Preference.Pig.UseIllustrations && stage.IsVisible && rotate.IsEnabled &&
                            IsArtwork(Preview(), "Fabric-Wide"));
            SaveUi(settings, "settings-classic");
            illustrations.SetChecked(true, true);
            WaitUntil(() => Config.Preference.Pig.UseIllustrations && !stage.IsVisible && !rotate.IsEnabled &&
                            Preview() is CroppedBitmap);
        });
        Run("ui-migration-refresh", () =>
        {
            // 从首页首次导入，再在已创建实例库的情况下仅修改同一目录的选中项。
            var source = Directory.CreateDirectory(Path.Combine(Root, "import-fixture")).FullName;
            foreach (var id in new[] { "Alpha", "Beta" })
            {
                var target = Directory.CreateDirectory(Path.Combine(source, ".minecraft", "versions", id)).FullName;
                File.WriteAllText(Path.Combine(target, id + ".json"), JsonSerializer.Serialize(new
                {
                    id, type = "release", clientVersion = "1.21.1", time = "2024-08-08T00:00:00Z",
                    releaseTime = "2024-08-08T00:00:00Z", mainClass = "net.minecraft.client.main.Main",
                    assets = "17", logging = new { }, libraries = Array.Empty<string>(),
                    arguments = new { game = Array.Empty<string>(), jvm = Array.Empty<string>() }
                }));
            }
            foreach (string selected in new[] { "Alpha", "Beta" })
            {
                if (selected == "Beta") ModMain.frmSelectLeft ??= new PageSelectLeft();
                File.WriteAllText(Path.Combine(source, "hmcl.json"), JsonSerializer.Serialize(new
                {
                    last = "Demo", configurations = new { Demo = new
                    {
                        gameDir = ".minecraft", selectedMinecraftVersion = selected,
                        global = new { gameDirType = 0, autoMemory = true }
                    } }
                }));
                var plan = LauncherMigration.Scan(source, "HMCL");
                var result = plan.Apply([plan.Selected!], true, true, true);
                PageSelectLeft.RefreshAfterMigration(result.Active!);
                WaitUntil(() => ModInstanceList.McMcInstanceSelected?.Name == selected &&
                    ModInstanceList.mcInstanceListLoader.State == ModBase.LoadState.Finished);
                Require(ModInstanceList.McMcInstanceSelected.PathIndie == result.Active);
                Require(ModBase.ReadIni(Path.Combine(result.Active!, "PCL.ini"), "Version") == selected);
            }
        });
        Run("ui-advanced-transfer", () =>
        {
            var source = Path.Combine(Root, "ui-transfer-source");
            var target = Path.Combine(Root, "ui-transfer-target");
            CreateFixtureFile(source, "versions/雪松/雪松.json", """{"id":"雪松","libraries":[]}""");
            CreateFixtureFile(source, "versions/雪松/雪松.jar", "example");
            CreateFixtureFile(source, "versions/雪松/PCL/config.v1.yml",
                "VersionArgumentIndieV2: true\nVersionRamType: 1\nVersionRamCustom: 17\nCustomInfo: example");
            CreateFixtureFile(source, "versions/雪松/saves/保留的世界/level.dat", "world");
            CreateFixtureFile(source, "versions/雪松/mods/保留.jar", "selected");
            CreateFixtureFile(source, "versions/雪松/mods/跳过.jar", "skipped");
            var before = FileSnapshot(source);
            var window = new InstanceTransferWindow
            {
                ShowInTaskbar = false, Top = -9000, Left = -9000,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
            };
            try
            {
                window.Show();
                T Get<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
                void Click(Button b)
                {
                    // 模拟真实的 WPF 消息分发，给异步按钮回调安装 DispatcherSynchronizationContext。
                    var click = window.Dispatcher.InvokeAsync(() => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                    WaitUntil(() => click.Task.IsCompleted);
                    click.Task.GetAwaiter().GetResult();
                }
                void Ready() => WaitUntil(() => Get<Button>("Next").IsEnabled);
                var original = (States.Game.Folders, States.Game.SelectedFolder, States.Game.SelectedInstance,
                    ModFolder.mcFolderSelected, ModInstanceList.McMcInstanceSelected);
                foreach (var removed in new[] { "SwitchAfter", "Memory", "Mode", "Network", "ExistingId", "ExistingPreferences", "Overwrite" })
                    Require(window.FindName(removed) == null);
                var picker = Get<InstancePreferencePicker>("Preferences");
                var master = (CheckBox)picker.FindName("KeepPreferences");
                var fields = (Panel)picker.FindName("Fields");
                var expand = (Button)picker.FindName("PreferenceDetails");
                window.UpdateLayout();
                var bodyPosition = Get<StackPanel>("Rows").TranslatePoint(new Point(), window);
                Require(!fields.IsVisible && picker.Selected == InstancePreferences.All && master.IsChecked == true);
                Click(expand);
                WaitUntil(() => fields.IsVisible);
                window.UpdateLayout();
                Require(fields.Children.Count == 8 && bodyPosition == Get<StackPanel>("Rows").TranslatePoint(new Point(), window));
                var partial = InstancePreferences.All & ~InstancePreferences.Memory;
                fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content, "内存分配")).IsChecked = false;
                Require(master.IsChecked == null && picker.Selected == partial);
                master.IsChecked = false;
                Require(picker.Selected == InstancePreferences.None);
                master.IsChecked = true;
                Require(picker.Selected == InstancePreferences.All);
                picker.Selected = partial;
                Click(expand);
                WaitUntil(() => !fields.IsVisible);
                Require(master.IsChecked == null);
                var expectedTarget = Path.GetFullPath(game);
                var destination = Get<TextBox>("Target");
                Require(Path.TrimEndingDirectorySeparator(destination.Text) == expectedTarget);
                destination.Text = target;
                Click(Get<Button>("DefaultTarget"));
                Require(Path.TrimEndingDirectorySeparator(destination.Text) == expectedTarget);
                Click(Get<Button>("HistoryButton"));
                var noRecords = Get<TextBlock>("NoRecords");
                Require(noRecords.IsVisible && noRecords.Text == "当前没有迁移记录" && Get<TextBlock>("Status").Text == "");
                Click(Get<Button>("Back"));

                var copyMode = Get<TextBlock>("CopyMode");
                var switcher = Get<TransferViewSwitch>("SelectionView");
                var byFiles = (Button)switcher.FindName("ByFile");
                var byCategory = (Button)switcher.FindName("ByCategory");
                Require(copyMode.IsVisible && copyMode.Text == "复制为新实例" && copyMode.ToolTip != null);
                Require(switcher.IsVisible && picker.IsVisible && picker.Selected == partial);
                Click(byFiles);
                Require(Get<TextBlock>("FileMessage").IsVisible && !Get<Button>("ClearFiles").IsEnabled);
                Require(copyMode.IsVisible && picker.IsVisible && picker.Selected == partial);
                Click(byCategory);
                Require(copyMode.IsVisible && picker.IsVisible && picker.Selected == partial);
                window.UpdateLayout();
                var sourceBox = Get<TextBox>("Source");
                Require(sourceBox.TranslatePoint(new Point(sourceBox.ActualWidth, 0), window).X <
                        destination.TranslatePoint(new Point(), window).X);
                Require(destination.TranslatePoint(new Point(destination.ActualWidth, 0), window).X <
                        copyMode.TranslatePoint(new Point(), window).X);
                Require(picker.TranslatePoint(new Point(), window).X > destination.TranslatePoint(new Point(destination.ActualWidth, 0), window).X &&
                        picker.TranslatePoint(new Point(0, picker.ActualHeight), window).Y < switcher.TranslatePoint(new Point(), window).Y);
                var editor = Get<Grid>("Editor");
                var scanSource = Get<Button>("ScanSource");
                foreach (var blank in new[] { "   ", "" })
                {
                    sourceBox.Text = blank;
                    destination.Text = blank;
                    Require(sourceBox.ToolTip == null && destination.ToolTip == null);
                    Click(scanSource);
                    Ready();
                    Require(Get<ScrollViewer>("Empty").IsVisible && Get<TextBlock>("Status").Text == "请先选择来源目录。");
                }
                var config = Get<Panel>("DataTypes").Children.OfType<CheckBox>().Single(box => Equals(box.Content, "模组配置"));
                Require(config.ToolTip != null && byFiles.ToolTip != null && byCategory.ToolTip != null);
                Require(config.FocusVisualStyle == null && Get<ComboBox>("SourceType").FocusVisualStyle == null);
                foreach (var button in new[] { Get<Button>("BrowseSource"), Get<Button>("BrowseTarget"), scanSource, expand, byFiles })
                {
                    Require(button.Focusable && button.FocusVisualStyle == window.FindResource("MigrationButtonFocus"));
                    Require(!button.Template.Triggers.OfType<Trigger>().Any(t => t.Property == UIElement.IsKeyboardFocusedProperty));
                }
                Require(config.InputHitTest(new Point(8, config.ActualHeight / 2)) != null);
                Require(config.InputHitTest(new Point(config.ActualWidth - 15, config.ActualHeight / 2)) == null);
                var label = Controls<ContentPresenter>(config).First();
                var press = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                label.RaiseEvent(press);
                Require(press.Handled && config.IsChecked == true);
                sourceBox.Text = source;
                Require(Equals(sourceBox.ToolTip, source));
                Click(scanSource);
                Ready();
                Click(Controls<Button>(editor).First(b => Equals(b.Content, "全选")));
                window.UpdateLayout();
                var row = Controls<CheckBox>(Get<StackPanel>("Rows")).Single();
                row.IsChecked = false;
                Require(Get<TextBlock>("CountLabel").Text == "已选 0 / 1 个实例");
                row.IsChecked = true;
                Require(Get<TextBlock>("CountLabel").Text == "已选 1 / 1 个实例");
                var tree = Get<TransferFileTree>("FileTree");
                T VisibleNode<T>(string id) where T : FrameworkElement
                {
                    T? node = null;
                    WaitUntil(() =>
                    {
                        window.UpdateLayout();
                        node = Controls<T>(tree).FirstOrDefault(c => c.IsVisible &&
                            System.Windows.Automation.AutomationProperties.GetAutomationId(c) == id);
                        return node != null;
                    });
                    return node!;
                }
                var mods = Get<Panel>("DataTypes").Children.OfType<CheckBox>().Single(box => Equals(box.Content, "模组"));
                Click(byFiles);
                Click(VisibleNode<Button>("FileExpand:mods"));
                var skip = VisibleNode<CheckBox>(@"FilePick:mods\跳过.jar");
                Require(skip.IsChecked == true);
                skip.SetCurrentValue(CheckBox.IsCheckedProperty, false);
                WaitUntil(() => VisibleNode<CheckBox>("FilePick:mods").IsChecked == null);
                Click(byCategory);
                Require(mods.IsChecked == null);
                mods.IsChecked = true;
                Click(byFiles);
                Require(VisibleNode<CheckBox>(@"FilePick:mods\跳过.jar").IsChecked == true);
                VisibleNode<CheckBox>(@"FilePick:mods\跳过.jar").SetCurrentValue(CheckBox.IsCheckedProperty, false);
                Click(byCategory);
                Require(mods.IsChecked == null);
                destination.Text = "  ";
                Click(Get<Button>("Next"));
                Ready();
                Require(editor.IsVisible && Get<TextBlock>("Status").Text.Contains("请先选择目标目录。") && !Directory.Exists(target));
                destination.Text = target;
                Require(Equals(destination.ToolTip, target));
                SaveUi(window, "transfer");
                Click(Get<Button>("Next"));
                Ready();
                if (!Get<Border>("Review").IsVisible) throw new Exception(Get<TextBlock>("Status").Text);
                Require(!Directory.Exists(target) && Get<TextBox>("Details").Text.Contains("保留的世界"));
                Require(Get<TextBox>("Details").Text.Contains("使用默认值    内存分配"));
                Require(Get<TextBox>("Details").Text.Contains("仅复制本地文件") && Equals(Get<Button>("Next").Content, "确认复制"));
                Require(Get<TextBox>("Details").Text.Contains(@"mods\保留.jar") &&
                    !Get<TextBox>("Details").Text.Contains(@"mods\跳过.jar"));
                Click(Get<Button>("Next"));
                Ready();
                var saved = Path.Combine(target, "versions/雪松/saves/保留的世界/level.dat");
                if (!File.Exists(saved)) throw new Exception(Get<TextBlock>("Status").Text);
                Require(File.ReadAllText(saved) == "world");
                Require(File.ReadAllText(Path.Combine(target, "versions/雪松/mods/保留.jar")) == "selected" &&
                    !File.Exists(Path.Combine(target, "versions/雪松/mods/跳过.jar")));
                Require(TransferSettings.ReadInstance(Path.Combine(target, "versions/雪松"))
                    is { MemoryMode: 2, MemoryTick: null, Description: "example", Isolated: true });
                Require(window.RefreshPath == null);
                Require(original == (States.Game.Folders, States.Game.SelectedFolder, States.Game.SelectedInstance,
                    ModFolder.mcFolderSelected, ModInstanceList.McMcInstanceSelected));
                Click(Get<Button>("HistoryButton"));
                Require(!noRecords.IsVisible && Get<TextBlock>("Status").Text == "");
                Require(Get<StackPanel>("Records").Children.OfType<TextBlock>().Any(t => t.Text.Contains(target)));
                VerifySnapshot(before);
            }
            finally { window.Close(); }

            static IEnumerable<T> Controls<T>(DependencyObject parent) where T : DependencyObject
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is T t) yield return t;
                    foreach (var nested in Controls<T>(child)) yield return nested;
                }
            }
        });
        Run("ui-secondary-pages", () =>
        {
            var manage = new PageSetupGameManage();
            Require(manage.FindName("BtnMigrate") is MyButton { Text: "开始迁移" });
            Require(manage.FindName("BtnUseInPlace") is MyButton { Text: "沿用原目录" });
            var migrationOption = new MyListItem { Title = "游戏目录", Type = MyListItem.CheckType.CheckBox, Checked = true };
            var select = new MyMsgSelect(new ModMain.MyMsgBoxConverter
            {
                MultiSelect = true, Content = new List<MyListItem> { migrationOption }, Button1 = "查看预览", Button2 = "取消",
                Title = "选择要迁移的配置"
            });
            Require(select.Btn1.IsEnabled);
            migrationOption.Checked = false;
            Require(!select.Btn1.IsEnabled);
            migrationOption.Checked = true;
            Require(select.Btn1.IsEnabled);
            _ = new PageSelectRight();
            _ = new PageInstanceOverall();
            _ = new PageSetupPig();
            _ = new PageToolsTest();
            _ = new PageSpeedRight();
            _ = new PageSpeedLeft();
            var download = new PageDownloadInstall();
            var editions = (Panel)download.FindName("EditionTiles");
            foreach (var key in new[] { "Fabric", "Forge", "NeoForge", "OptiFine" })
            {
                var original = (Image)download.FindName("Img" + key);
                var option = editions.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
                    .Single(button => Equals(button.Content, key));
                if (original.Source is not BitmapSource { PixelWidth: > 0 } || !ReferenceEquals(option.Tag, original.Source))
                    throw new InvalidOperationException($"Download icon mismatch for {key}. Original: {original.Source}, tile: {option.Tag}.");
            }
        });
    }

    private static bool IsArtwork(ImageSource source, string name) => source is BitmapImage bitmap &&
        bitmap.UriSource.AbsolutePath.EndsWith($"/PigArtwork/{name}.png", StringComparison.OrdinalIgnoreCase);

    private static void CheckHomeIllustrations(PigHome home, Grid surface, McInstance[] instances)
    {
        var art = (Border)home.FindName("Artwork");
        var button = (Button)home.FindName("PigButton");
        var heart = (Viewbox)home.FindName("Heart");
        var title = (TextBlock)home.FindName("InstanceTitle");
        var recent = (ItemsControl)home.FindName("Recent");
        ImageSource Cover() => ((ImageBrush)art.Background).ImageSource;
        void Select(McInstanceState state)
        {
            var instance = instances.First(i => i.state == state);
            var oldCards = recent.ItemsSource;
            ModInstanceList.McMcInstanceSelected = instance;
            ModMain.frmLaunchLeft!.RefreshButtonsUI();
            WaitUntil(() => title.Text == instance.Name && !ReferenceEquals(oldCards, recent.ItemsSource));
            surface.UpdateLayout();
        }

        // 首页按加载器选图，检查实际显示的母版、行号与裁切范围，避免跨行或叠加旧模型。
        const string first = "Hero/01-Vanilla-NeoForge-Fabric", second = "Hero/02-Forge-Quilt-OptiFine";
        foreach (var (state, sheet, row) in new[] {
            (McInstanceState.Original, first, 0), (McInstanceState.NeoForge, first, 1), (McInstanceState.Fabric, first, 2),
            (McInstanceState.Forge, second, 0), (McInstanceState.Quilt, second, 1), (McInstanceState.OptiFine, second, 2) })
        {
            Select(state);
            if (Cover() is not CroppedBitmap crop || !IsArtwork(crop.Source, sheet) || crop.PixelWidth != 1254 ||
                crop.PixelHeight is < 410 or > 418 || crop.SourceRect.Y < row * 418 ||
                crop.SourceRect.Y + crop.PixelHeight > (row + 1) * 418 || button.IsVisible || heart.IsVisible)
                throw new InvalidOperationException($"Unexpected homepage illustration for {state}.");
            SaveUi(surface, "hero-" + state);
        }
        Select(McInstanceState.LiteLoader);
        Require(IsArtwork(Cover(), "Islands-Wide") && button.IsVisible && heart.IsVisible);
        Select(McInstanceState.LegacyFabric);
        var legacy = Cover();
        Select(McInstanceState.Fabric);
        var fabric = Cover();
        Require(ReferenceEquals(legacy, fabric) && !button.IsVisible && !heart.IsVisible);

        // 同一实例直接切换偏好，避免只在更换实例或重启后才生效。
        Config.Preference.Pig.UseIllustrations = false;
        WaitUntil(() => IsArtwork(Cover(), "Fabric-Wide") && button.IsVisible && heart.IsVisible);
        SaveUi(surface, "hero-classic");
        Config.Preference.Pig.UseIllustrations = true;
        WaitUntil(() => ReferenceEquals(fabric, Cover()) && !button.IsVisible && !heart.IsVisible);
        Config.Preference.Pig.Enabled = false;
        WaitUntil(() => IsArtwork(Cover(), "Fabric-Wide") && !button.IsVisible && !heart.IsVisible);
        Config.Preference.Pig.Enabled = true;
        WaitUntil(() => ReferenceEquals(fabric, Cover()));
        Config.Preference.Pig.HomeScene = "Castle";
        WaitUntil(() => IsArtwork(Cover(), "Castle-Wide") && button.IsVisible && heart.IsVisible);
        Config.Preference.Pig.HomeScene = "";
        WaitUntil(() => ReferenceEquals(fabric, Cover()) && !button.IsVisible && !heart.IsVisible);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void WaitUntil(Func<bool> done)
    {
        var until = Environment.TickCount64 + 8000;
        do
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            if (done()) return;
            Thread.Sleep(16);
        } while (Environment.TickCount64 < until);
        throw new TimeoutException("WPF state did not settle");
    }

    private static void SaveUi(FrameworkElement view, string name)
    {
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(Root, "evidence", name + ".png"));
        encoder.Save(stream);
    }
}
