using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PCL;

public partial class TransferViewSwitch : Border
{
    public TransferViewSwitch()
    {
        InitializeComponent();
        ShowFiles(false);
    }

    public bool Files { get; private set; }
    public event EventHandler? Changed;

    private void SelectView(object sender, RoutedEventArgs args)
    {
        if (Files == (sender == ByFile)) return;
        ShowFiles(sender == ByFile);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ShowFiles(bool files)
    {
        Files = files;
        foreach (var button in new[] { ByCategory, ByFile })
        {
            bool active = files == (button == ByFile);
            button.SetResourceReference(Control.BackgroundProperty, active ? "ColorBrushWhite" : "ColorBrushGray8");
            button.SetResourceReference(Control.ForegroundProperty, active ? "ColorBrush2" : "ColorBrushGray2");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? "已选中" : "");
        }
    }
}
