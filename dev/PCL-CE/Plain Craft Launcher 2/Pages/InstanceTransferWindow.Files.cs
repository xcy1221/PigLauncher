using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace PCL;

public partial class InstanceTransferWindow
{
    private TransferData _batchData = TransferData.Standard & ~TransferData.Preferences;
    private bool _refreshing, _changingScope;
    private int _fileRequest;
    private TransferFileSelection? _visibleFiles;

    private void SelectionView_Changed(object? sender, EventArgs args) => RefreshContents();

    private void RefreshContents()
    {
        bool showFiles = SelectionView.Files;
        CategoryPanel.Visibility = showFiles ? Visibility.Collapsed : Visibility.Visible;
        FilePanel.Visibility = ClearFiles.Visibility = showFiles ? Visibility.Visible : Visibility.Collapsed;
        BatchData.Visibility = !showFiles ? Visibility.Visible : Visibility.Collapsed;

        var selected = _rows.Where(row => row.Pick.IsChecked == true).Select(row => row.Item).ToList();
        var current = FileInstance.SelectedItem as TransferSelection;
        _changingScope = true;
        try
        {
            FileInstance.ItemsSource = selected;
            FileInstance.SelectedItem = current != null && selected.Contains(current) ? current : selected.FirstOrDefault();
        }
        finally { _changingScope = false; }

        if (showFiles) ShowFilesForInstance();
        else
        {
            _fileRequest++;
            _visibleFiles = null;
            if (selected.Count == 0) FileTree.Bind(null);
            UpdateCategoryChecks(selected);
        }
    }

    private void UpdateCategoryChecks(List<TransferSelection> selected)
    {
        _refreshing = true;
        try
        {
            foreach (var (key, box) in _choices)
            {
                // 仅一次勾选可改变分类。显示半选、切换视图和更换实例都不能改写选择。
                bool? state = _batchData.HasFlag(key);
                for (int i = 0; i < selected.Count; i++)
                {
                    var item = selected[i];
                    bool? next = item.FileSelection is { } files ? files.CategoryState(key) : _batchData.HasFlag(key);
                    if (i != 0 && state != next) { state = null; break; }
                    state = next;
                    if (state == null) break;
                }
                box.IsChecked = state;
            }
            AdjustHint.Text = selected.Any(item => item.FileSelection != null)
                ? "横线表示部分选中。更改分类会统一已选实例的这一类内容，其他选择保持不变。"
                : "点击「调整」确认存档和运行目录。模组与整合包脚本可运行代码，请只迁移可信来源。";
        }
        finally { _refreshing = false; }
    }

    private void CategoryChanged(object sender, RoutedEventArgs args)
    {
        if (_refreshing || sender is not CheckBox { Tag: TransferData key, IsChecked: bool value }) return;
        _batchData = value ? _batchData | key : _batchData & ~key;
        try
        {
            foreach (var row in _rows.Where(r => r.Pick.IsChecked == true))
            {
                if (row.Item.FileSelection is not { } files) continue;
                files.SetCategory(key, value);
                if (value && key == TransferData.Worlds && !files.Independent)
                    Status.Text = "共享或自定义目录的存档请在「按文件」中逐个选择。";
            }
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        UpdateCategoryChecks(_rows.Where(r => r.Pick.IsChecked == true).Select(r => r.Item).ToList());
    }

    private void FileInstance_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!_changingScope && SelectionView.Files) ShowFilesForInstance();
    }

    private async void ShowFilesForInstance()
    {
        var request = ++_fileRequest;
        var item = FileInstance.SelectedItem as TransferSelection;
        _visibleFiles = null;
        ClearFiles.IsEnabled = false;
        FileScope.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        FileRoot.Text = item?.RunningDirectory ?? "";
        FileRoot.ToolTip = string.IsNullOrWhiteSpace(FileRoot.Text) ? null : FileRoot.Text;
        FileHint.Text = "";
        FileMessage.Visibility = Visibility.Visible;
        FileMessage.Text = item == null ? "请先在左侧勾选要迁移的实例。" : "正在读取目录…";
        if (item == null || !item.ConfirmedData || string.IsNullOrWhiteSpace(item.RunningDirectory))
        {
            FileTree.Bind(null);
            if (item != null) FileMessage.Text = "请点击「调整」，确认存档和模组所在的目录。";
            return;
        }
        try
        {
            var files = item.FileSelection;
            if (files == null)
            {
                FileTree.Bind(null);
                var source = FileSource(item, item.RunningDirectory, _batchData);
                files = await Task.Run(() => TransferFileSelection.Open(source, append: false));
            }
            if (_fileRequest != request) return;
            FileMessage.Visibility = Visibility.Collapsed;
            FileHint.Text = !files.Independent ? "共享或自定义目录的存档需逐个勾选。"
                : "仅调整当前实例的复制内容。存档按整个世界复制。缺少模组可能影响启动。";
            // 即使只浏览未改勾选，预览也须核对已展示过的目录，避免用户看到的列表悄悄变化。
            item.FileSelection = _visibleFiles = files;
            FileTree.Bind(files);
            ClearFiles.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (_fileRequest != request) return;
            FileTree.Bind(null);
            FileMessage.Text = "无法读取目录。" + ex.Message;
        }
    }

    private static TransferSelection FileSource(TransferSelection item, string root, TransferData data)
    {
        bool same = string.Equals(item.RunningDirectory, root, StringComparison.OrdinalIgnoreCase);
        var draft = new TransferSelection(item.SourceRoot, item.Id)
        {
            InstancePath = item.InstancePath, RunningDirectory = root, Data = data,
            ConfirmedData = same && item.ConfirmedData, Options = item.Options,
            Worlds = same && item.Worlds != null ? new(item.Worlds, StringComparer.OrdinalIgnoreCase) : null
        };
        if (same) draft.Extras.UnionWith(item.Extras);
        return draft;
    }

    private void FileTree_Changed(object? sender, EventArgs args)
    {
        if (_visibleFiles == null || FileInstance.SelectedItem is not TransferSelection item ||
            item.FileSelection != _visibleFiles) return;
        Describe(item, _rows.First(row => row.Item == item).Note);
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_visibleFiles == null) return;
        _visibleFiles.Clear();
        FileTree.RefreshSelection();
        FileTree_Changed(sender, e);
    }

    private void FileAdjust_Click(object sender, RoutedEventArgs e)
    {
        if (FileInstance.SelectedItem is TransferSelection item)
            OpenAdjustment(item, _rows.First(row => row.Item == item).Note);
    }

    private void OpenAdjustment(TransferSelection item, TextBlock note)
    {
        try
        {
            if (!Adjust(item)) return;
            Describe(item, note);
            RefreshContents();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private static void DescribeFiles(StringBuilder text, TransferPlan plan, TransferSelection item)
    {
        if (item.FileSelection is not { } selection) return;
        var version = Path.Combine("versions", item.TargetId) + "\\";
        var root = selection.Root.TrimEnd('\\') + "\\";
        var files = plan.Files.Where(f => f.Source != null &&
            f.Source.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
            f.Relative.StartsWith(version, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Relative[version.Length..])
            .Where(relative => InstanceTransfer.Category(relative.Split('\\')[0]) != TransferData.None ||
                               InstanceTransfer.Extra(relative.Split('\\')[0], item.TargetId)).ToList();
        text.AppendLine($"所选数据    {files.Count:N0} 个文件");
        foreach (var path in files.Take(12)) text.AppendLine("    " + path);
        if (files.Count > 12) text.AppendLine($"    另有 {files.Count - 12:N0} 个文件");
    }
}
