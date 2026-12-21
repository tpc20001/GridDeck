using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GridDeck;

public partial class MainWindow : Window
{
    public AppConfig Cfg { get; private set; }
    readonly Dictionary<string, Cell> _cells = new(StringComparer.OrdinalIgnoreCase);
    readonly List<GridSplitter> _splitters = new();
    readonly DispatcherTimer _saveTimer, _hoverTimer;
    readonly Popup _barPopup;
    IntPtr _hwnd;
    bool _uiLoading, _fullscreen, _runtimeWarned;
    WindowState _preFullState;
    WindowStyle _preFullStyle;
    SettingsWindow _settings;

    public MainWindow()
    {
        InitializeComponent();
        Cfg = ConfigStore.Load();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); ConfigStore.Save(Cfg); };

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hoverTimer.Tick += (_, _) => HoverTick();

        _barPopup = new Popup { PlacementTarget = RootDock, Placement = PlacementMode.Relative, StaysOpen = true, AllowsTransparency = false };
        Bar.MouseLeave += (_, _) => Dispatcher.InvokeAsync(MaybeCloseBarPopup, DispatcherPriority.Background);

        RestoreWindowBounds();
        ApplyTheme();
        SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == UserPreferenceCategory.General) Dispatcher.InvokeAsync(ApplyTheme); };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        };
        LblVersion.Text = "V" + Updater.Current.ToString(3);
        LocationChanged += (_, _) => RepositionAllMarkers();
        SizeChanged += (_, _) => RepositionAllMarkers();
        Loaded += (_, _) =>
        {
            BuildCells();
            LoadGroupView();   // 這一組上次記得的排法、行列
            SelectLayoutCombo();
            RefreshCombos();
            ApplyLayout();
            if (Cfg.Layout.BarCollapsed) CollapseBar(true);
            _hoverTimer.Start();
            StartUpdateChecks();
            RefreshDealLabel();
        };
        Closing += (_, _) => OnClosingSave();
        LocationChanged += (_, _) => HideAllBars();
        StateChanged += (_, _) =>
        {
            Log.Write($"視窗狀態：{WindowState}");
            bool fromMin = _prevState == WindowState.Minimized;
            _prevState = WindowState;
            HideAllBars();
            BeginWindowTransition(fromMin);
        };
        Deactivated += (_, _) => { foreach (var c in _cells.Values) c.HideBarSoon(); };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // ======================================================= 格子
    void BuildCells()
    {
        var want = Cfg.Cells.Where(c => c.Enabled).ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var id in _cells.Keys.ToList())
        {
            if (!want.ContainsKey(id)) RemoveCell(id);
        }
        foreach (var cfg in want.Values)
        {
            if (_cells.TryGetValue(cfg.Id, out var existing)) { existing.Update(cfg); continue; }
            var cell = new Cell(this, cfg);
            _cells[cfg.Id] = cell;
            Host.Children.Add(cell.Root);
            _ = cell.InitAsync(Cfg);
        }
    }

    void RemoveCell(string id)
    {
        if (!_cells.TryGetValue(id, out var cell)) return;
        Host.Children.Remove(cell.Root);
        cell.Dispose();
        _cells.Remove(id);
    }

    /// 目前這一組要顯示的格子（照順序）
    List<Cell> VisibleCells()
    {
        var order = Cfg.Layout.Order;
        order.RemoveAll(id => !Cfg.Cells.Any(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        foreach (var c in Cfg.Cells)
            if (!order.Contains(c.Id, StringComparer.OrdinalIgnoreCase)) order.Add(c.Id);

        var g = Cfg.ActiveGroup ?? "all";
        return order
            .Select(id => _cells.TryGetValue(id, out var c) ? c : null)
            .Where(c => c != null && (g == "all" || (c.Cfg.Group?.Contains(g, StringComparer.OrdinalIgnoreCase) ?? false)))
            .ToList();
    }

    public void ApplyLayout()
    {
        HideAllBars();
        foreach (var s in _splitters) Host.Children.Remove(s);
        _splitters.Clear();
        Host.RowDefinitions.Clear();
        Host.ColumnDefinitions.Clear();

        var visible = VisibleCells();
        foreach (var c in _cells.Values) if (!visible.Contains(c)) c.SetHidden(true);

        var L = Cfg.Layout;
        var mode = L.Mode ?? "columns";
        if (mode == "single")
        {
            var keep = visible.FirstOrDefault(c => c.Id.Equals(L.SingleId, StringComparison.OrdinalIgnoreCase)) ?? visible.FirstOrDefault();
            foreach (var c in visible) if (c != keep) c.SetHidden(true);
            visible = keep == null ? new List<Cell>() : new List<Cell> { keep };
            if (keep != null) L.SingleId = keep.Id;
        }

        int n = visible.Count;
        if (n == 0) { UpdateCellLabels(); return; }

        int cols, rows;
        List<double> colRatios, rowRatios;
        switch (mode)
        {
            case "rows":
                cols = 1; rows = n;
                colRatios = new() { 1 }; rowRatios = Ratios(L.Heights, n); L.Heights = rowRatios; break;
            case "grid":
                if (L.Cols > 0) { cols = L.Cols; rows = L.Rows > 0 ? L.Rows : (int)Math.Ceiling(n / (double)cols); }
                else { cols = (int)Math.Ceiling(Math.Sqrt(n)); rows = (int)Math.Ceiling(n / (double)cols); }
                if (cols < 1) cols = 1;
                if (cols * rows < n) rows = (int)Math.Ceiling(n / (double)cols);  // 放不下就多開幾列
                colRatios = Ratios(L.GridCols, cols); rowRatios = Ratios(L.GridRows, rows);
                L.GridCols = colRatios; L.GridRows = rowRatios; break;
            case "single":
                cols = 1; rows = 1; colRatios = new() { 1 }; rowRatios = new() { 1 }; break;
            default:
                cols = n; rows = 1;
                colRatios = Ratios(L.Widths, n); L.Widths = colRatios; rowRatios = new() { 1 }; break;
        }

        int gap = Math.Clamp(L.Gap, 0, 6);
        for (int i = 0; i < cols; i++)
        {
            Host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(colRatios[i], GridUnitType.Star), MinWidth = 60 });
            if (i < cols - 1) Host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
        }
        for (int i = 0; i < rows; i++)
        {
            Host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowRatios[i], GridUnitType.Star), MinHeight = 60 });
            if (i < rows - 1) Host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
        }

        for (int i = 0; i < n; i++)
        {
            var c = visible[i];
            Grid.SetColumn(c.Root, (i % cols) * 2);
            Grid.SetRow(c.Root, (i / cols) * 2);
            c.SetHidden(false);
        }

        var gapBrush = ParseBrush(L.GapColor, Color.FromRgb(0x3A, 0x3A, 0x3A));
        if (gap > 0)
        {
            for (int i = 0; i < cols - 1; i++) AddSplitter(true, i * 2 + 1, Host.RowDefinitions.Count, gap, gapBrush);
            for (int i = 0; i < rows - 1; i++) AddSplitter(false, i * 2 + 1, Host.ColumnDefinitions.Count, gap, gapBrush);
        }
        UpdateCellLabels();
    }

    void AddSplitter(bool vertical, int index, int span, int gap, Brush brush)
    {
        var s = new GridSplitter
        {
            Background = brush,
            ShowsPreview = false,
            Focusable = false,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        if (vertical)
        {
            s.ResizeDirection = GridResizeDirection.Columns; s.Width = gap; s.Cursor = Cursors.SizeWE;
            Grid.SetColumn(s, index); Grid.SetRow(s, 0); Grid.SetRowSpan(s, Math.Max(1, span));
        }
        else
        {
            s.ResizeDirection = GridResizeDirection.Rows; s.Height = gap; s.Cursor = Cursors.SizeNS;
            Grid.SetRow(s, index); Grid.SetColumn(s, 0); Grid.SetColumnSpan(s, Math.Max(1, span));
        }
        s.DragCompleted += (_, _) => SaveRatios();
        Panel.SetZIndex(s, 10);
        _splitters.Add(s);
        Host.Children.Add(s);
    }

    static List<double> Ratios(List<double> saved, int n)
    {
        var r = new List<double>();
        for (int i = 0; i < n; i++) r.Add(saved != null && i < saved.Count && saved[i] > 0.01 ? saved[i] : 1.0);
        return r;
    }

    static List<double> Normalize(IEnumerable<double> px)
    {
        var l = px.ToList();
        var avg = l.Count == 0 ? 1 : l.Average();
        if (avg <= 0) avg = 1;
        return l.Select(v => Math.Round(v / avg, 3)).ToList();
    }

    void SaveRatios()
    {
        var L = Cfg.Layout;
        var cw = Host.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(d => d.ActualWidth);
        var rh = Host.RowDefinitions.Where((_, i) => i % 2 == 0).Select(d => d.ActualHeight);
        switch (L.Mode)
        {
            case "rows": L.Heights = Normalize(rh); break;
            case "grid": L.GridCols = Normalize(cw); L.GridRows = Normalize(rh); break;
            case "single": break;
            default: L.Widths = Normalize(cw); break;
        }
        SaveSoon();
    }

    public void SwapCells(Cell a, Cell b)
    {
        var order = Cfg.Layout.Order;
        int ia = order.FindIndex(x => x.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
        int ib = order.FindIndex(x => x.Equals(b.Id, StringComparison.OrdinalIgnoreCase));
        if (ia < 0 || ib < 0) return;
        (order[ia], order[ib]) = (order[ib], order[ia]);
        ApplyLayout();
        SaveSoon();
    }

    public void ToggleSingle(Cell c)
    {
        var L = Cfg.Layout;
        if (L.Mode == "single") L.Mode = string.IsNullOrEmpty(L.PrevMode) || L.PrevMode == "single" ? "columns" : L.PrevMode;
        else { L.PrevMode = L.Mode; L.Mode = "single"; L.SingleId = c.Id; }
        SaveGroupView();
        SelectLayoutCombo();
        RefreshGridCombo();
        ApplyLayout();
        SaveSoon();
    }

    void UpdateCellLabels() { foreach (var c in _cells.Values) c.UpdateLabels(); }

    public void SaveSoon() { _saveTimer.Stop(); _saveTimer.Start(); }

    // ======================================================= 浮出工具列（每 120ms 看一下滑鼠在哪格的最上面）
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);

    void HoverTick()
    {
        // 左上角編號：視窗縮小時全部藏起來；滑鼠在編號上就藏那一個
        bool showLabels = _hwnd != IntPtr.Zero && WindowState != WindowState.Minimized && IsVisible;
        Point? cur = GetCursorPos(out var cp) ? new Point(cp.X, cp.Y) : null;
        foreach (var c in _cells.Values) { c.UpdateLabelOverlay(cur, showLabels); c.UpdateCountOverlay(showLabels); }
        if (_hwnd == IntPtr.Zero || WindowState == WindowState.Minimized) return;
        Cell target = _cells.Values.FirstOrDefault(c => c.BarHot);
        if (target == null && GetCursorPos(out var p))
        {
            var root = GetAncestor(WindowFromPoint(p), 2 /*GA_ROOT*/);
            if (root == _hwnd)
            {
                foreach (var c in _cells.Values)
                {
                    if (!c.IsVisibleCell) continue;
                    Rect r;
                    try { r = c.ScreenRect(); } catch { continue; }
                    if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Top + c.HoverZonePx()) { target = c; break; }
                }
            }
        }
        foreach (var c in _cells.Values) if (c != target) c.HideBarSoon();
        target?.ShowBar();
    }

    /// 拖曳換位置時：滑鼠放開的地方是哪一格
    public Cell CellAtCursor()
    {
        if (!GetCursorPos(out var p)) return null;
        foreach (var c in _cells.Values)
        {
            if (!c.IsVisibleCell) continue;
            try
            {
                var r = c.ScreenRect();
                if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return c;
            }
            catch { }
        }
        return null;
    }

    void HideAllBars() { foreach (var c in _cells.Values) c.HideBar(); }

    // ======================================================= 主控列
    void RefreshCombos()
    {
        _uiLoading = true;
        SelectLayoutCombo();
        CmbGroup.Items.Clear();
        CmbGroup.Items.Add(new ComboBoxItem { Content = "全部", Tag = "all" });
        foreach (var g in Cfg.Cells.SelectMany(c => c.Group ?? new()).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase))
            CmbGroup.Items.Add(new ComboBoxItem { Content = g + " 組", Tag = g });
        CmbGroup.SelectedItem = CmbGroup.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, Cfg.ActiveGroup, StringComparison.OrdinalIgnoreCase)) ?? CmbGroup.Items[0];
        _uiLoading = false;
        RefreshGridCombo();
        RefreshUrlCombo();
        RefreshAcctLabel();
    }

    void SelectLayoutCombo()
    {
        var was = _uiLoading; _uiLoading = true;
        CmbLayout.SelectedItem = CmbLayout.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Cfg.Layout.Mode) ?? CmbLayout.Items[1];
        _uiLoading = was;
    }

    /// 「行 × 列」選單：只列得下的組合（欄×列 ≥ 目前格數），加「自動」。只在田字形時有作用。
    void RefreshGridCombo()
    {
        _uiLoading = true;
        CmbGrid.Items.Clear();
        CmbGrid.Items.Add(new ComboBoxItem { Content = "自動", Tag = "0x0" });
        int n = Math.Max(1, VisibleCells().Count);
        var seen = new HashSet<string>();
        for (int c = 1; c <= n; c++)
        {
            int r = (int)Math.Ceiling(n / (double)c);
            var tag = $"{c}x{r}";
            if (!seen.Add(tag)) continue;
            CmbGrid.Items.Add(new ComboBoxItem { Content = $"{c} 欄 × {r} 列", Tag = tag });
        }
        bool enabled = Cfg.Layout.Mode == "grid";
        CmbGrid.IsEnabled = enabled;
        CmbGrid.Opacity = enabled ? 1 : 0.5;
        var cur = Cfg.Layout.Cols > 0 ? $"{Cfg.Layout.Cols}x{(Cfg.Layout.Rows > 0 ? Cfg.Layout.Rows : (int)Math.Ceiling(n / (double)Cfg.Layout.Cols))}" : "0x0";
        CmbGrid.SelectedItem = CmbGrid.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == cur) ?? CmbGrid.Items[0];
        _uiLoading = false;
    }

    void CmbGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiLoading || CmbGrid.SelectedItem is not ComboBoxItem it) return;
        var parts = ((string)it.Tag).Split('x');
        Cfg.Layout.Cols = int.Parse(parts[0]);
        Cfg.Layout.Rows = int.Parse(parts[1]);
        if (Cfg.Layout.Mode != "grid") { Cfg.Layout.Mode = "grid"; SelectLayoutCombo(); }
        SaveGroupView();
        ApplyLayout();
        SaveSoon();
    }

    void CmbLayout_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiLoading || CmbLayout.SelectedItem is not ComboBoxItem it) return;
        var mode = (string)it.Tag;
        if (mode == Cfg.Layout.Mode) return;
        if (mode == "single") Cfg.Layout.PrevMode = Cfg.Layout.Mode;
        Cfg.Layout.Mode = mode;
        SaveGroupView();
        ApplyLayout();
        RefreshGridCombo();
        SaveSoon();
    }

    void CmbGroup_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiLoading || CmbGroup.SelectedItem is not ComboBoxItem it) return;
        Cfg.ActiveGroup = (string)it.Tag;
        LoadGroupView();   // 這一組記得的排法、行列
        SelectLayoutCombo();
        ApplyLayout();
        RefreshGridCombo();
        SaveSoon();
    }

    // 每一組各自記住排法與行列
    void SaveGroupView()
    {
        var g = Cfg.ActiveGroup ?? "all";
        Cfg.GroupViews[g] = new GroupView { Mode = Cfg.Layout.Mode, Cols = Cfg.Layout.Cols, Rows = Cfg.Layout.Rows };
    }

    void LoadGroupView()
    {
        var g = Cfg.ActiveGroup ?? "all";
        if (Cfg.GroupViews.TryGetValue(g, out var v) && v != null)
        {
            if (!string.IsNullOrWhiteSpace(v.Mode)) Cfg.Layout.Mode = v.Mode;
            Cfg.Layout.Cols = v.Cols;
            Cfg.Layout.Rows = v.Rows;
        }
    }

    // ======================================================= 網址下拉（常用網址）
    const string ManageTag = "__manage__";

    static FrameworkElement PresetView(UrlPreset p)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(p.Title) ? "（沒有標題）" : p.Title, FontWeight = FontWeights.SemiBold });
        sp.Children.Add(new TextBlock { Text = "  " + p.Url, Foreground = Brushes.Gray, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    public void RefreshUrlCombo()
    {
        var was = _uiLoading; _uiLoading = true;
        CmbUrl.Items.Clear();
        foreach (var p in Cfg.UrlPresets)
            CmbUrl.Items.Add(new ComboBoxItem { Content = PresetView(p), Tag = p, ToolTip = p.Url });
        CmbUrl.Items.Add(new ComboBoxItem { Content = "＋ 新增／管理網址…", Tag = ManageTag, Foreground = Brushes.SteelBlue });
        CmbUrl.SelectedItem = CmbUrl.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag is UrlPreset p && p.Title == Cfg.ActivePreset);
        _uiLoading = was;
    }

    void CmbUrl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiLoading || CmbUrl.SelectedItem is not ComboBoxItem it) return;
        if (it.Tag as string == ManageTag) { OpenPresets(); RefreshUrlCombo(); return; }
        if (it.Tag is not UrlPreset p) return;
        int n = 0;
        foreach (var c in VisibleCells().Where(c => c.Cfg.FollowPreset)) { ApplyUrl(c, p.Url); n++; }
        Cfg.ActivePreset = p.Title;
        Log.Write($"網址下拉：{n} 格換成「{p.Title}」");
        SaveSoon();
    }

    /// 只換一格（格子上方小工具列的網址選單用）
    public void ApplyUrl(Cell c, string url)
    {
        if (c == null || string.IsNullOrWhiteSpace(url)) return;
        c.Cfg.Url = url.Trim();
        var cc = Cfg.Cells.FirstOrDefault(x => x.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase));
        if (cc != null) cc.Url = c.Cfg.Url;
        c.NavigateTo(c.Cfg.Url);
        SaveSoon();
    }

    public void OpenPresets(Cell from = null)
    {
        HideAllBars();
        var w = new PresetsWindow(Cfg.UrlPresets, from?.CurrentUrl ?? VisibleCells().FirstOrDefault()?.CurrentUrl) { Owner = this };
        if (w.ShowDialog() == true)
        {
            Cfg.UrlPresets = w.Result;
            ConfigStore.Save(Cfg);
        }
        RefreshUrlCombo();
    }

    // ======================================================= 👥 帳號組（手動切換一批帳號）
    readonly Dictionary<string, int> _countsByProfile = new(StringComparer.OrdinalIgnoreCase);

    void RefreshAcctLabel()
    {
        var name = Cfg.AccountSets.Any(a => a.Name == Cfg.ActiveAccountSet) ? Cfg.ActiveAccountSet : "帳號組";
        BtnAcct.Content = $"👥 {name} ▾";
    }

    List<CellConfig> AcctCells() => Cfg.Cells.Where(c => c.Enabled).ToList();

    /// 第一次用：把現在這幾格的帳號存成「第一組」
    void EnsureAccountSets()
    {
        if (Cfg.AccountSets.Count == 0)
            Cfg.AccountSets.Add(new AccountSet { Name = "第一組", Slots = new() });
        if (!Cfg.AccountSets.Any(a => a.Name == Cfg.ActiveAccountSet))
        {
            Cfg.ActiveAccountSet = Cfg.AccountSets[0].Name;
            SnapshotActiveSet();
        }
    }

    /// 目前畫面上的帳號（身分＋編號）寫回目前這一組；順便記下每個帳號的點擊次數
    void SnapshotActiveSet()
    {
        var set = Cfg.AccountSets.FirstOrDefault(a => a.Name == Cfg.ActiveAccountSet);
        foreach (var c in AcctCells())
        {
            if (_cells.TryGetValue(c.Id, out var cell)) _countsByProfile[c.Profile] = cell.ClickCount;
            if (set == null) continue;
            var slot = set.Slots.FirstOrDefault(x => string.Equals(x.CellId, c.Id, StringComparison.OrdinalIgnoreCase));
            if (slot == null) set.Slots.Add(slot = new AccountSlot { CellId = c.Id });
            slot.Profile = c.Profile; slot.Label = c.Label;
        }
    }

    void BtnAcct_Click(object sender, RoutedEventArgs e)
    {
        EnsureAccountSets();
        var menu = new ContextMenu { PlacementTarget = BtnAcct, Placement = PlacementMode.Bottom };
        foreach (var a in Cfg.AccountSets)
        {
            var name = a.Name;
            var labels = string.Join("、", a.Slots.Select(x => string.IsNullOrWhiteSpace(x.Label) ? x.Profile : x.Label).Where(x => !string.IsNullOrWhiteSpace(x)));
            var mi = new MenuItem { Header = labels.Length > 0 ? $"{name}（{labels}）" : name, IsCheckable = true, IsChecked = name == Cfg.ActiveAccountSet };
            mi.Click += (_, _) => SwitchAccountSet(name);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "✎ 管理帳號組（新增一組、填每格的帳號）…" };
        manage.Click += (_, _) => OpenAccountSets();
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }

    bool StopClickingFirst()
    {
        if (!AnyClicking) return true;
        if (MessageBox.Show(this, "自動點擊還在跑。要先全部停止，再換帳號嗎？", "帳號組", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return false;
        foreach (var c in _cells.Values) c.Clicker?.Stop();
        ClickDealer.End();
        return true;
    }

    void SwitchAccountSet(string name)
    {
        RefreshAcctLabel();
        if (name == Cfg.ActiveAccountSet) return;
        var target = Cfg.AccountSets.FirstOrDefault(a => a.Name == name);
        if (target == null) return;
        var missing = AcctCells().Where(c => string.IsNullOrWhiteSpace(target.Slots.FirstOrDefault(x => string.Equals(x.CellId, c.Id, StringComparison.OrdinalIgnoreCase))?.Profile)).ToList();
        if (missing.Count > 0)
        {
            MessageBox.Show(this, $"「{name}」還有 {missing.Count} 格沒填帳號（身分）。先到「管理帳號組」填好。", "帳號組");
            OpenAccountSets(name);
            return;
        }
        if (!StopClickingFirst()) return;
        SnapshotActiveSet();
        Cfg.ActiveAccountSet = name;
        ApplyAccountSet(target);
        Log.Write($"帳號組切換到「{name}」");
    }

    /// 把這一組的身分＋編號套到格子上（身分變了的格子會用新身分重建，網址、自動點擊設定不變）
    void ApplyAccountSet(AccountSet set)
    {
        var n = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(Cfg, ConfigStore.Json), ConfigStore.Json);
        foreach (var c in n.Cells.Where(c => c.Enabled))
        {
            var slot = set.Slots.FirstOrDefault(x => string.Equals(x.CellId, c.Id, StringComparison.OrdinalIgnoreCase));
            if (slot == null || string.IsNullOrWhiteSpace(slot.Profile)) continue;
            c.Profile = slot.Profile;
            c.Label = slot.Label ?? "";
        }
        ApplyConfig(n);
        foreach (var c in AcctCells())
            if (_cells.TryGetValue(c.Id, out var cell))
                cell.SetCount(_countsByProfile.TryGetValue(c.Profile, out var k) ? k : 0);
        RefreshAcctLabel();
    }

    void OpenAccountSets(string select = null)
    {
        HideAllBars();
        EnsureAccountSets();
        SnapshotActiveSet();
        var w = new AccountSetsWindow(Cfg.AccountSets, AcctCells(), select ?? Cfg.ActiveAccountSet) { Owner = this };
        if (w.ShowDialog() != true) { RefreshAcctLabel(); return; }
        Cfg.AccountSets = w.Result;
        if (!Cfg.AccountSets.Any(a => a.Name == Cfg.ActiveAccountSet)) Cfg.ActiveAccountSet = Cfg.AccountSets.FirstOrDefault()?.Name ?? "";
        var active = Cfg.AccountSets.FirstOrDefault(a => a.Name == Cfg.ActiveAccountSet);
        bool changed = active != null && AcctCells().Any(c =>
        {
            var slot = active.Slots.FirstOrDefault(x => string.Equals(x.CellId, c.Id, StringComparison.OrdinalIgnoreCase));
            return slot != null && !string.IsNullOrWhiteSpace(slot.Profile) && (slot.Profile != c.Profile || (slot.Label ?? "") != (c.Label ?? ""));
        });
        if (changed && StopClickingFirst()) ApplyAccountSet(active);
        else { ConfigStore.Save(Cfg); RefreshAcctLabel(); }
    }

    // ======================================================= 🖱 自動點擊
    readonly Dictionary<string, ClickerWindow> _clickerWins = new(StringComparer.OrdinalIgnoreCase);

    public void OpenClicker(Cell c)
    {
        HideAllBars();
        if (_clickerWins.TryGetValue(c.Id, out var w) && w.IsLoaded) { w.Activate(); return; }
        w = new ClickerWindow(this, c) { Owner = this };
        _clickerWins[c.Id] = w;
        w.Closed += (_, _) => _clickerWins.Remove(c.Id);
        w.Show();
    }

    bool AnyClicking => _cells.Values.Any(c => c.Clicker?.Running == true);

    ClickDealer.Kind TurnKind => Cfg.TurnMode == "turn" ? ClickDealer.Kind.Turn : ClickDealer.Kind.Deal;

    /// 按了才開始（跑的時候再按＝停止）
    void BtnDealAll_Click(object sender, RoutedEventArgs e)
    {
        if (AnyClicking) { foreach (var c in _cells.Values) c.Clicker?.Stop(); ClickDealer.End(); return; }
        StartTurns(TurnKind);
    }

    /// ▾ 只是選模式，不會開始
    void BtnDealMode_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnDealMode, Placement = PlacementMode.Bottom };
        var deal = new MenuItem { Header = "🃏 發牌：一下一下輪流（四格數字一起往上加）", IsCheckable = true, IsChecked = TurnKind == ClickDealer.Kind.Deal };
        deal.Click += (_, _) => { Cfg.TurnMode = "deal"; RefreshDealLabel(); SaveSoon(); };
        var turn = new MenuItem { Header = "🔁 一格一輪：第一格跑完一輪，換下一格", IsCheckable = true, IsChecked = TurnKind == ClickDealer.Kind.Turn };
        turn.Click += (_, _) => { Cfg.TurnMode = "turn"; RefreshDealLabel(); SaveSoon(); };
        menu.Items.Add(deal); menu.Items.Add(turn);
        menu.IsOpen = true;
    }

    void RefreshDealLabel()
    {
        bool any = AnyClicking;
        BtnDealAll.Content = !any
            ? (TurnKind == ClickDealer.Kind.Deal ? "▶ 開始發牌" : "▶ 開始一格一輪")
            : ClickDealer.On ? (ClickDealer.Mode == ClickDealer.Kind.Deal ? "■ 停止發牌" : "■ 停止一格一輪") : "■ 全部停止";
        BtnDealMode.IsEnabled = !any;   // 跑的時候不能換模式
    }

    void StartTurns(ClickDealer.Kind kind)
    {
        var list = VisibleCells().Where(c => c.Cfg.Clicker?.Steps?.Any(s => s.Enabled) == true && c.Ready).ToList();
        if (list.Count == 0) { MessageBox.Show(this, "還沒有格子設定自動點擊。\n滑鼠移到格子最上面，按小工具列的 🖱 新增步驟。", "GridDeck 自動點擊"); return; }
        ClickDealer.Begin(list.Select(c => c.Clicker), kind);   // 照格子順序排成一圈
        Log.Write($"輪流點擊開始（{kind}）：{list.Count} 格");
        foreach (var c in list) c.Clicker.Start();
    }

    void BtnClickAll_Click(object sender, RoutedEventArgs e)
    {
        if (AnyClicking) { foreach (var c in _cells.Values) c.Clicker?.Stop(); ClickDealer.End(); return; }
        int n = 0;
        foreach (var c in VisibleCells())
            if (c.Cfg.Clicker?.Steps?.Any(s => s.Enabled) == true && c.Ready) { c.Clicker.Start(); n++; }
        if (n == 0) MessageBox.Show(this, "還沒有格子設定自動點擊。\n滑鼠移到格子最上面，按小工具列的 🖱 新增步驟。", "GridDeck 自動點擊");
    }

    /// 某格開始／停止時：更新按鈕文字、Ctrl+G 熱鍵
    public void OnClickerChanged()
    {
        bool any = AnyClicking;
        if (!any && ClickRunner.Intervening) ClickRunner.Intervening = false;
        BtnClickAll.Content = !any ? "🖱 全部開始點擊" : ClickRunner.Intervening ? "✋ 介入中（Ctrl+G 繼續）" : "■ 全部停止點擊（Ctrl+G 介入）";
        RefreshDealLabel();
        UpdateHotkey(any);
        foreach (var w in _clickerWins.Values) w.RefreshState();
    }

    /// Ctrl+G：介入（暫停全部點擊、你的滑鼠可以操作）／繼續（恢復點擊、格子重新鎖住）
    public void ToggleIntervene()
    {
        if (!AnyClicking) return;
        ClickRunner.Intervening = !ClickRunner.Intervening;
        foreach (var c in _cells.Values.Where(c => c.Clicker?.Running == true))
            c.SetInputLocked(!ClickRunner.Intervening);
        Log.Write(ClickRunner.Intervening ? "Ctrl+G 介入：自動點擊暫停" : "Ctrl+G 繼續：自動點擊恢復");
        OnClickerChanged();
    }

    // 全域熱鍵：網頁裡有焦點、或 GridDeck 在背景時也收得到 Ctrl+G（只在有格子在點的時候註冊）
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    const int HotkeyId = 0x6744;
    bool _hotkeyOn;

    void UpdateHotkey(bool want)
    {
        if (_hwnd == IntPtr.Zero || want == _hotkeyOn) return;
        if (want) _hotkeyOn = RegisterHotKey(_hwnd, HotkeyId, 0x0002 /*CTRL*/ | 0x4000 /*NOREPEAT*/, 0x47 /*G*/);
        else { UnregisterHotKey(_hwnd, HotkeyId); _hotkeyOn = false; }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 /*WM_HOTKEY*/ && wParam.ToInt32() == HotkeyId) { ToggleIntervene(); handled = true; }
        return IntPtr.Zero;
    }

    void RepositionAllMarkers()
    {
        foreach (var c in _cells.Values) c.RepositionLabel();
        foreach (var c in _cells.Values) if (c.Clicker?.MarkersShown == true) c.Clicker.RepositionMarkers();
    }

    public IEnumerable<Cell> OtherCells(Cell c) => _cells.Values.Where(x => x != c);

    void BtnAddCell_Click(object sender, RoutedEventArgs e)
    {
        HideAllBars();
        var dlg = new AddCellWindow(this, Cfg) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result == null) return;
        var c = dlg.Result;
        Cfg.Cells.Add(c);
        ConfigStore.Normalize(Cfg);
        if (!Cfg.Layout.Order.Contains(c.Id, StringComparer.OrdinalIgnoreCase)) Cfg.Layout.Order.Add(c.Id);
        // 新格子若屬於某組而目前在別組，切到它看得到的組
        var g = Cfg.ActiveGroup ?? "all";
        if (g != "all" && !(c.Group?.Contains(g, StringComparer.OrdinalIgnoreCase) ?? false) && (c.Group?.Count ?? 0) > 0)
            Cfg.ActiveGroup = c.Group[0];
        BuildCells();
        RefreshCombos();
        ApplyLayout();
        ConfigStore.Save(Cfg);
    }

    void BtnVault_Click(object sender, RoutedEventArgs e)
    {
        HideAllBars();
        if (_vault != null && _vault.IsLoaded) { _vault.Activate(); return; }
        _vault = new VaultWindow(this) { Owner = this };
        _vault.Show();
    }

    VaultWindow _vault;

    /// 讓帳密管理的「跳轉」用：把某一格導到指定網址（找不到指定格就用第一個看得到的格）
    public bool NavigateCell(string cellId, string url)
    {
        Cell cell = null;
        if (!string.IsNullOrWhiteSpace(cellId)) _cells.TryGetValue(cellId, out cell);
        cell ??= VisibleCells().FirstOrDefault() ?? _cells.Values.FirstOrDefault();
        if (cell == null) return false;
        cell.NavigateTo(url);
        return true;
    }

    public IEnumerable<(string Id, string Name)> CellList() => Cfg.Cells.Select(c => (c.Id, c.Name));

    void BtnRefreshAll_Click(object sender, RoutedEventArgs e) => RefreshAll(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));

    public void RefreshAll(bool force)
    {
        Log.Write(force ? "全部強制重新整理" : "全部重新整理");
        foreach (var c in _cells.Values) c.Refresh(force);
    }

    void BtnPauseAll_Click(object sender, RoutedEventArgs e) { foreach (var c in _cells.Values) c.PauseMedia(); }

    void BtnMuteAll_Click(object sender, RoutedEventArgs e)
    {
        bool mute = _cells.Values.Any(c => !c.Cfg.Muted);
        foreach (var c in _cells.Values) c.SetMuted(mute, false);
        BtnMuteAll.Content = mute ? "🔊 全部取消靜音" : "🔇 全部靜音";
        SaveSoon();
    }

    void BtnFull_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    // ---- 最大化／還原／全螢幕：先藏網頁、切完再一格一格放回來
    DispatcherTimer _transitionTimer;
    int _restoreIndex;

    WindowState _prevState = WindowState.Normal;
    int _restoreGapMs = 150;

    /// fromMinimized：從縮到最小打開回來。這時顯示卡最容易卡住，所以多等一點、一格一格慢慢放回來
    void BeginWindowTransition(bool fromMinimized = false)
    {
        foreach (var c in _cells.Values) c.SetSuspended(true);
        _transitionTimer ??= CreateTransitionTimer();
        _restoreIndex = 0;
        _restoreGapMs = fromMinimized ? 300 : 150;
        _transitionTimer.Stop();
        _transitionTimer.Interval = TimeSpan.FromMilliseconds(fromMinimized ? 1200 : 400);   // 等視窗動畫跑完
        _transitionTimer.Start();
    }

    // ---- 某一格的瀏覽器整個結束（例如顯示卡驅動重置）：自動把那一格重建
    readonly Dictionary<string, DateTime> _lastRebuild = new(StringComparer.OrdinalIgnoreCase);

    public void RebuildCellSoon(string id, string profile, int count)
    {
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_lastRebuild.TryGetValue(id, out var t) && DateTime.Now - t < TimeSpan.FromSeconds(30))
            {
                Log.Write($"[{id}] 30 秒內又當掉，先不重建（請手動重新整理）");
                return;
            }
            _lastRebuild[id] = DateTime.Now;
            await Task.Delay(2000);   // 等瀏覽器的程序都收乾淨
            if (!_cells.ContainsKey(id)) return;
            Log.Write($"[{id}] 瀏覽器結束了，自動重建這一格");
            if (_clickerWins.TryGetValue(id, out var w)) { try { w.Close(); } catch { } }
            App.ForgetEnvironment(profile);
            RemoveCell(id);
            BuildCells();
            if (_cells.TryGetValue(id, out var c)) c.SetCount(count);
            ApplyLayout();
            OnClickerChanged();
        }));
    }

    DispatcherTimer CreateTransitionTimer()
    {
        var t = new DispatcherTimer();
        t.Tick += (_, _) =>
        {
            var list = _cells.Values.ToList();
            if (_restoreIndex < list.Count) { list[_restoreIndex++].SetSuspended(false); t.Interval = TimeSpan.FromMilliseconds(_restoreGapMs); }
            if (_restoreIndex >= list.Count) { t.Stop(); RepositionAllMarkers(); }
        };
        return t;
    }

    void ToggleFullscreen()
    {
        BeginWindowTransition();
        if (!_fullscreen)
        {
            _preFullState = WindowState; _preFullStyle = WindowStyle;
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            _fullscreen = true;
        }
        else
        {
            WindowStyle = _preFullStyle;
            WindowState = _preFullState == WindowState.Minimized ? WindowState.Normal : _preFullState;
            _fullscreen = false;
        }
    }

    void BtnSettings_Click(object sender, RoutedEventArgs e) => OpenSettings(null);

    public void OpenSettings(string focusId)
    {
        HideAllBars();
        if (_settings != null && _settings.IsLoaded) { _settings.Activate(); _settings.SelectCell(focusId); return; }
        _settings = new SettingsWindow(this, Cfg, focusId) { Owner = this };
        _settings.Show();
    }

    /// 設定畫面按「存檔並套用」，或重新讀取 config.json
    public void ApplyConfig(AppConfig n)
    {
        foreach (var w in _clickerWins.Values.ToList()) { try { w.Close(); } catch { } }
        ConfigStore.Normalize(n);
        bool hwChanged = n.HardwareDecode != Cfg.HardwareDecode || n.DisableGpu != Cfg.DisableGpu || n.KeepRunning != Cfg.KeepRunning;
        // 身分或「自動暫停影片」變了的格子要重建（這兩個只在建立時生效）
        foreach (var oc in Cfg.Cells)
        {
            var nc = n.Cells.FirstOrDefault(x => x.Id.Equals(oc.Id, StringComparison.OrdinalIgnoreCase));
            if (nc == null) continue;
            if (!string.Equals(nc.Profile, oc.Profile, StringComparison.OrdinalIgnoreCase) || nc.AutoPauseMedia != oc.AutoPauseMedia)
                RemoveCell(oc.Id);
        }
        n.Window = Cfg.Window;
        Cfg = n;
        BuildCells();
        RefreshCombos();
        ApplyLayout();
        ConfigStore.Save(Cfg);
        if (hwChanged) MessageBox.Show(this, "「硬體解碼」「關閉顯示卡加速」「縮小時照常跑」要關掉 GridDeck 再打開才會生效。", "GridDeck");
    }

    public void ReloadFromFile() => ApplyConfig(ConfigStore.Load());

    public void ReportRuntimeMissing()
    {
        if (_runtimeWarned) return;
        _runtimeWarned = true;
        if (MessageBox.Show(this, "這台電腦沒有 Microsoft Edge WebView2 Runtime，網頁沒辦法顯示。\n要開啟下載頁嗎？（Windows 10/11 通常已內建）",
                "GridDeck", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true }); } catch { }
        }
    }

    // ---- 主控列收起／浮出
    void BtnCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (Cfg.Layout.BarCollapsed) ExpandBar(); else CollapseBar(false);
        SaveSoon();
    }

    void CollapseBar(bool initial)
    {
        Cfg.Layout.BarCollapsed = true;
        if (RootDock.Children.Contains(Bar)) RootDock.Children.Remove(Bar);
        BarStub.Visibility = Visibility.Visible;
        BtnCollapse.Content = "▼";
        BtnCollapse.ToolTip = "固定顯示主控列";
    }

    void ExpandBar()
    {
        Cfg.Layout.BarCollapsed = false;
        _barPopup.IsOpen = false;
        _barPopup.Child = null;
        Bar.Width = double.NaN;
        if (!RootDock.Children.Contains(Bar)) RootDock.Children.Insert(1, Bar);
        BarStub.Visibility = Visibility.Collapsed;
        BtnCollapse.Content = "▲";
        BtnCollapse.ToolTip = "收起主控列（變成最上面一條細線）";
    }

    void BarStub_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!Cfg.Layout.BarCollapsed) return;
        if (_barPopup.Child != Bar) _barPopup.Child = Bar;
        Bar.Width = RootDock.ActualWidth;
        _barPopup.HorizontalOffset = 0; _barPopup.VerticalOffset = 0;
        _barPopup.IsOpen = true;
    }

    void MaybeCloseBarPopup()
    {
        if (!Cfg.Layout.BarCollapsed || !_barPopup.IsOpen) return;
        if (Bar.IsMouseOver || CmbLayout.IsDropDownOpen || CmbGroup.IsDropDownOpen) return;
        _barPopup.IsOpen = false;
    }

    // ======================================================= 快捷鍵
    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Matches(Cfg.Hotkeys.ForceRefreshAll, e)) { RefreshAll(true); e.Handled = true; }
        else if (Matches(Cfg.Hotkeys.RefreshAll, e)) { RefreshAll(false); e.Handled = true; }
        else if (Matches(Cfg.Hotkeys.Fullscreen, e)) { ToggleFullscreen(); e.Handled = true; }
        else if (e.Key == Key.Escape && _fullscreen) { ToggleFullscreen(); e.Handled = true; }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control && AnyClicking) { ToggleIntervene(); e.Handled = true; }
    }

    static readonly KeyGestureConverter GestureConv = new();
    static bool Matches(string gesture, KeyEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return false;
        try
        {
            if (GestureConv.ConvertFromInvariantString(gesture) is not KeyGesture g) return false;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            return key == g.Key && Keyboard.Modifiers == g.Modifiers;
        }
        catch { return false; }
    }

    // ======================================================= 視窗位置、主題
    void RestoreWindowBounds()
    {
        var w = Cfg.Window;
        if (w.Width is > 200.0 && w.Height is > 150.0) { Width = w.Width.Value; Height = w.Height.Value; }
        if (w.Left.HasValue && w.Top.HasValue)
        {
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var r = new Rect(w.Left.Value, w.Top.Value, Width, Height);
            if (vs.IntersectsWith(r) && r.Left + 80 < vs.Right && r.Top + 40 < vs.Bottom && r.Top >= vs.Top - 10)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = w.Left.Value; Top = w.Top.Value;
            }
        }
        if (w.Maximized) WindowState = WindowState.Maximized;
    }

    void OnClosingSave()
    {
        _hoverTimer.Stop();
        HideAllBars();
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!_fullscreen && !b.IsEmpty)
        {
            Cfg.Window.Left = Math.Round(b.Left); Cfg.Window.Top = Math.Round(b.Top);
            Cfg.Window.Width = Math.Round(b.Width); Cfg.Window.Height = Math.Round(b.Height);
            Cfg.Window.Maximized = WindowState == WindowState.Maximized;
        }
        _saveTimer.Stop();
        ConfigStore.Save(Cfg);
        UpdateHotkey(false);
        _transitionTimer?.Stop();
        foreach (var c in _cells.Values) c.SetSuspended(true);   // 先藏起來再關，關的時候比較不會卡
        foreach (var c in _cells.Values) c.Dispose();
        // auto 模式：新版已經下載好，關掉時換檔（下次打開就是新版）
        if (_stagedCmd != null && !_updatingNow) { try { Updater.Launch(_stagedCmd); } catch { } }
        Log.Write("GridDeck 關閉");
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true; Topmost = false;
        Focus();
    }

    // ======================================================= ☁ 更新
    Updater.Release _newRelease;
    string _stagedCmd;
    bool _updatingNow, _checking;
    DispatcherTimer _updateTimer;

    void StartUpdateChecks()
    {
        BtnUpdate.ToolTip = $"目前版本 V{Updater.Current.ToString(3)}";
        if ((Cfg.Update.Mode ?? "ask") == "off") return;
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(Math.Max(1, Cfg.Update.CheckEveryHours)) };
        _updateTimer.Tick += async (_, _) => await CheckUpdate(false);
        _updateTimer.Start();
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        first.Tick += async (_, _) => { first.Stop(); await CheckUpdate(false); };
        first.Start();
    }

    async Task CheckUpdate(bool manual)
    {
        if (_checking || _updatingNow) return;
        _checking = true;
        try
        {
            var r = await Updater.CheckAsync(Cfg.Update.Repo);
            if (r == null)
            {
                if (manual) MessageBox.Show(this, $"已經是最新版（V{Updater.Current.ToString(3)}）。", "GridDeck");
                return;
            }
            _newRelease = r;
            Log.Write($"發現新版 V{r.Version}");
            if ((Cfg.Update.Mode ?? "ask") == "auto" && !manual)
            {
                if (_stagedCmd == null)
                {
                    _stagedCmd = await Updater.DownloadAndStageAsync(r, false, null);
                    BtnUpdate.Content = $"☁ V{r.Version} 已下載，關掉後換新";
                    BtnUpdate.ToolTip = "按一下現在就更新並重開";
                }
            }
            else
            {
                BtnUpdate.Content = $"☁ 有新版 V{r.Version}";
                BtnUpdate.ToolTip = "按一下：下載、更新、自動重開";
                if (manual) await DoUpdateNow();
            }
            BtnUpdate.Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            BtnUpdate.Foreground = Brushes.White;
        }
        catch (Exception ex)
        {
            Log.Write($"檢查更新失敗：{ex.Message}");
            if (manual) MessageBox.Show(this, "連不上 GitHub，沒辦法檢查更新。\n（GridDeck 的 repo 要是公開的，程式才下載得到）\n\n" + ex.Message, "GridDeck");
        }
        finally { _checking = false; }
    }

    async void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_newRelease == null) { await CheckUpdate(true); return; }
        await DoUpdateNow();
    }

    async Task DoUpdateNow()
    {
        var r = _newRelease;
        if (r == null || _updatingNow) return;
        var notes = string.IsNullOrWhiteSpace(r.Notes) ? "" : "\n\n" + (r.Notes.Length > 600 ? r.Notes[..600] + "…" : r.Notes);
        if (MessageBox.Show(this, $"要更新到 V{r.Version} 嗎？\nGridDeck 會關掉、換新版、自己重開（大約十幾秒）。\n設定和各格登入都會保留。{notes}",
                "GridDeck 更新", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _updatingNow = true;
        BtnUpdate.IsEnabled = false;
        try
        {
            var p = new Progress<string>(s => BtnUpdate.Content = "☁ " + s);
            var cmd = await Updater.DownloadAndStageAsync(r, true, p);
            Updater.Launch(cmd);
            Close();
        }
        catch (Exception ex)
        {
            _updatingNow = false;
            BtnUpdate.IsEnabled = true;
            BtnUpdate.Content = $"☁ 有新版 V{r.Version}";
            Log.Write($"更新失敗：{ex.Message}");
            MessageBox.Show(this, "更新失敗：" + ex.Message, "GridDeck");
        }
    }

    static bool IsLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    void ApplyTheme()
    {
        bool light = IsLightTheme();
        var barBg = new SolidColorBrush(light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20));
        var fg = new SolidColorBrush(light ? Color.FromRgb(0x11, 0x11, 0x11) : Color.FromRgb(0xEE, 0xEE, 0xEE));
        var btnBg = new SolidColorBrush(light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x33, 0x33, 0x33));
        var btnBorder = new SolidColorBrush(light ? Color.FromRgb(0xC8, 0xC8, 0xC8) : Color.FromRgb(0x48, 0x48, 0x48));
        Bar.Background = barBg;
        LblLayout.Foreground = fg; LblGroup.Foreground = fg; LblUrl.Foreground = fg; LblVersion.Foreground = fg;
        foreach (var b in new[] { BtnRefreshAll, BtnAddCell, BtnPauseAll, BtnMuteAll, BtnClickAll, BtnDealAll, BtnDealMode, BtnVault, BtnUpdate, BtnFull, BtnSettings, BtnCollapse })
        {
            b.Background = btnBg; b.Foreground = fg; b.BorderBrush = btnBorder; b.Padding = new Thickness(8, 2, 8, 2);
        }
        Background = new SolidColorBrush(light ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Color.FromRgb(0x14, 0x14, 0x14));
        Host.Background = Background;
    }

    static Brush ParseBrush(string s, Color fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(s)); }
        catch { return new SolidColorBrush(fallback); }
    }
}
