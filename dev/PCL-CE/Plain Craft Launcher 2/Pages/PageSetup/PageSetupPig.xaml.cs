using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PCL.Core.App;

namespace PCL;

public partial class PageSetupPig
{
    private bool _reloading = true;
    private bool _illustrated;

    public PageSetupPig()
    {
        InitializeComponent();
        foreach (var (key, label) in PigArtwork.SceneOptions)
        {
            var option = new RadioButton
            {
                Tag = key,
                Content = key.Length == 0 ? "跟随实例" : label,
                ToolTip = label,
                Style = (Style)LayoutGrid.FindResource("SceneOption")
            };
            option.Click += (_, _) => Config.Preference.Pig.HomeScene = key;
            SceneChoices.Children.Add(option);
        }
        SliderSpeed.getHintText = new Func<object, object>(v => $"{v}°/秒");
        SliderSize.getHintText = new Func<object, object>(v => $"{Convert.ToInt32(v) + 60}%");
        SliderTilt.getHintText = new Func<object, object>(v => $"{v}°");
        Loaded += (_, _) =>
        {
            PigArtwork.HomeChanged += Reload;
            Reload();
        };
        Unloaded += (_, _) => PigArtwork.HomeChanged -= Reload;
    }

    private void ArrangePreview(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 506;
        SceneChoices.Columns = e.NewSize.Width < 535 ? 4 : 7;
        Grid.SetColumnSpan(SceneCard, narrow ? 2 : 1);
        SceneCard.Margin = narrow ? default : new Thickness(0, 0, 14, 0);
        Grid.SetColumnSpan(MotionCard, narrow ? 2 : 1);
        Grid.SetColumn(MotionCard, narrow ? 0 : 1);
        Grid.SetRow(MotionCard, narrow ? 2 : 1);
        MotionCard.Margin = narrow ? new Thickness(0, 14, 0, 0) : default;
    }

    private void CheckKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || sender is not MyCheckBox check) return;
        if (!e.IsRepeat) check.SetChecked(check.Checked != true, true);
        e.Handled = true;
    }

    private void FitScene(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        var width = e.NewSize.Width;
        if (e.WidthChanged && _illustrated) FitIllustration();
        PreviewPig.Width = Math.Min(width * .32, e.NewSize.Height);
        PreviewPig.Height = PreviewPig.Width * .84;
        PreviewPig.Margin = new Thickness(0, 0, width * .015, e.NewSize.Height * .06);
    }

    // 预览保持横幅比例，避免窄列将靠中间的猪咪裁掉。
    private void FitIllustration()
    {
        Backdrop.MinHeight = _illustrated ? 0 : 128;
        Backdrop.Height = _illustrated ? Math.Max(96, Backdrop.ActualWidth / 2.4) : double.NaN;
    }

    private void RefreshScene()
    {
        var sceneKey = PigArtwork.HomeKey(ModInstanceList.McMcInstanceSelected);
        var source = PigArtwork.HomeImage(sceneKey, out _illustrated);
        Backdrop.Background = new ImageBrush(source)
        {
            Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right
        };
        RenderOptions.SetBitmapScalingMode(Backdrop, _illustrated ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);
        FitIllustration();
        var selected = PigArtwork.SceneOptions.FirstOrDefault(s => s.Key == Config.Preference.Pig.HomeScene);
        if (selected.Key == null) selected = PigArtwork.SceneOptions[0];
        LabScene.Text = selected.Label;
        LabStyle.Text = Config.Preference.Homepage.Type != 0 ? "切换回默认主页后可使用猪咪外观。"
            : !Config.Preference.Pig.Enabled ? "当前仅显示首页背景。"
            : _illustrated ? "关闭插画可切回经典 3D 猪咪，调整旋转、大小和角度。"
            : !Config.Preference.Pig.UseIllustrations ? "当前显示经典 3D 猪咪。"
            : selected.Key.Length != 0 ? "固定背景使用经典 3D 猪咪。选择「跟随实例」可使用插画。"
            : "当前没有对应的插画，使用经典 3D 猪咪。";
        foreach (RadioButton option in SceneChoices.Children)
        {
            var key = (string)option.Tag;
            option.IsChecked = key == selected.Key;
            var image = key.Length == 0 ? PigArtwork.For(ModInstanceList.McMcInstanceSelected) : PigArtwork.Get(key);
            option.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        LabScope.Text = Config.Preference.Homepage.Type == 0 ? "自动保存，仅更改首页" : "当前使用自定义主页，切换回默认主页后生效";
    }

    private void RefreshControls()
    {
        var shown = CheckShow.Checked == true;
        var classic = shown && !_illustrated;
        CheckIllustrations.IsEnabled = shown;
        PreviewStage.Visibility = classic ? Visibility.Visible : Visibility.Hidden;
        RotationOptions.Visibility = ModelOptions.Visibility = classic ? Visibility.Visible : Visibility.Collapsed;
        RotationOptions.IsEnabled = ModelOptions.IsEnabled = classic;
        CheckReverse.IsEnabled = SliderSpeed.IsEnabled = classic && CheckRotate.Checked == true;
    }

    private void Reload()
    {
        _reloading = true;
        ModAnimation.AniControlEnabled++;
        try
        {
            var settings = Config.Preference.Pig;
            CheckShow.Checked = settings.Enabled;
            CheckIllustrations.Checked = settings.UseIllustrations;
            CheckRotate.Checked = settings.Rotate;
            CheckReverse.Checked = settings.Reverse;
            SliderSpeed.Value = Math.Clamp(settings.Speed, 0, 120);
            SliderSize.Value = Math.Clamp(settings.Size, 60, 140) - 60;
            SliderTilt.Value = Math.Clamp(settings.Tilt, 0, 35);
            RefreshScene();
            RefreshControls();
            RefreshLabels();
        }
        finally
        {
            ModAnimation.AniControlEnabled--;
            _reloading = false;
        }
    }

    private void RefreshLabels()
    {
        LabSpeed.Text = $"{SliderSpeed.Value}°/秒";
        LabSize.Text = $"{SliderSize.Value + 60}%";
        LabTilt.Text = $"{SliderTilt.Value}°";
    }

    private void CheckChanged(object sender, bool user)
    {
        if (_reloading) return;
        var settings = Config.Preference.Pig;
        if (sender == CheckShow) settings.Enabled = CheckShow.Checked == true;
        else if (sender == CheckIllustrations) settings.UseIllustrations = CheckIllustrations.Checked == true;
        else if (sender == CheckRotate) settings.Rotate = CheckRotate.Checked == true;
        else if (sender == CheckReverse) settings.Reverse = CheckReverse.Checked == true;
        RefreshControls();
    }

    private void SliderChanged(object sender, bool user)
    {
        if (_reloading) return;
        var settings = Config.Preference.Pig;
        if (sender == SliderSpeed) settings.Speed = SliderSpeed.Value;
        else if (sender == SliderSize) settings.Size = SliderSize.Value + 60;
        else if (sender == SliderTilt) settings.Tilt = SliderTilt.Value;
        RefreshLabels();
    }

    private void ResetPig(object sender, MouseButtonEventArgs e)
    {
        Config.Preference.Pig.Reset();
        Reload();
    }
}
