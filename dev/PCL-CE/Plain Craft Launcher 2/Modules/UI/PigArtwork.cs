using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL.Core.App;
using PCL.Core.App.Configuration;

namespace PCL;

/// <summary>实例封面始终由加载器决定。自选风景仅影响首页，不改写实例徽标。</summary>
internal static class PigArtwork
{
    private static readonly (string Key, string Label)[] Scenes =
    [
        ("", "跟随实例类型"), ("Blossom", "樱花湖畔"), ("Meadow", "晴空草原"), ("Castle", "星夜城堡"),
        ("Windmill", "落日风车"), ("Snow", "雪原木屋"), ("Islands", "云海浮岛")
    ];

    private static readonly ConcurrentDictionary<string, BitmapImage> Images = new();
    private static readonly ConcurrentDictionary<(string Sheet, int Row), CroppedBitmap> Illustrations = new();
    internal static IReadOnlyList<(string Key, string Label)> SceneOptions => Scenes;
    internal static event Action? HomeChanged;

    static PigArtwork()
    {
        var observer = new ConfigObserver(ConfigEvent.Changed, _ =>
            ModBase.RunInUi(() =>
            {
                ModMain.frmLaunchRight?.RefreshHome();
                HomeChanged?.Invoke();
            }));
        Config.Preference.Pig.HomeSceneConfig.Observe(observer);
        Config.Preference.Pig.UseIllustrationsConfig.Observe(observer);
        Config.Preference.Pig.EnabledConfig.Observe(observer);
        Config.Preference.Homepage.TypeConfig.Observe(observer);
    }

    internal static string Key(McInstance? instance) => instance?.state switch
    {
        McInstanceState.Original => "Vanilla",
        McInstanceState.Fabric or McInstanceState.LegacyFabric => "Fabric",
        McInstanceState.Forge => "Forge",
        McInstanceState.NeoForge => "NeoForge",
        McInstanceState.Quilt => "Quilt",
        McInstanceState.OptiFine => "OptiFine",
        McInstanceState.Snapshot => "Snapshot",
        _ => "Islands"
    };

    internal static string HomeKey(McInstance? instance)
    {
        var scene = Config.Preference.Pig.HomeScene;
        return !string.IsNullOrEmpty(scene) && Scenes.Any(item => item.Key == scene) ? scene : Key(instance);
    }

    internal static ImageSource For(McInstance? instance, bool wide = false) => Get(Key(instance), wide);

    // 插画只用于默认首页的当前实例。固定背景、精简启动区和隐藏猪咪都保留原无猪横幅。
    internal static ImageSource HomeImage(string key, out bool illustrated)
    {
        var pig = Config.Preference.Pig;
        illustrated = false;
        if (pig.Enabled && pig.UseIllustrations && Config.Preference.Homepage.Type == 0)
        {
            const string first = "Hero/01-Vanilla-NeoForge-Fabric";
            const string second = "Hero/02-Forge-Quilt-OptiFine";
            var (sheet, row) = key switch
            {
                "Vanilla" => (first, 0),
                "NeoForge" => (first, 1),
                "Fabric" => (first, 2),
                "Forge" => (second, 0),
                "Quilt" => (second, 1),
                "OptiFine" => (second, 2),
                _ => (null, 0)
            };
            if (sheet != null)
            {
                illustrated = true;
                return Illustrations.GetOrAdd((sheet, row), static frame =>
                {
                    var source = Load(frame.Sheet);
                    // 每张母版由三幅横图构成，避开上下边缘的接缝。
                    var height = source.PixelHeight / 3;
                    var crop = new CroppedBitmap(source, new Int32Rect(0, frame.Row * height + 2,
                        source.PixelWidth, height - 4));
                    crop.Freeze();
                    return crop;
                });
            }
        }
        return Get(key, true);
    }

    internal static ImageSource Get(string key, bool wide = false)
    {
        if (key is not ("Vanilla" or "Fabric" or "Forge" or "NeoForge" or "Quilt" or "OptiFine" or "Snapshot")
            && !Scenes.Any(item => item.Key.Length > 0 && item.Key == key))
            key = "Islands";
        return Load(wide ? key + "-Wide" : key);
    }

    private static BitmapImage Load(string path) =>
        Images.GetOrAdd(path, static name =>
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri($"pack://application:,,,/Plain Craft Launcher 2;component/Images/PigArtwork/{name}.png");
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        });

    internal static void OpenPicker(FrameworkElement owner)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom, Focusable = true };
        var selected = Config.Preference.Pig.HomeScene;
        if (!Scenes.Any(scene => scene.Key == selected)) selected = "";
        foreach (var (key, label) in Scenes)
        {
            var image = new Image
            {
                Source = key.Length == 0 ? For(ModInstanceList.McMcInstanceSelected) : Get(key),
                Width = 82, Height = 34, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 14, 0),
                Clip = new RectangleGeometry(new Rect(0, 0, 82, 34), 5, 5)
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(image);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 106 });
            var item = new MenuItem { Header = row, IsChecked = selected == key, IsCheckable = true };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            item.Click += (_, _) => Config.Preference.Pig.HomeScene = key;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
