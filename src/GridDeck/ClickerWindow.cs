using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace GridDeck;

/// 🖱 自動點擊設定（一格一個視窗）。
/// 格子上會出現編號圓點，拖到要點的地方；位置從格子右下角算，視窗怎麼拉都不會跑掉。
public class ClickerWindow : Window
{
    class Opt { public string Code { get; set; } public string Text { get; set; } }

    /// 「按什麼」只有一個選單：滑鼠三個鍵＋所有鍵盤按鍵，只能選一個
    static readonly List<Opt> Inputs = BuildInputs();
    static List<Opt> BuildInputs()
    {
        var l = new List<Opt>
        {
            new() { Code = "left", Text = "🖱 滑鼠左鍵" }, new() { Code = "right", Text = "🖱 滑鼠右鍵" },
            new() { Code = "middle", Text = "🖱 滑鼠中鍵" },
        };
        foreach (var k in ClickRunner.KeyNames) l.Add(new() { Code = "key:" + k, Text = "⌨ 鍵盤 " + k });
        return l;
    }
    static readonly List<Opt> Modes = new()
    {
        new() { Code = "click", Text = "按一下" }, new() { Code = "double", Text = "按兩下" },
        new() { Code = "repeat", Text = "連點" }, new() { Code = "hold", Text = "長按" },
    };

    readonly MainWindow _main;
    readonly Cell _cell;
    readonly DataGrid _grid;
    readonly TextBox _rounds, _gap, _jpx, _jpct;
    readonly ComboBox _scheme;
    bool _schemeLoading;
    readonly Button _run;
    readonly TextBlock _state, _estimate;
    readonly System.Windows.Threading.DispatcherTimer _tick;

    ClickerConfig Cfg => _cell.Cfg.Clicker ??= new();

    public ClickerWindow(MainWindow main, Cell cell)
    {
        _main = main; _cell = cell;
        Title = $"🖱 自動點擊：{cell.Cfg.Name}";
        Width = 1120; Height = 520; MinWidth = 760; MinHeight = 360;
        FontFamily = new FontFamily("Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var tip = new TextBlock
        {
            Margin = new Thickness(10, 8, 10, 4), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray,
            Text = "時間全部用「秒」，可以填小數（0.3＝零點三秒）。灰色的欄位是目前這個動作用不到的。" +
                   "格子上的紅色編號圓點＝每一步要點的位置，按住拖過去就好（從格子右下角算，視窗怎麼拉都跟著）。" +
                   "點擊和按鍵是 GridDeck 自己送進網頁的，不會動到你的滑鼠，中文輸入法也不影響。" +
                   "開始後這格會鎖住，你的滑鼠點不進去；要自己操作按 Ctrl+G 介入，再按一次 Ctrl+G 繼續。",
        };
        DockPanel.SetDock(tip, Dock.Top);

        // ---- 方案：每格可以存好幾套，切換用
        Cfg.EnsureSchemes();
        var schemeBar = new WrapPanel { Margin = new Thickness(8, 2, 8, 2) };
        schemeBar.Children.Add(new TextBlock { Text = "方案：", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
        _scheme = new ComboBox { Width = 160, Margin = new Thickness(0, 4, 8, 0) };
        _scheme.SelectionChanged += (_, _) => SwitchScheme();
        schemeBar.Children.Add(_scheme);
        schemeBar.Children.Add(Btn("＋ 另存新方案", NewScheme));
        schemeBar.Children.Add(Btn("改名", RenameScheme));
        schemeBar.Children.Add(Btn("刪除這個方案", DeleteScheme));
        schemeBar.Children.Add(new TextBlock
        {
            Text = "（每個方案各自記住步驟、輪數；切換前會自動存好目前這套）", Foreground = Brushes.DimGray,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 4, 0, 0),
        });
        DockPanel.SetDock(schemeBar, Dock.Top);

        // ---- 步驟表
        _grid = new DataGrid
        {
            ItemsSource = Cfg.Steps, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.All,
            Margin = new Thickness(8, 4, 8, 4),
        };
        _grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        _grid.SelectionChanged += (_, _) => _cell.Clicker.Highlight(_grid.SelectedIndex);
        _grid.CellEditEnding += (_, _) => Dispatcher.InvokeAsync(Changed, System.Windows.Threading.DispatcherPriority.Background);
        Check("啟用", nameof(ClickStep.Enabled));
        Text("名稱（例：下竿）", nameof(ClickStep.Name), 110);
        Combo("按什麼（只能選一個）", nameof(ClickStep.Input), Inputs, 140);
        Combo("動作", nameof(ClickStep.Mode), Modes, 80);
        Text("開始前等（秒）", nameof(ClickStep.PreDelay), 95);
        Text("連點次數", nameof(ClickStep.Count), 70, OnlyWhen("repeat"));
        Text("連點間隔（秒）", nameof(ClickStep.IntervalSec), 95, OnlyWhen("repeat"));
        Text("長按（秒）", nameof(ClickStep.HoldSec), 75, OnlyWhen("hold"));
        Text("點完等（秒）", nameof(ClickStep.PostDelay), 85);
        // 鍵盤按鍵不看位置，位置欄跟著變灰
        _grid.Columns.Add(new DataGridTextColumn { Header = "離右邊", Binding = new Binding(nameof(ClickStep.Dx)), Width = 60, IsReadOnly = true, CellStyle = GreyWhenKey() });
        _grid.Columns.Add(new DataGridTextColumn { Header = "離下面", Binding = new Binding(nameof(ClickStep.Dy)), Width = 60, IsReadOnly = true, CellStyle = GreyWhenKey() });

        // ---- 步驟按鈕
        var stepBtns = new WrapPanel { Margin = new Thickness(8, 0, 8, 0) };
        stepBtns.Children.Add(Btn("＋ 新增一步", AddStep));
        stepBtns.Children.Add(Btn("複製這一步", DupStep));
        stepBtns.Children.Add(Btn("刪除這一步", DelStep));
        stepBtns.Children.Add(Btn("上移", () => MoveStep(-1)));
        stepBtns.Children.Add(Btn("下移", () => MoveStep(1)));
        stepBtns.Children.Add(Btn("📋 複製到其他格…", CopyToOthers));
        DockPanel.SetDock(stepBtns, Dock.Bottom);

        // ---- 整體設定
        var opts = new WrapPanel { Margin = new Thickness(8, 6, 8, 0) };
        _rounds = Num(opts, "總共幾輪（0＝一直跑）", Cfg.Rounds.ToString());
        _gap = Num(opts, "每輪跑完再等（秒）", Cfg.RoundGap.ToString());
        _jpx = Num(opts, "位置隨機偏移（像素）", Cfg.JitterPx.ToString());
        _jpct = Num(opts, "時間隨機 ±%", Cfg.JitterPct.ToString());
        foreach (var t in new[] { _rounds, _gap, _jpx, _jpct })
        {
            t.LostFocus += (_, _) => Changed();
            t.TextChanged += (_, _) => UpdateEstimate();
        }
        _estimate = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = Brushes.SteelBlue };
        opts.Children.Add(_estimate);
        DockPanel.SetDock(opts, Dock.Bottom);

        // ---- 開始／停止
        var bottom = new DockPanel { Margin = new Thickness(8), LastChildFill = true };
        _run = new Button { Padding = new Thickness(14, 4, 14, 4), FontWeight = FontWeights.SemiBold };
        _run.Click += (_, _) => { Changed(); if (_cell.Clicker.Running) _cell.Clicker.Stop(); else _cell.Clicker.Start(); };
        DockPanel.SetDock(_run, Dock.Left);
        var close = new Button { Content = "關閉", Padding = new Thickness(14, 4, 14, 4), IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        _state = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Foreground = Brushes.DimGray };
        bottom.Children.Add(_run);
        bottom.Children.Add(close);
        bottom.Children.Add(_state);
        DockPanel.SetDock(bottom, Dock.Bottom);

        var root = new DockPanel();
        root.Children.Add(tip);
        root.Children.Add(schemeBar);
        root.Children.Add(bottom);
        root.Children.Add(opts);
        root.Children.Add(stepBtns);
        root.Children.Add(_grid);
        Content = root;

        _cell.Clicker.StateChanged += OnState;
        _tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => { if (_cell.Clicker.Running) RefreshState(); };
        _tick.Start();
        Loaded += (_, _) =>
        {
            FillSchemes();
            Title = $"🖱 自動點擊：{_cell.Cfg.Name}　—　{Cfg.ActiveScheme}";
            if (Cfg.Steps.Count == 0) AddStep();
            _cell.Clicker.ShowMarkers(() => { _grid.Items.Refresh(); _main.SaveSoon(); });
            RefreshState();
        };
        Closed += (_, _) =>
        {
            Changed();
            _cell.Clicker.StateChanged -= OnState;
            _tick.Stop();
            _cell.Clicker.HideMarkers();
        };
    }

    void OnState() => Dispatcher.InvokeAsync(RefreshState);

    /// 預估時間：照目前填的數字算（還沒按離開欄位也會先算）
    void UpdateEstimate()
    {
        var c = Cfg.Clone();
        if (int.TryParse(_rounds.Text.Trim(), out var r)) c.Rounds = Math.Max(0, r);
        if (double.TryParse(_gap.Text.Trim(), out var g)) c.RoundGap = Math.Max(0, g);
        var round = ClickRunner.EstimateRoundSec(c);
        var total = ClickRunner.EstimateTotalSec(c);
        _estimate.Text = total < 0
            ? $"⏱ 預估：一輪 {ClickRunner.Fmt(round)}，輪數 0＝一直跑到按停止"
            : $"⏱ 預估：一輪 {ClickRunner.Fmt(round)}，{c.Rounds} 輪全部約 {ClickRunner.Fmt(total)}";
    }

    public void RefreshState()
    {
        UpdateEstimate();
        var r = _cell.Clicker;
        _run.Content = r.Running ? "■ 停止這格" : "▶ 開始這格";
        var total = ClickRunner.EstimateTotalSec(Cfg);
        var timing = $"　已跑 {ClickRunner.Fmt(r.ElapsedSec)}" + (total >= 0 ? $"，大約還剩 {ClickRunner.Fmt(Math.Max(0, total - r.ElapsedSec))}" : "");
        _state.Text = !r.Running ? "沒在跑" :
            ClickRunner.Intervening ? $"介入中（Ctrl+G 繼續）　第 {r.Round} 輪{timing}" :
            $"執行中　第 {r.Round} 輪{(Cfg.Rounds > 0 ? $"／共 {Cfg.Rounds} 輪" : "")}　{r.Now}{timing}";
    }

    // ---------------------------------------------------------------- 表格欄位
    void Text(string h, string path, double w, Style cellStyle = null) =>
        _grid.Columns.Add(new DataGridTextColumn { Header = h, Width = w, CellStyle = cellStyle, Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus } });

    static readonly Brush GreyBg = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE4));

    /// 這一欄只有「動作」是 mode 時才能填，其他時候變灰、不能點
    static Style OnlyWhen(string mode)
    {
        var st = new Style(typeof(DataGridCell));
        st.Setters.Add(new Setter(UIElement.IsEnabledProperty, false));
        st.Setters.Add(new Setter(Control.BackgroundProperty, GreyBg));
        st.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Gray));
        var t = new DataTrigger { Binding = new Binding(nameof(ClickStep.Mode)), Value = mode };
        t.Setters.Add(new Setter(UIElement.IsEnabledProperty, true));
        t.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        t.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Black));
        st.Triggers.Add(t);
        return st;
    }

    static Style GreyWhenKey()
    {
        var st = new Style(typeof(DataGridCell));
        var t = new DataTrigger { Binding = new Binding(nameof(ClickStep.IsKey)), Value = true };
        t.Setters.Add(new Setter(Control.BackgroundProperty, GreyBg));
        t.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Gray));
        st.Triggers.Add(t);
        return st;
    }

    void Check(string h, string path) =>
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = h, Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged } });

    void Combo(string h, string path, List<Opt> items, double w) =>
        _grid.Columns.Add(new DataGridComboBoxColumn
        {
            Header = h, Width = w, ItemsSource = items, SelectedValuePath = "Code", DisplayMemberPath = "Text",
            SelectedValueBinding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        });

    static TextBox Num(Panel p, string label, string value)
    {
        p.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        var tb = new TextBox { Text = value, Width = 50, Margin = new Thickness(0, 0, 16, 0), VerticalContentAlignment = VerticalAlignment.Center };
        p.Children.Add(tb);
        return tb;
    }

    static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 4, 8, 0), Padding = new Thickness(10, 3, 10, 3) };
        b.Click += (_, _) => click();
        return b;
    }

    // ---------------------------------------------------------------- 動作
    void Changed()
    {
        Dispatcher.InvokeAsync(UpdateEstimate, System.Windows.Threading.DispatcherPriority.Background);
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
        }
        catch { }
        if (int.TryParse(_rounds.Text.Trim(), out var r)) Cfg.Rounds = Math.Max(0, r);
        if (double.TryParse(_gap.Text.Trim(), out var g)) Cfg.RoundGap = Math.Max(0, g);
        if (int.TryParse(_jpx.Text.Trim(), out var jx)) Cfg.JitterPx = Math.Clamp(jx, 0, 200);
        if (int.TryParse(_jpct.Text.Trim(), out var jp)) Cfg.JitterPct = Math.Clamp(jp, 0, 90);
        foreach (var s in Cfg.Steps)
        {
            s.Count = Math.Max(1, s.Count);
            s.IntervalMs = Math.Max(10, s.IntervalMs);
            if (s.Button == "key" && string.IsNullOrWhiteSpace(s.Key)) s.Key = "Space";
            s.HoldMs = Math.Max(10, s.HoldMs);
            s.PreDelay = Math.Max(0, s.PreDelay);
            s.PostDelay = Math.Max(0, s.PostDelay);
        }
        if (_cell.Clicker.MarkersShown) _cell.Clicker.ShowMarkers(() => { _grid.Items.Refresh(); _main.SaveSoon(); });
        Cfg.SyncActive();
        _main.SaveSoon();
    }

    // ---------------------------------------------------------------- 方案
    void FillSchemes()
    {
        _schemeLoading = true;
        _scheme.Items.Clear();
        foreach (var s in Cfg.Schemes) _scheme.Items.Add(s.Name);
        _scheme.SelectedItem = Cfg.ActiveScheme;
        _schemeLoading = false;
    }

    bool BlockIfRunning()
    {
        if (!_cell.Clicker.Running) return false;
        MessageBox.Show(this, "這格正在跑，先按「■ 停止這格」再換方案。", "GridDeck");
        return true;
    }

    /// 切換後把表格、輪數那些欄位、格子上的圓點都換成那一套
    void ShowScheme()
    {
        _rounds.Text = Cfg.Rounds.ToString();
        _gap.Text = Cfg.RoundGap.ToString();
        _jpx.Text = Cfg.JitterPx.ToString();
        _jpct.Text = Cfg.JitterPct.ToString();
        Reload();
        UpdateEstimate();
        Title = $"🖱 自動點擊：{_cell.Cfg.Name}　—　{Cfg.ActiveScheme}";
    }

    void SwitchScheme()
    {
        if (_schemeLoading || _scheme.SelectedItem is not string name || name == Cfg.ActiveScheme) return;
        if (BlockIfRunning()) { FillSchemes(); return; }
        Changed();          // 目前這套先存好
        Cfg.Load(name);
        ShowScheme();
        _main.SaveSoon();
    }

    string AskName(string title, string value)
    {
        var name = InputBox.Ask(this, title, "方案名稱：", value)?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (Cfg.Schemes.Any(x => x.Name == name)) { MessageBox.Show(this, $"已經有「{name}」了，換個名字。", "GridDeck"); return null; }
        return name;
    }

    void NewScheme()
    {
        if (BlockIfRunning()) return;
        Changed();
        var name = AskName("另存新方案", $"方案{Cfg.Schemes.Count + 1}");
        if (name == null) return;
        var s = Cfg.Snapshot(name);       // 從目前這套複製一份，再自己改
        Cfg.Schemes.Add(s);
        Cfg.Load(name);
        FillSchemes();
        ShowScheme();
        _main.SaveSoon();
    }

    void RenameScheme()
    {
        var a = Cfg.Active;
        if (a == null) return;
        var name = AskName("改名", a.Name);
        if (name == null) return;
        a.Name = name; Cfg.ActiveScheme = name;
        FillSchemes();
        ShowScheme();
        _main.SaveSoon();
    }

    void DeleteScheme()
    {
        if (BlockIfRunning()) return;
        if (Cfg.Schemes.Count <= 1) { MessageBox.Show(this, "只剩這一個方案，不能刪。", "GridDeck"); return; }
        var a = Cfg.Active;
        if (a == null) return;
        if (MessageBox.Show(this, $"刪除方案「{a.Name}」？（其他方案不受影響）", "GridDeck", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        Cfg.Schemes.Remove(a);
        Cfg.ActiveScheme = "";
        var next = Cfg.Schemes[0];
        Cfg.ActiveScheme = next.Name;
        Cfg.Steps = next.Steps ??= new();
        Cfg.Rounds = next.Rounds; Cfg.RoundGap = next.RoundGap; Cfg.JitterPx = next.JitterPx; Cfg.JitterPct = next.JitterPct;
        FillSchemes();
        ShowScheme();
        _main.SaveSoon();
    }

    void Reload()
    {
        _grid.ItemsSource = null;
        _grid.ItemsSource = Cfg.Steps;
        _cell.Clicker.ShowMarkers(() => { _grid.Items.Refresh(); _main.SaveSoon(); });
        _main.SaveSoon();
    }

    void AddStep()
    {
        var w = Math.Max(60, _cell.Root.ActualWidth); var h = Math.Max(60, _cell.Root.ActualHeight);
        var n = Cfg.Steps.Count;
        // 新的一步放在格子中間附近，每多一步稍微錯開
        var s = new ClickStep
        {
            Name = n == 0 ? "下竿" : n == 1 ? "收竿" : $"第 {n + 1} 步",
            Dx = Math.Round(w / 2 - n * 30, 1), Dy = Math.Round(h / 2 - n * 30, 1),
            PostDelay = n == 0 ? 6 : 1,
        };
        s.Dx = Math.Clamp(s.Dx, 10, w - 10); s.Dy = Math.Clamp(s.Dy, 10, h - 10);
        Cfg.Steps.Add(s);
        Reload();
        _grid.SelectedIndex = Cfg.Steps.Count - 1;
    }

    void DupStep()
    {
        if (_grid.SelectedItem is not ClickStep s) return;
        var c = s.Clone(); c.Name = (s.Name ?? "") + "（複製）";
        Cfg.Steps.Insert(_grid.SelectedIndex + 1, c);
        Reload();
        _grid.SelectedItem = c;
    }

    void DelStep()
    {
        if (_grid.SelectedItem is not ClickStep s) return;
        if (MessageBox.Show(this, $"刪除第 {_grid.SelectedIndex + 1} 步？", "GridDeck", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        Cfg.Steps.Remove(s);
        Reload();
    }

    void MoveStep(int d)
    {
        if (_grid.SelectedItem is not ClickStep s) return;
        int i = Cfg.Steps.IndexOf(s), j = i + d;
        if (j < 0 || j >= Cfg.Steps.Count) return;
        Cfg.Steps.RemoveAt(i); Cfg.Steps.Insert(j, s);
        Reload();
        _grid.SelectedItem = s;
    }

    /// 把這格的全部步驟、輪數、隨機設定，一模一樣複製到其他格（可以勾要哪幾格）
    void CopyToOthers()
    {
        Changed();
        var others = _main.OtherCells(_cell).ToList();
        if (others.Count == 0) { MessageBox.Show(this, "沒有其他格子。", "GridDeck"); return; }

        var dlg = new Window
        {
            Title = "複製自動點擊到其他格", Owner = this, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily,
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = $"把「{_cell.Cfg.Name}」的方案「{Cfg.ActiveScheme}」（{Cfg.Steps.Count} 個步驟）複製到：", Margin = new Thickness(0, 0, 0, 8) });
        var boxes = new List<(CheckBox box, Cell cell)>();
        foreach (var c in others)
        {
            var sameName = c.Cfg.Clicker?.Schemes?.Any(x => x.Name == Cfg.ActiveScheme) == true;
            var cb = new CheckBox { Content = c.Cfg.Name + (sameName ? $"（它也有「{Cfg.ActiveScheme}」，會被蓋掉；它的其他方案保留）" : "（新增成它的一個方案）"), IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
            sp.Children.Add(cb);
            boxes.Add((cb, c));
        }
        sp.Children.Add(new TextBlock
        {
            Text = "位置是從右下角算的，格子大小一樣就會點在同一個地方。", Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap, MaxWidth = 360,
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "複製", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Width = 80 };
        ok.Click += (_, _) => dlg.DialogResult = true;
        row.Children.Add(ok); row.Children.Add(cancel);
        sp.Children.Add(row);
        dlg.Content = sp;
        if (dlg.ShowDialog() != true) return;

        int n = 0;
        foreach (var (box, c) in boxes)
        {
            if (box.IsChecked != true) continue;
            bool wasRunning = c.Clicker.Running;
            c.Clicker.Stop();
            (c.Cfg.Clicker ??= new()).ImportScheme(Cfg.Snapshot(Cfg.ActiveScheme));
            n++;
            if (wasRunning) Log.Write($"[{c.Id}] 自動點擊被新設定取代，已停止");
        }
        _main.SaveSoon();
        MessageBox.Show(this, $"已複製到 {n} 格。\n按主控列「🖱 全部開始點擊」就會一起跑。", "GridDeck");
    }
}
