using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace GridDeck;

/// 👥 帳號組管理：每一組＝每一格要登哪個身分、左上角編號寫什麼。
/// 切到某一組時，格子的網址、自動點擊、排法都不變，只換帳號。
public class AccountSetsWindow : Window
{
    public class Row
    {
        public string CellId { get; set; } = "";
        public string CellName { get; set; } = "";
        public string Profile { get; set; } = "";
        public string Label { get; set; } = "";
    }

    public List<AccountSet> Result { get; private set; }

    readonly List<AccountSet> _sets;
    readonly List<CellConfig> _cells;
    readonly ComboBox _cmb;
    readonly DataGrid _grid;
    readonly ObservableCollection<Row> _rows = new();
    AccountSet _shown;

    public AccountSetsWindow(List<AccountSet> sets, List<CellConfig> cells, string select)
    {
        _sets = sets.Select(Copy).ToList();
        _cells = cells;
        Title = "👥 帳號組";
        Width = 720; Height = 480; MinWidth = 520; MinHeight = 320;
        FontFamily = new System.Windows.Media.FontFamily("Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var top = new WrapPanel { Margin = new Thickness(8, 8, 8, 0) };
        top.Children.Add(new TextBlock { Text = "組：", VerticalAlignment = VerticalAlignment.Center });
        _cmb = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
        _cmb.SelectionChanged += (_, _) => ShowSet(_cmb.SelectedItem as string);
        top.Children.Add(_cmb);
        top.Children.Add(Btn("＋ 新增一組", AddSet));
        top.Children.Add(Btn("改名", RenameSet));
        top.Children.Add(Btn("刪除這一組", DeleteSet));

        _grid = new DataGrid
        {
            ItemsSource = _rows, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(8),
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "格子", Binding = new Binding(nameof(Row.CellName)), IsReadOnly = true, Width = 160 });
        var existing = new List<string>();
        try
        {
            if (System.IO.Directory.Exists(ConfigStore.ProfilesDir))
                existing = System.IO.Directory.GetDirectories(ConfigStore.ProfilesDir).Select(System.IO.Path.GetFileName).OrderBy(x => x).ToList();
        }
        catch { }
        var col = new DataGridComboBoxColumn
        {
            Header = "身分（每個帳號一個；新名字＝第一次要登入）", ItemsSource = existing,
            TextBinding = new Binding(nameof(Row.Profile)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
        };
        var editStyle = new Style(typeof(ComboBox));
        editStyle.Setters.Add(new Setter(ComboBox.IsEditableProperty, true));
        col.EditingElementStyle = editStyle;
        _grid.Columns.Add(col);
        _grid.Columns.Add(new DataGridTextColumn { Header = "左上角編號", Binding = new Binding(nameof(Row.Label)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 120 });

        var hint = new TextBlock
        {
            Margin = new Thickness(10, 0, 10, 4), TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray,
            Text = "在主控列按「👥」選一組，四格會一起換成那一組的帳號（網址、自動點擊設定不變）。" +
                   "身分填一個新名字，那格第一次會是沒登入的，登入一次之後就會記住。點擊次數跟著帳號走，換回來會接著算。",
        };

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        var ok = Btn("存檔", Save); ok.IsDefault = true;
        bottom.Children.Add(ok);
        var cancel = Btn("取消", () => { DialogResult = false; }); cancel.IsCancel = true;
        bottom.Children.Add(cancel);

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom);
        DockPanel.SetDock(hint, Dock.Bottom); dock.Children.Add(hint);
        dock.Children.Add(_grid);
        Content = dock;

        RefreshCombo(select ?? _sets.FirstOrDefault()?.Name);
    }

    static AccountSet Copy(AccountSet a) => new()
    {
        Name = a.Name,
        Slots = (a.Slots ?? new()).Select(x => new AccountSlot { CellId = x.CellId, Profile = x.Profile, Label = x.Label }).ToList(),
    };

    static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 3, 10, 3) };
        b.Click += (_, _) => click();
        return b;
    }

    void RefreshCombo(string select)
    {
        _cmb.Items.Clear();
        foreach (var s in _sets) _cmb.Items.Add(s.Name);
        _cmb.SelectedItem = _sets.Any(s => s.Name == select) ? select : _sets.FirstOrDefault()?.Name;
        if (_cmb.SelectedItem == null) ShowSet(null);
    }

    void Commit()
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_shown == null) return;
        _shown.Slots = _rows.Select(r => new AccountSlot { CellId = r.CellId, Profile = (r.Profile ?? "").Trim(), Label = (r.Label ?? "").Trim() }).ToList();
    }

    void ShowSet(string name)
    {
        Commit();
        _rows.Clear();
        _shown = _sets.FirstOrDefault(s => s.Name == name);
        if (_shown == null) return;
        foreach (var c in _cells)
        {
            var slot = _shown.Slots.FirstOrDefault(x => string.Equals(x.CellId, c.Id, StringComparison.OrdinalIgnoreCase));
            _rows.Add(new Row
            {
                CellId = c.Id,
                CellName = string.IsNullOrWhiteSpace(c.Label) ? c.Name : $"{c.Name}（現在 {c.Label}）",
                Profile = slot?.Profile ?? "", Label = slot?.Label ?? "",
            });
        }
    }

    void AddSet()
    {
        Commit();
        int n = _sets.Count + 1;
        string name;
        do name = $"第{n++}組"; while (_sets.Any(s => s.Name == name));
        _sets.Add(new AccountSet { Name = name, Slots = _cells.Select(c => new AccountSlot { CellId = c.Id }).ToList() });
        _shown = null;
        RefreshCombo(name);
    }

    void RenameSet()
    {
        if (_shown == null) return;
        var name = Ask("新的名字：", _shown.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (_sets.Any(s => s != _shown && s.Name == name)) { MessageBox.Show(this, "已經有同名的組了。", "帳號組"); return; }
        Commit();
        _shown.Name = name;
        _shown = null;
        RefreshCombo(name);
    }

    void DeleteSet()
    {
        if (_shown == null) return;
        if (_sets.Count <= 1) { MessageBox.Show(this, "至少要留一組。", "帳號組"); return; }
        if (MessageBox.Show(this, $"刪除「{_shown.Name}」？（只刪這個清單，登入資料夾不會刪）", "帳號組", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _sets.Remove(_shown);
        _shown = null;
        _rows.Clear();
        RefreshCombo(_sets.FirstOrDefault()?.Name);
    }

    string Ask(string prompt, string value)
    {
        var w = new Window { Title = "帳號組", Width = 320, Height = 140, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, FontFamily = FontFamily };
        var tb = new TextBox { Text = value, Margin = new Thickness(0, 4, 0, 8) };
        var ok = new Button { Content = "確定", IsDefault = true, Width = 70, HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => w.DialogResult = true;
        var sp = new StackPanel { Margin = new Thickness(10) };
        sp.Children.Add(new TextBlock { Text = prompt }); sp.Children.Add(tb); sp.Children.Add(ok);
        w.Content = sp;
        w.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return w.ShowDialog() == true ? tb.Text : null;
    }

    void Save()
    {
        Commit();
        Result = _sets;
        DialogResult = true;
    }
}
