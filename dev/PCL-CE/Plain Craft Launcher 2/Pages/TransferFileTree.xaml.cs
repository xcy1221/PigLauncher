using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace PCL;

/// <summary>按需读取实际目录。同一份选择也供分类控件和迁移计划使用。</summary>
public partial class TransferFileTree : Grid
{
    private readonly List<Row> _rows = [];
    private TransferFileSelection? _selection;
    private int _generation;
    public event EventHandler? SelectionChanged;

    public TransferFileTree()
    {
        InitializeComponent();
        Rows.ItemsSource = _rows;
    }

    public void Bind(TransferFileSelection? selection)
    {
        if (ReferenceEquals(selection, _selection) && _rows.Count > 0)
        {
            RefreshSelection();
            return;
        }

        _generation++;
        _selection = selection;
        _rows.Clear();
        Rows.Items.Refresh();
        Scroller?.ScrollToHome();
        Error.Visibility = Visibility.Collapsed;
        Empty.Visibility = selection == null ? Visibility.Collapsed : Visibility.Visible;
        if (selection == null) return;
        Empty.Text = "正在读取目录…";
        _ = ReadChildren(selection, null);
    }

    public void RefreshSelection()
    {
        // 仅已生成控件的行订阅了属性变化。折叠的子项仍保留在选择模型中。
        foreach (var row in _rows) row.Refresh();
    }

    private ScrollViewer? Scroller => Rows.IsLoaded ? Rows.Template?.FindName("FileScroll", Rows) as ScrollViewer : null;

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row } || _selection == null ||
            !row.Node.CanExpand || row.Generation != _generation || !_rows.Contains(row)) return;
        if (!row.Expanded)
        {
            row.Expanded = true;
            row.Note = "读取中…";
            row.Refresh();
            _ = ReadChildren(_selection, row);
            return;
        }

        row.Request++;
        row.Expanded = false;
        row.Note = null;
        var start = _rows.IndexOf(row) + 1;
        int end = start;
        while (end < _rows.Count && _rows[end].Depth > row.Depth) end++;
        _rows.RemoveRange(start, end - start);
        RefreshRows();
    }

    private void RefreshRows()
    {
        // 批量刷新避免大型模组目录逐项触发布局。保留滚动位置。
        var scroll = Scroller;
        var offset = scroll?.VerticalOffset ?? 0;
        Rows.Items.Refresh();
        scroll?.ScrollToVerticalOffset(offset);
    }

    private async Task ReadChildren(TransferFileSelection selection, Row? parent)
    {
        int generation = _generation;
        int depth = parent == null ? 0 : parent.Depth + 1;
        var request = parent?.Request;
        bool Current() => generation == _generation &&
            (parent == null || (parent.Request == request && parent.Expanded && _rows.Contains(parent)));
        try
        {
            // 只读一层。切换实例、收起再展开或祖先已收起时，丢弃旧请求结果。
            var children = await Task.Run(() => selection.Children(parent?.Node.Relative ?? "")
                .Select(node => new Row(this, selection, node, depth, generation)).ToArray());
            if (!Current()) return;
            if (parent == null)
            {
                Empty.Text = "该目录下没有可选的迁移内容。";
                Empty.Visibility = children.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                parent.Note = children.Length == 0 ? "无可选内容" : null;
                parent.Refresh();
            }
            _rows.InsertRange(parent == null ? 0 : _rows.IndexOf(parent) + 1, children);
            RefreshRows();
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            if (parent == null) Empty.Visibility = Visibility.Collapsed;
            else
            {
                parent.Expanded = false;
                parent.Note = "读取失败";
                parent.Refresh();
            }
            ShowError(ex);
        }
    }

    private void Pick(Row row, bool selected)
    {
        if (_selection == null || row.Generation != _generation || !row.CanPick || !_rows.Contains(row)) return;
        try
        {
            _selection.Set(row.Node.Relative, selected);
        }
        catch (Exception ex)
        {
            ShowError(ex);
            // 等到本次双向绑定写入结束后再恢复勾选状态。
            Dispatcher.InvokeAsync(RefreshSelection);
            return;
        }
        RefreshSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowError(Exception ex)
    {
        Error.Text = "无法读取或选择此项，请检查目录并重新扫描。";
        Error.ToolTip = ex.Message;
        Error.Visibility = Visibility.Visible;
    }

    private sealed class Row(TransferFileTree tree, TransferFileSelection selection, TransferFileNode node,
        int depth, int generation) : INotifyPropertyChanged
    {
        public TransferFileNode Node { get; } = node;
        public int Generation { get; } = generation;
        public int Depth { get; } = depth;
        public int Request { get; set; }
        public bool Expanded { get; set; }
        public string? Note { get; set; }
        public Thickness Indent => new(Math.Min(Depth, 8) * 14, 0, 0, 0);
        public string PickId => "FilePick:" + Node.Relative;
        public string ExpandId => "FileExpand:" + Node.Relative;
        public string ExpandLabel => (Expanded ? "收起 " : "展开 ") + Node.Name;
        public bool CanPick => selection.Independent || Node.Category != TransferData.Worlds || Node.Relative.Contains('\\');
        public string Hint => Node.Relative + (!CanPick ? "\n请展开后逐个选择存档。" :
            Node.IsDirectory && !Node.CanExpand ? "\n此目录需完整迁移。" : "");

        public bool? Picked
        {
            get => selection.State(Node.Relative);
            set { if (value is bool selected) tree.Pick(this, selected); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
