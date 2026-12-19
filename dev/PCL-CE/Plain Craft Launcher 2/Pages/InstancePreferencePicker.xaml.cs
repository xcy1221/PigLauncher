using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PCL;

/// <summary>批量与单个实例共用同一套复制选项。</summary>
public partial class InstancePreferencePicker : StackPanel
{
    private static readonly (InstancePreferences Key, string Label, string Default)[] Options =
    [
        (InstancePreferences.Memory, "内存分配", "未勾选时跟随全局设置。勾选时保留可识别的分配方式、内存上限和初始值。"),
        (InstancePreferences.Title, "窗口标题", "未勾选时跟随全局窗口标题。"),
        (InstancePreferences.TypeInfo, "版本信息", "未勾选时跟随全局版本信息。"),
        (InstancePreferences.Icon, "实例图标", "未勾选时使用默认图标。"),
        (InstancePreferences.Description, "实例描述", "未勾选时清空自定义描述。"),
        (InstancePreferences.Starred, "收藏状态", "未勾选时不收藏。"),
        (InstancePreferences.LaunchCount, "启动次数", "未勾选时从 0 次开始计数。"),
        (InstancePreferences.LastPlayed, "上次游玩时间", "未勾选时不保留游玩日期。")
    ];

    private bool _updating;
    private Popup? _popup;
    private readonly Dictionary<InstancePreferences, CheckBox> _fields = [];

    public InstancePreferencePicker()
    {
        InitializeComponent();
        KeepPreferences.Checked += MasterChanged;
        KeepPreferences.Unchecked += MasterChanged;
        foreach (var (key, label, hint) in Options)
        {
            var box = new CheckBox { Content = label, ToolTip = hint };
            AutomationProperties.SetAutomationId(box, "Keep" + key);
            ToolTipService.SetPlacement(box, PlacementMode.Bottom);
            box.Checked += FieldChanged;
            box.Unchecked += FieldChanged;
            _fields.Add(key, box);
            Fields.Children.Add(box);
        }
        Selected = InstancePreferences.All;
    }

    // 顶部卡片的细项向下展开，不改变实例列表的高度。单个实例的「调整」仍在原处展开。
    internal void UseDropDown()
    {
        if (_popup != null) return;
        Children.Remove(Choices);
        Choices.Width = 320;
        Choices.Margin = new Thickness(0);
        Choices.BorderThickness = new Thickness(1);
        Choices.SetResourceReference(Border.BorderBrushProperty, "ColorBrushGray5");
        Choices.SetResourceReference(Border.BackgroundProperty, "ColorBrushWhite");
        KeyboardNavigation.SetTabNavigation(Choices, KeyboardNavigationMode.Cycle);
        _popup = new Popup
        {
            PlacementTarget = this, Placement = PlacementMode.Bottom, VerticalOffset = 4,
            AllowsTransparency = true, StaysOpen = false, Child = Choices
        };
        Children.Add(_popup);
        _popup.Closed += (_, _) => SetExpanded(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !_popup.IsOpen) return;
            e.Handled = true;
            _popup.IsOpen = false;
            PreferenceDetails.Focus();
        };
    }

    public InstancePreferences Selected
    {
        get => _fields.Where(pair => pair.Value.IsChecked == true)
            .Aggregate(InstancePreferences.None, (result, pair) => result | pair.Key);
        set
        {
            _updating = true;
            try
            {
                foreach (var (key, box) in _fields) box.IsChecked = value.HasFlag(key);
            }
            finally { _updating = false; }
            UpdateHeader();
        }
    }

    internal static string Names(InstancePreferences keys) =>
        string.Join("、", Options.Where(option => keys.HasFlag(option.Key)).Select(option => option.Label));

    // 键盘和辅助功能可以直接改变勾选状态，不一定触发 Click。
    private void MasterChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating) Selected = KeepPreferences.IsChecked == true ? InstancePreferences.All : InstancePreferences.None;
    }

    private void FieldChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating) UpdateHeader();
    }

    private void UpdateHeader()
    {
        var selected = Selected;
        _updating = true;
        try { KeepPreferences.IsChecked = selected == InstancePreferences.All ? true : selected == InstancePreferences.None ? false : null; }
        finally { _updating = false; }
        int count = Options.Count(option => selected.HasFlag(option.Key));
        int total = Options.Length;
        DetailsLabel.Text = $"细项 {count}/{total}";
        var action = Choices.Visibility == Visibility.Visible ? "收起" : "展开";
        AutomationProperties.SetName(PreferenceDetails, $"{action}实例设置细项，已选 {count} 项，共 {total} 项");
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        bool open = Choices.Visibility != Visibility.Visible;
        if (_popup != null)
        {
            if (open)
            {
                SetExpanded(true);
                _popup.HorizontalOffset = ActualWidth - Choices.Width;
                _popup.IsOpen = true;
                if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
                    Choices.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
            else _popup.IsOpen = false;
            return;
        }
        SetExpanded(open);
        if (open) BringIntoView();
    }

    private void SetExpanded(bool open)
    {
        Choices.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PreferenceDetails.IsHitTestVisible = !open || _popup == null;
        Arrow.RenderTransform = open ? new RotateTransform(180) : Transform.Identity;
        UpdateHeader();
    }
}
