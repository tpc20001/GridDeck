using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace GridDeck;

/// 管理常用網址：每一列一個標題＋網址。手動新增、修改、刪除、排順序。
public class PresetsWindow : Window
{
    public class Row
    {
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
    }

    public List<UrlPreset> Result { get; private set; }

    readonly ObservableCollection<Row> _rows = new();
    readonly DataGrid _grid;
    readonly string _currentUrl;

    public PresetsWindow(List<UrlPreset> presets, string currentUrl)
    {
        _currentUrl = currentUrl ?? "";
        Title = "常用網址";
        Width = 760; Height = 460; MinWidth = 500; MinHeight = 300;
        FontFamily = new System.Windows.Media.FontFamily("Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var p in presets ?? new()) _rows.Add(new Row { Title = p.Title, Url = p.Url });

        _grid = new DataGrid
        {
            ItemsSource = _rows,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Margin = new Thickness(8),
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "標題（例如：湯姆熊）", Binding = new Binding(nameof(Row.Title)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 200 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "網址", Binding = new Binding(nameof(Row.Url)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        var tools = new WrapPanel { Margin = new Thickness(8, 8, 8, 0) };
        tools.Children.Add(Btn("＋ 新增", () => Add("", "")));
        tools.Children.Add(Btn("＋ 用目前這格的網址新增", () => Add("", _currentUrl)));
        tools.Children.Add(Btn("刪除這列", Delete));
        tools.Children.Add(Btn("上移", () => Move(-1)));
        tools.Children.Add(Btn("下移", () => Move(1)));

        var hint = new TextBlock
        {
            Margin = new Thickness(10, 4, 10, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = System.Windows.Media.Brushes.DimGray,
            Text = "在主控列「網址」選一組：有勾「跟著換網址」的格子會一起換過去（⚙ 設定裡每格可以取消勾選）。" +
                   "只想換一格：滑鼠移到那格最上面，按小工具列的 🔗。各格還是登著自己的帳號。",
        };

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        bottom.Children.Add(Btn("存檔", Save, true));
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(10, 3, 10, 3) };
        bottom.Children.Add(cancel);

        var root = new DockPanel();
        DockPanel.SetDock(tools, Dock.Top); root.Children.Add(tools);
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        root.Children.Add(_grid);
        Content = root;

        Loaded += (_, _) => { if (_rows.Count == 0) Add("", _currentUrl); };
    }

    static Button Btn(string text, Action click, bool isDefault = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 3, 10, 3), IsDefault = isDefault };
        b.Click += (_, _) => click();
        return b;
    }

    void Add(string title, string url)
    {
        var r = new Row { Title = title, Url = url ?? "" };
        _rows.Add(r);
        _grid.SelectedItem = r;
        _grid.ScrollIntoView(r);
        _grid.CurrentCell = new DataGridCellInfo(r, _grid.Columns[0]);
        _grid.Focus();
        _grid.BeginEdit();
    }

    void Delete()
    {
        if (_grid.SelectedItem is not Row r) return;
        var name = string.IsNullOrWhiteSpace(r.Title) ? r.Url : r.Title;
        if (MessageBox.Show(this, $"刪除「{name}」？", "GridDeck", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            _rows.Remove(r);
    }

    void Move(int d)
    {
        if (_grid.SelectedItem is not Row r) return;
        int i = _rows.IndexOf(r), j = i + d;
        if (j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        _grid.SelectedItem = r;
    }

    void Save()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var list = new List<UrlPreset>();
        foreach (var r in _rows)
        {
            var url = (r.Url ?? "").Trim();
            if (url.Length == 0) continue;   // 沒網址的列直接略過
            if (!url.Contains("://")) url = "https://" + url;
            var title = (r.Title ?? "").Trim();
            if (title.Length == 0) title = url;
            list.Add(new UrlPreset { Title = title, Url = url });
        }
        var dup = list.GroupBy(p => p.Title).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) { MessageBox.Show(this, $"標題「{dup.Key}」重複了，請改成不一樣的。", "GridDeck"); return; }
        Result = list;
        DialogResult = true;
    }
}
