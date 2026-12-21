using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace GridDeck;

/// 設定畫面：格子清單（名稱、網址、組別、縮放、身分…）＋版面外觀。也可以直接開 config.json 手改。
public class SettingsWindow : Window
{
    public class Row
    {
        public CellConfig Source { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Groups { get; set; }
        public int ZoomPct { get; set; }
        public string Profile { get; set; }
        public bool Muted { get; set; }
        public bool AutoPause { get; set; }
        public double AutoRefresh { get; set; }
        public int Retry { get; set; }
        public string Popup { get; set; }
        public bool Enabled { get; set; }
        public bool Follow { get; set; }
        public int Throttle { get; set; }
        public string Label { get; set; }
    }

    static readonly string[] PopupModes = { "window", "external", "same", "block" };

    readonly MainWindow _main;
    readonly AppConfig _cfg;
    readonly ObservableCollection<Row> _rows = new();
    readonly DataGrid _grid;
    readonly TextBox _gap, _gapColor;
    readonly CheckBox _hw, _strip, _gpu, _lowMem, _keepRun;

    public SettingsWindow(MainWindow main, AppConfig cfg, string focusId)
    {
        _main = main; _cfg = cfg;
        Title = "GridDeck 設定";
        Width = 1400; Height = 560; MinWidth = 700; MinHeight = 360;
        FontFamily = new System.Windows.Media.FontFamily("Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var c in cfg.Cells) _rows.Add(ToRow(c));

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
        Text("ID", nameof(Row.Id), 90);
        Text("編號（浮在左上角）", nameof(Row.Label), 110);
        Text("名稱", nameof(Row.Name), 140);
        Text("網址", nameof(Row.Url), 260);
        Text("組別（逗號分隔）", nameof(Row.Groups), 110);
        Text("縮放 %", nameof(Row.ZoomPct), 60);
        Text("限速 KB/s（0＝不限）", nameof(Row.Throttle), 120);
        ProfileColumn();
        Check("啟用", nameof(Row.Enabled));
        Check("跟著換網址", nameof(Row.Follow));
        Check("靜音", nameof(Row.Muted));
        Check("自動暫停影片", nameof(Row.AutoPause));
        Text("自動重新整理（分）", nameof(Row.AutoRefresh), 90);
        Text("斷線重試（秒）", nameof(Row.Retry), 80);
        _grid.Columns.Add(new DataGridComboBoxColumn
        {
            Header = "彈出視窗",
            ItemsSource = PopupModes,
            SelectedItemBinding = new Binding(nameof(Row.Popup)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = 80,
        });

        var cellBtns = new WrapPanel { Margin = new Thickness(8, 0, 8, 0) };
        cellBtns.Children.Add(MkBtn("＋ 新增格子", AddRow));
        cellBtns.Children.Add(MkBtn("刪除選取", DeleteRow));
        cellBtns.Children.Add(MkBtn("上移", () => MoveRow(-1)));
        cellBtns.Children.Add(MkBtn("下移", () => MoveRow(1)));

        var look = new WrapPanel { Margin = new Thickness(8, 8, 8, 0) };
        look.Children.Add(MkLabel("格子間距 0–6 px："));
        _gap = new TextBox { Width = 40, Text = cfg.Layout.Gap.ToString(), VerticalContentAlignment = VerticalAlignment.Center };
        look.Children.Add(_gap);
        look.Children.Add(MkLabel("   間距顏色："));
        _gapColor = new TextBox { Width = 90, Text = cfg.Layout.GapColor, VerticalContentAlignment = VerticalAlignment.Center };
        look.Children.Add(_gapColor);
        _strip = new CheckBox { Content = "格子上緣顯示狀態色條（綠正常／黃載入／紅失敗）", IsChecked = cfg.Layout.StatusStrip, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        look.Children.Add(_strip);
        _hw = new CheckBox { Content = "硬體解碼影片（舊顯卡有問題再關；重開生效）", IsChecked = cfg.HardwareDecode, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        look.Children.Add(_hw);
        _gpu = new CheckBox { Content = "關閉顯示卡加速（畫面黑掉、卡死時勾；重開生效）", IsChecked = cfg.DisableGpu, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        look.Children.Add(_gpu);
        _lowMem = new CheckBox { Content = "省記憶體模式", IsChecked = cfg.LowMemory, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        look.Children.Add(_lowMem);
        _keepRun = new CheckBox { Content = "縮小時照常跑（縮到最小也不變慢；比較吃電；重開生效）", IsChecked = cfg.KeepRunning, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        look.Children.Add(_keepRun);

        var hint = new TextBlock
        {
            Margin = new Thickness(10, 6, 10, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = System.Windows.Media.Brushes.DimGray,
            Text = "彈出視窗：window＝小視窗（Google 登入用這個）、external＝外部 Edge、same＝在這格開、block＝擋掉。" +
                   "改「身分」或「自動暫停影片」，那一格會重新建立。PIN 和登入只存在各身分的資料夾裡，不會寫進設定檔。",
        };

        var bottom = new DockPanel { Margin = new Thickness(8), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(MkBtn("開啟 config.json", OpenConfigFile));
        left.Children.Add(MkBtn("重新讀取 config.json", () => { _main.ReloadFromFile(); Close(); }));
        left.Children.Add(MkBtn("開啟設定資料夾", () => Open(ConfigStore.Dir)));
        DockPanel.SetDock(left, Dock.Left);
        bottom.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(MkBtn("存檔並套用", SaveAndApply, true));
        right.Children.Add(MkBtn("取消", Close));
        DockPanel.SetDock(right, Dock.Right);
        bottom.Children.Add(right);

        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        DockPanel.SetDock(hint, Dock.Bottom); root.Children.Add(hint);
        DockPanel.SetDock(look, Dock.Bottom); root.Children.Add(look);
        DockPanel.SetDock(cellBtns, Dock.Bottom); root.Children.Add(cellBtns);
        root.Children.Add(_grid);
        Content = root;

        Loaded += (_, _) => SelectCell(focusId);
    }

    void Text(string header, string path, double width) =>
        _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus }, Width = width });

    /// 身分欄：可編輯的下拉，列出已經存在的身分（Profiles 資料夾），也可以直接打一個新的。同名＝共用登入。
    void ProfileColumn()
    {
        var existing = new List<string>();
        try
        {
            if (System.IO.Directory.Exists(ConfigStore.ProfilesDir))
                existing = System.IO.Directory.GetDirectories(ConfigStore.ProfilesDir)
                    .Select(System.IO.Path.GetFileName).OrderBy(x => x).ToList();
        }
        catch { }
        foreach (var r in _rows) if (!string.IsNullOrWhiteSpace(r.Profile) && !existing.Contains(r.Profile)) existing.Add(r.Profile);

        var col = new DataGridComboBoxColumn
        {
            Header = "身分（同名＝共用登入）",
            ItemsSource = existing,
            TextBinding = new Binding(nameof(Row.Profile)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = 160,
        };
        // 讓它可以直接打字新增一個身分
        var editStyle = new Style(typeof(ComboBox));
        editStyle.Setters.Add(new Setter(ComboBox.IsEditableProperty, true));
        col.EditingElementStyle = editStyle;
        _grid.Columns.Add(col);
    }

    void Check(string header, string path) =>
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = header, Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });

    static TextBlock MkLabel(string s) => new() { Text = s, VerticalAlignment = VerticalAlignment.Center };

    static Button MkBtn(string text, Action click, bool isDefault = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 3, 10, 3), IsDefault = isDefault };
        b.Click += (_, _) => click();
        return b;
    }

    public void SelectCell(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        var r = _rows.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (r == null) return;
        _grid.SelectedItem = r;
        _grid.ScrollIntoView(r);
    }

    static Row ToRow(CellConfig c) => new()
    {
        Source = c, Id = c.Id, Name = c.Name, Url = c.Url,
        Groups = string.Join(",", c.Group ?? new()),
        ZoomPct = (int)Math.Round(c.Zoom * 100), Profile = c.Profile,
        Muted = c.Muted, AutoPause = c.AutoPauseMedia, AutoRefresh = c.AutoRefreshMinutes,
        Retry = c.RetrySeconds, Popup = c.Popup, Enabled = c.Enabled, Follow = c.FollowPreset, Throttle = c.ThrottleKBps, Label = c.Label,
    };

    void AddRow()
    {
        int i = _rows.Count + 1;
        while (_rows.Any(r => string.Equals(r.Id, "cell" + i, StringComparison.OrdinalIgnoreCase))) i++;
        var r = ToRow(new CellConfig { Id = "cell" + i, Name = "新格子 " + i, Profile = "cell" + i });
        _rows.Add(r);
        _grid.SelectedItem = r;
        _grid.ScrollIntoView(r);
    }

    void DeleteRow()
    {
        if (_grid.SelectedItem is not Row r) return;
        if (MessageBox.Show(this, $"刪除「{r.Name}」？\n（它的登入資料夾會保留，之後用同一個身分名稱就能接回來）", "GridDeck", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            _rows.Remove(r);
    }

    void MoveRow(int d)
    {
        if (_grid.SelectedItem is not Row r) return;
        int i = _rows.IndexOf(r), j = i + d;
        if (j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        _grid.SelectedItem = r;
    }

    void SaveAndApply()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);

        // 深拷貝一份，改完再整份交給主視窗
        var n = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(_cfg, ConfigStore.Json), ConfigStore.Json);
        n.Cells = new List<CellConfig>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _rows)
        {
            var id = (r.Id ?? "").Trim();
            if (id.Length == 0 || !ids.Add(id))
            {
                MessageBox.Show(this, $"ID「{id}」空白或重複，每一格的 ID 要不一樣。", "GridDeck");
                return;
            }
            var c = r.Source?.Clone() ?? new CellConfig();
            c.Id = id;
            c.Name = (r.Name ?? "").Trim();
            c.Url = (r.Url ?? "").Trim();
            c.Group = (r.Groups ?? "").Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim()).ToList();
            c.Zoom = Math.Clamp(r.ZoomPct, 25, 500) / 100.0;
            c.Profile = string.IsNullOrWhiteSpace(r.Profile) ? id : r.Profile.Trim();
            c.Muted = r.Muted;
            c.AutoPauseMedia = r.AutoPause;
            c.AutoRefreshMinutes = Math.Max(0, r.AutoRefresh);
            c.RetrySeconds = Math.Max(0, r.Retry);
            c.Popup = PopupModes.Contains(r.Popup) ? r.Popup : "window";
            c.Enabled = r.Enabled;
            c.FollowPreset = r.Follow;
            c.ThrottleKBps = Math.Clamp(r.Throttle, 0, 100000);
            c.Label = (r.Label ?? "").Trim();
            n.Cells.Add(c);
        }
        // 順序：設定畫面裡的順序就是新的格子順序
        n.Layout.Order = n.Cells.Select(c => c.Id).ToList();
        if (int.TryParse(_gap.Text.Trim(), out var gap)) n.Layout.Gap = Math.Clamp(gap, 0, 6);
        n.Layout.GapColor = string.IsNullOrWhiteSpace(_gapColor.Text) ? "#3A3A3A" : _gapColor.Text.Trim();
        n.Layout.StatusStrip = _strip.IsChecked == true;
        n.HardwareDecode = _hw.IsChecked == true;
        n.DisableGpu = _gpu.IsChecked == true;
        n.LowMemory = _lowMem.IsChecked == true;
        n.KeepRunning = _keepRun.IsChecked == true;
        _main.ApplyConfig(n);
        Close();
    }

    void OpenConfigFile()
    {
        _main.SaveSoon();
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{ConfigStore.FilePath}\"") { UseShellExecute = true }); } catch { }
    }

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }
}

/// 小小的輸入框
public static class InputBox
{
    public static string Ask(Window owner, string title, string prompt, string value)
    {
        var w = new Window
        {
            Title = title, Width = 320, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft JhengHei UI"),
        };
        var tb = new TextBox { Text = value ?? "", Margin = new Thickness(0, 6, 0, 10) };
        var ok = new Button { Content = "確定", IsDefault = true, Width = 70, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Width = 70 };
        string result = null;
        ok.Click += (_, _) => { result = tb.Text; w.DialogResult = true; };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(ok); btns.Children.Add(cancel);
        var sp = new StackPanel { Margin = new Thickness(12) };
        sp.Children.Add(new TextBlock { Text = prompt });
        sp.Children.Add(tb);
        sp.Children.Add(btns);
        w.Content = sp;
        w.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return w.ShowDialog() == true ? result : null;
    }
}
