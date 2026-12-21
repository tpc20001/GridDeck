using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace GridDeck;

public enum CellStatus { Idle, Loading, Ok, Error }

/// 一格：只有網頁本身。滑鼠移到格子最上面才浮出小工具列（用 Popup，才能蓋在網頁上面）。
public sealed class Cell : IDisposable
{
    public static readonly double[] ZoomSteps = { 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1.0, 1.25, 1.5, 2.0 };

    readonly MainWindow _main;
    public CellConfig Cfg { get; private set; }
    public string Id => Cfg.Id;

    public Border Root { get; }
    readonly Border _strip;
    readonly WebView2 _web;
    readonly Popup _bar;
    readonly Border _barBody;
    readonly TextBlock _nameText, _dot, _zoomText, _muteText, _maxText;

    readonly DispatcherTimer _refreshTimer, _retryTimer;
    DateTime _lastHot = DateTime.MinValue;
    bool _dragging, _menuOpen, _settingZoom, _disposed, _hidden;
    string _lastUri;
    public CellStatus Status { get; private set; } = CellStatus.Idle;
    public bool Ready => _web.CoreWebView2 != null;
    public CoreWebView2 Core => _web.CoreWebView2;
    public double WebWidth => _web.ActualWidth;
    public double WebHeight => _web.ActualHeight;
    public ClickRunner Clicker { get; private set; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnableWindow(IntPtr hWnd, bool enable);

    /// 自動點擊執行時鎖住這格：你的實體滑鼠、鍵盤點不進去（自動點擊照常送得進去）
    public void SetInputLocked(bool locked)
    {
        try
        {
            _web.IsEnabled = !locked;
            if (_web.Handle != IntPtr.Zero) EnableWindow(_web.Handle, !locked);
        }
        catch { }
        UpdateLabels();
    }
    /// 這格目前開著的網址（還沒載入就回設定的起始網址）
    public string CurrentUrl
    {
        get
        {
            var s = _web.CoreWebView2?.Source;
            return string.IsNullOrEmpty(s) || s.StartsWith("about:") || s.StartsWith("data:") ? Cfg.Url : s;
        }
    }

    public Cell(MainWindow main, CellConfig cfg)
    {
        _main = main;
        Cfg = cfg;

        _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 24, 24, 24) };
        _strip = new Border { Height = 2, Background = Brushes.Transparent };
        DockPanel.SetDock(_strip, Dock.Top);
        var dock = new DockPanel { LastChildFill = true };
        dock.Children.Add(_strip);
        dock.Children.Add(_web);
        Root = new Border { Child = dock, Background = new SolidColorBrush(Color.FromRgb(24, 24, 24)), Tag = this };

        // ---- 浮出的小工具列
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _nameText = new TextBlock { Text = "⠿ " + cfg.Name, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var nameBox = new Border { Child = _nameText, Padding = new Thickness(6, 0, 8, 0), Cursor = Cursors.SizeAll, Background = Brushes.Transparent, ToolTip = "按住拖到另一格，就能互換位置" };
        nameBox.MouseLeftButtonDown += (_, e) => { _dragging = true; nameBox.CaptureMouse(); Mouse.OverrideCursor = Cursors.SizeAll; e.Handled = true; };
        nameBox.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false; nameBox.ReleaseMouseCapture(); Mouse.OverrideCursor = null;
            var target = _main.CellAtCursor();
            if (target != null && target != this) _main.SwapCells(this, target);
            e.Handled = true;
        };
        nameBox.LostMouseCapture += (_, _) => { _dragging = false; Mouse.OverrideCursor = null; };
        row.Children.Add(nameBox);

        _dot = new TextBlock { Text = "●", FontSize = 10, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        row.Children.Add(_dot);

        row.Children.Add(Btn("⟳", "重新整理（按住 Shift：強制，略過快取）", () => Refresh(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))));
        var urlBtn = Btn("🔗", "換這一格的網址（從常用網址選）", null);
        urlBtn.MouseLeftButtonUp += (_, _) => ShowUrlMenu(urlBtn);
        row.Children.Add(urlBtn);
        row.Children.Add(Btn("🖱", "自動點擊（設定步驟、開始／停止）", () => _main.OpenClicker(this)));
        var zoomBtn = Btn("", "縮放比例", null);
        _zoomText = (TextBlock)((Border)zoomBtn).Child;
        zoomBtn.MouseLeftButtonUp += (_, _) => ShowZoomMenu((FrameworkElement)zoomBtn);
        row.Children.Add(zoomBtn);
        var muteBtn = Btn("", "靜音／取消靜音", () => SetMuted(!Cfg.Muted, true));
        _muteText = (TextBlock)((Border)muteBtn).Child;
        row.Children.Add(muteBtn);
        row.Children.Add(Btn("⏸", "暫停這格所有影片", PauseMedia));
        var maxBtn = Btn("", "放大成單格／還原", () => _main.ToggleSingle(this));
        _maxText = (TextBlock)((Border)maxBtn).Child;
        row.Children.Add(maxBtn);
        row.Children.Add(Btn("←", "上一頁", () => { if (_web.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); }));
        row.Children.Add(Btn("📋", "複製目前網址", CopyUrl));
        row.Children.Add(Btn("↗", "用外部 Edge 開啟", OpenInEdge));
        row.Children.Add(Btn("⚙", "這格的設定", () => _main.OpenSettings(Id)));

        _barBody = new Border
        {
            Child = row,
            Height = 28,
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x1E, 0x1E, 0x1E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        System.Windows.Documents.TextElement.SetFontFamily(_barBody, new FontFamily("Microsoft JhengHei UI, Segoe UI Symbol, Segoe UI Emoji"));
        _bar = new Popup
        {
            Child = _barBody,
            AllowsTransparency = true,
            PlacementTarget = Root,
            Placement = PlacementMode.Relative,
            StaysOpen = true,
            Focusable = false,
        };

        _refreshTimer = new DispatcherTimer();
        _refreshTimer.Tick += (_, _) => { Log.Write($"[{Id}] 自動重新整理"); Refresh(false); };
        _retryTimer = new DispatcherTimer();
        _retryTimer.Tick += (_, _) =>
        {
            _retryTimer.Stop();
            Log.Write($"[{Id}] 斷線重試 {Log.SafeUrl(_lastUri ?? Cfg.Url)}");
            NavigateTo(_lastUri ?? Cfg.Url);
        };

        // ---- 左上角大字編號（例如 001）：滑鼠移過去暫時消失，移開再出現
        _labelText = new TextBlock
        {
            FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 8, ShadowDepth = 0, Opacity = 1 },
        };
        var labelBox = new Border { Child = _labelText, Background = Brushes.Black, Padding = new Thickness(6, 0, 6, 0), IsHitTestVisible = false };
        labelBox.SizeChanged += (_, e) => { _labelW = e.NewSize.Width; _labelH = e.NewSize.Height; };
        _labelPop = new Popup
        {
            Child = labelBox, AllowsTransparency = true, PlacementTarget = Root, Placement = PlacementMode.Relative,
            HorizontalOffset = LabelX, VerticalOffset = LabelY, StaysOpen = true, Focusable = false, IsHitTestVisible = false,
        };
        _labelPop.Opened += (_, _) => NotTopmost(_labelPop);

        // ---- 右上角點擊計數器（COUNT 00000）：滑鼠移上去浮出「歸零」按鈕
        _countText = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Text = "00000" };
        var countWord = new TextBlock
        {
            Text = "COUNT", FontSize = 11, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 4, 9),
        };
        _countReset = new Button
        {
            Content = "歸零", FontSize = 14, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Focusable = false,
            ToolTip = "把這格的點擊次數歸零",
        };
        _countReset.Click += (_, _) => { ResetCount(); };
        var countRow = new StackPanel { Orientation = Orientation.Horizontal };
        countRow.Children.Add(_countReset);
        countRow.Children.Add(countWord);
        countRow.Children.Add(_countText);
        var countBox = new Border { Child = countRow, Background = Brushes.Black, Padding = new Thickness(6, 0, 6, 0) };
        countBox.MouseEnter += (_, _) => _countReset.Visibility = Visibility.Visible;
        countBox.MouseLeave += (_, _) => _countReset.Visibility = Visibility.Collapsed;
        countBox.SizeChanged += (_, e) => { _countW = e.NewSize.Width; PlaceCount(); };
        _countPop = new Popup
        {
            Child = countBox, AllowsTransparency = true, PlacementTarget = Root, Placement = PlacementMode.Relative,
            VerticalOffset = LabelY, StaysOpen = true, Focusable = false,
        };
        _countPop.Opened += (_, _) => NotTopmost(_countPop);
        Root.SizeChanged += (_, _) => PlaceCount();

        Clicker = new ClickRunner(this);
        Clicker.StateChanged += () => { UpdateLabels(); _main.OnClickerChanged(); };
        UpdateLabels();
        SetStatus(CellStatus.Idle);
    }

    // 小工具列上的按鈕（自己畫，跟網頁搭配比較不突兀）
    FrameworkElement Btn(string text, string tip, Action click)
    {
        var tb = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var b = new Border { Child = tb, MinWidth = 26, Padding = new Thickness(5, 0, 5, 0), Background = Brushes.Transparent, ToolTip = tip, Cursor = Cursors.Hand };
        var hover = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF));
        b.MouseEnter += (_, _) => b.Background = hover;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        if (click != null) b.MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
        return b;
    }

    public async Task InitAsync(AppConfig app)
    {
        try
        {
            SetStatus(CellStatus.Loading);
            var env = await App.GetEnvironment(Cfg.Profile, app);
            if (_disposed) return;
            await _web.EnsureCoreWebView2Async(env);
            if (_disposed) return;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            SetStatus(CellStatus.Error);
            _main.ReportRuntimeMissing();
            return;
        }
        catch (Exception ex)
        {
            SetStatus(CellStatus.Error);
            Log.Write($"[{Id}] WebView2 啟動失敗：{ex.Message}");
            return;
        }

        var core = _web.CoreWebView2;
        // 不改 User-Agent（Google 登入要跟正式版 Edge 一樣）
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        core.IsMuted = Cfg.Muted;

        if (Cfg.AutoPauseMedia)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Scripts.AutoPause);

        core.NavigationStarting += (_, e) => { _lastUri = e.Uri; SetStatus(CellStatus.Loading); _ = ApplyThrottle(); };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess) { SetStatus(CellStatus.Ok); _retryTimer.Stop(); return; }
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            SetStatus(CellStatus.Error);
            Log.Write($"[{Id}] 載入失敗 {e.WebErrorStatus} {Log.SafeUrl(_lastUri)}");
            ScheduleRetry();
        };
        core.ProcessFailed += (_, e) =>
        {
            SetStatus(CellStatus.Error);
            Log.Write($"[{Id}] 網頁程序當掉：{e.ProcessFailedKind} {e.Reason} 結束碼 {e.ExitCode}");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                // 整個瀏覽器都結束了：這格的網頁已經不能用，請主視窗把這格重建（計數保留）
                _main.RebuildCellSoon(Id, Cfg.Profile, ClickCount);
                return;
            }
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                try { core.Reload(); Log.Write($"[{Id}] 網頁重新載入"); return; } catch { }
            }
            ScheduleRetry();
        };
        core.NewWindowRequested += OnNewWindow;
        core.DocumentTitleChanged += (_, _) => _nameText.ToolTip = core.DocumentTitle;
        core.IsMutedChanged += (_, _) => UpdateLabels();

        _web.ZoomFactorChanged += (_, _) =>
        {
            if (_settingZoom) return;
            Cfg.Zoom = Math.Round(_web.ZoomFactor, 2);   // 使用者用 Ctrl+滾輪改的也記住
            UpdateLabels();
            _main.SaveSoon();
        };
        ApplyZoom();
        ApplyHidden();
        SetupAutoRefresh();
        NavigateTo(Cfg.Url);
    }

    void OnNewWindow(object sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        switch ((Cfg.Popup ?? "window").ToLowerInvariant())
        {
            case "external": e.Handled = true; OpenExternal(e.Uri); break;
            case "same": e.Handled = true; NavigateTo(e.Uri); break;
            case "block": e.Handled = true; Log.Write($"[{Id}] 擋掉彈出視窗 {Log.SafeUrl(e.Uri)}"); break;
            default: break; // window：交給 WebView2 自己開小視窗（Google 登入彈窗用這個）
        }
    }

    void ScheduleRetry()
    {
        if (Cfg.RetrySeconds <= 0) return;
        _retryTimer.Interval = TimeSpan.FromSeconds(Math.Max(3, Cfg.RetrySeconds));
        _retryTimer.Stop(); _retryTimer.Start();
    }

    void SetupAutoRefresh()
    {
        _refreshTimer.Stop();
        if (Cfg.AutoRefreshMinutes > 0)
        {
            _refreshTimer.Interval = TimeSpan.FromMinutes(Math.Max(0.1, Cfg.AutoRefreshMinutes));
            _refreshTimer.Start();
        }
    }

    public void NavigateTo(string url)
    {
        var core = _web.CoreWebView2;
        if (core == null) return;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
        {
            try { core.Navigate(u.ToString()); }
            catch (Exception ex) { Log.Write($"[{Id}] 開網址失敗：{ex.Message}"); SetStatus(CellStatus.Error); }
        }
        else
        {
            core.NavigateToString(Scripts.EmptyPage(Cfg.Name));
        }
    }

    public void Refresh(bool force)
    {
        var core = _web.CoreWebView2;
        if (core == null) return;
        if (core.Source == null || core.Source.StartsWith("about:") || core.Source.StartsWith("data:"))
        { NavigateTo(Cfg.Url); return; }
        if (force) _ = core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        else core.Reload();
    }

    public void PauseMedia() => _ = _web.CoreWebView2?.ExecuteScriptAsync(Scripts.PauseAll);

    public void SetMuted(bool muted, bool save)
    {
        Cfg.Muted = muted;
        if (_web.CoreWebView2 != null) _web.CoreWebView2.IsMuted = muted;
        UpdateLabels();
        if (save) _main.SaveSoon();
    }

    public void SetZoom(double z)
    {
        Cfg.Zoom = Math.Clamp(Math.Round(z, 2), 0.25, 5.0);
        ApplyZoom();
        UpdateLabels();
        _main.SaveSoon();
    }

    void ApplyZoom()
    {
        if (_web.CoreWebView2 == null) return;
        _settingZoom = true;
        try { _web.ZoomFactor = Cfg.Zoom; } finally { _settingZoom = false; }
    }

    void ShowZoomMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var z in ZoomSteps)
        {
            var item = new MenuItem { Header = $"{Math.Round(z * 100)}%", IsChecked = Math.Abs(z - Cfg.Zoom) < 0.005 };
            var zz = z;
            item.Click += (_, _) => SetZoom(zz);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var custom = new MenuItem { Header = "自訂…" };
        custom.Click += (_, _) =>
        {
            var s = InputBox.Ask(_main, "自訂縮放", "輸入百分比（25–500）：", Math.Round(Cfg.Zoom * 100).ToString());
            if (s != null && double.TryParse(s.Trim().TrimEnd('%'), out var pct) && pct >= 25 && pct <= 500) SetZoom(pct / 100.0);
        };
        menu.Items.Add(custom);
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; _lastHot = DateTime.Now; };
        menu.IsOpen = true;
    }

    void ShowUrlMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var p in _main.Cfg.UrlPresets)
        {
            var title = string.IsNullOrWhiteSpace(p.Title) ? p.Url : p.Title;
            var item = new MenuItem
            {
                Header = title,
                ToolTip = p.Url,
                IsChecked = string.Equals(p.Url?.TrimEnd('/'), CurrentUrl?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase),
            };
            var url = p.Url;
            item.Click += (_, _) => _main.ApplyUrl(this, url);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "＋ 新增／管理網址…" };
        manage.Click += (_, _) => _main.OpenPresets(this);
        menu.Items.Add(manage);
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; _lastHot = DateTime.Now; };
        menu.IsOpen = true;
    }

    void CopyUrl()
    {
        var src = _web.CoreWebView2?.Source;
        if (string.IsNullOrEmpty(src)) return;
        try { Clipboard.SetText(src); } catch { }
    }

    void OpenInEdge() => OpenExternal(_web.CoreWebView2?.Source ?? Cfg.Url);

    static void OpenExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo("microsoft-edge:" + url) { UseShellExecute = true }); }
        catch { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }
    }

    public void SetStatus(CellStatus s)
    {
        Status = s;
        Brush b = s switch
        {
            CellStatus.Ok => new SolidColorBrush(Color.FromRgb(0x3C, 0xC8, 0x5A)),
            CellStatus.Loading => new SolidColorBrush(Color.FromRgb(0xF2, 0xC2, 0x30)),
            CellStatus.Error => new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x48)),
            _ => Brushes.Gray,
        };
        _dot.Foreground = b;
        _dot.ToolTip = s switch { CellStatus.Ok => "正常", CellStatus.Loading => "載入中", CellStatus.Error => "載入失敗或斷線", _ => "" };
        _strip.Background = _main.Cfg.Layout.StatusStrip ? b : Brushes.Transparent;
    }

    public void UpdateLabels()
    {
        var run = Clicker?.Running == true;
        _nameText.Text = (run ? (ClickRunner.Intervening ? "✋ " : "🖱▶ ") : "⠿ ") + Cfg.Name;
        _zoomText.Text = $"{Math.Round(Cfg.Zoom * 100)}%";
        var muted = _web.CoreWebView2?.IsMuted ?? Cfg.Muted;
        _muteText.Text = muted ? "🔇" : "🔊";
        _maxText.Text = _main.Cfg.Layout.Mode == "single" ? "⤡" : "⤢";
        _strip.Height = _main.Cfg.Layout.StatusStrip ? 2 : 0;
    }

    /// 被隱藏的格子（其他組、單格放大時的其他格）照常運作，但降低記憶體與更新頻率
    public void SetHidden(bool hidden)
    {
        if (hidden) { _labelPop.IsOpen = false; _countPop.IsOpen = false; }
        _hidden = hidden;
        Root.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (hidden) HideBar();
        ApplyHidden();
    }

    /// 網路限速：讓這格以為網路很慢，影片播放器多半會自己換低畫質（0＝不限）
    public async Task ApplyThrottle()
    {
        var core = _web.CoreWebView2;
        if (core == null) return;
        try
        {
            var kb = Math.Max(0, Cfg.ThrottleKBps);
            if (kb == 0 && !_throttled) return;
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            var down = kb > 0 ? kb * 1024 : -1;
            await core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
                $"{{\"offline\":false,\"latency\":0,\"downloadThroughput\":{down},\"uploadThroughput\":-1}}");
            _throttled = kb > 0;
        }
        catch (Exception ex) { Log.Write($"[{Id}] 限速設定失敗：{ex.Message}"); }
    }
    bool _throttled;

    public void RefreshMemoryMode() => ApplyHidden();

    // ---------------- 左上角編號
    const double LabelX = 10, LabelY = 34;   // 放在浮出工具列（上面 28px）下面，兩個不會疊在一起
    readonly Popup _labelPop;
    readonly TextBlock _labelText;
    double _labelW, _labelH;
    bool _suspended;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// WPF 的 Popup 預設蓋在所有程式最上面；改成只跟著 GridDeck，切到別的程式時就不會浮在別人上面
    static void NotTopmost(Popup p)
    {
        try
        {
            if (PresentationSource.FromVisual(p.Child) is HwndSource src)
                SetWindowPos(src.Handle, new IntPtr(-2) /*HWND_NOTOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /*NOSIZE|NOMOVE|NOACTIVATE*/);
        }
        catch { }
    }

    Rect LabelScreenRect()
    {
        var tl = Root.PointToScreen(new Point(LabelX, LabelY));
        var dpi = VisualTreeHelper.GetDpi(Root);
        var w = (_labelW > 0 ? _labelW : 40 + 24 * (Cfg.Label?.Length ?? 1)) * dpi.DpiScaleX;
        var h = (_labelH > 0 ? _labelH : 54) * dpi.DpiScaleY;
        var r = new Rect(tl.X, tl.Y, w, h);
        r.Inflate(10 * dpi.DpiScaleX, 10 * dpi.DpiScaleY);
        return r;
    }

    /// 每 0.12 秒由主視窗呼叫：有編號就顯示；滑鼠在編號上面就藏起來
    public void UpdateLabelOverlay(Point? cursorPx, bool allowed)
    {
        var text = (Cfg.Label ?? "").Trim();
        bool show = allowed && text.Length > 0 && !_suspended && IsVisibleCell;
        if (show && cursorPx.HasValue)
        {
            try { if (LabelScreenRect().Contains(cursorPx.Value)) show = false; } catch { show = false; }
        }
        if (_labelText.Text != text) _labelText.Text = text;
        if (_labelPop.IsOpen != show) _labelPop.IsOpen = show;
    }

    // ---------------- 右上角點擊計數器
    readonly Popup _countPop;
    readonly TextBlock _countText;
    readonly Button _countReset;
    double _countW;

    /// 自動點擊送出的次數。停止、暫停、換模式、換方案都繼續累加；關掉 GridDeck 或按「歸零」才變 0。到 99999 之後從 0 重來。
    public int ClickCount { get; private set; }

    public void AddCount()
    {
        ClickCount = ClickCount >= 99999 ? 0 : ClickCount + 1;
        _countText.Text = ClickCount.ToString("00000");
    }

    public void SetCount(int n)
    {
        ClickCount = Math.Clamp(n, 0, 99999);
        _countText.Text = ClickCount.ToString("00000");
    }

    public void ResetCount()
    {
        ClickCount = 0;
        _countText.Text = "00000";
        Log.Write($"[{Id}] 點擊次數歸零");
    }

    void PlaceCount()
    {
        var x = Math.Max(0, Root.ActualWidth - (_countW > 0 ? _countW : 170) - 10);
        _countPop.HorizontalOffset = x + 0.1;   // 先改一下再改回來，Popup 才會真的重新定位
        _countPop.HorizontalOffset = x;
    }

    /// 跟左上角編號一起，每 0.12 秒由主視窗呼叫（計數器滑鼠移上去不會消失）
    public void UpdateCountOverlay(bool allowed)
    {
        bool show = allowed && !_suspended && IsVisibleCell;
        if (_countPop.IsOpen != show) { _countPop.IsOpen = show; if (show) PlaceCount(); }
    }

    public void RepositionLabel()
    {
        if (_countPop.IsOpen) PlaceCount();
        if (!_labelPop.IsOpen) return;
        _labelPop.HorizontalOffset = LabelX + 0.1;
        _labelPop.HorizontalOffset = LabelX;
    }

    /// 視窗最大化／還原／全螢幕切換時，先把網頁畫面藏起來（不重畫），切完再一格一格放回來，
    /// 避免四格同時改大小把顯示卡驅動卡住（這台雙顯卡筆電整個黑掉的情況）。網頁照常在跑。
    public void SetSuspended(bool suspended)
    {
        try { _web.Visibility = suspended ? Visibility.Hidden : Visibility.Visible; } catch { }
        _suspended = suspended;
        if (suspended) { _labelPop.IsOpen = false; _countPop.IsOpen = false; }
    }

    void ApplyHidden()
    {
        try
        {
            if (_web.CoreWebView2 != null)
                _web.CoreWebView2.MemoryUsageTargetLevel = _hidden || _main.Cfg.LowMemory ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }
    }

    /// 設定改了：能直接套用的就套用（網址、名稱、縮放、靜音、自動重新整理）
    public void Update(CellConfig n)
    {
        var urlChanged = !string.Equals(n.Url, Cfg.Url, StringComparison.Ordinal);
        var throttleChanged = n.ThrottleKBps != Cfg.ThrottleKBps;
        Cfg = n;
        if (throttleChanged) _ = ApplyThrottle();
        ApplyHidden();
        ApplyZoom();
        SetMuted(n.Muted, false);
        SetupAutoRefresh();
        UpdateLabels();
        if (urlChanged) NavigateTo(n.Url);
    }

    // ---------------- 浮出工具列
    public bool BarHot => _dragging || _menuOpen || (_bar.IsOpen && _barBody.IsMouseOver);
    public bool IsVisibleCell => Root.Visibility == Visibility.Visible && Root.IsLoaded;

    public Rect ScreenRect()
    {
        var tl = Root.PointToScreen(new Point(0, 0));
        var br = Root.PointToScreen(new Point(Root.ActualWidth, Root.ActualHeight));
        return new Rect(tl, br);
    }

    public double HoverZonePx() => 36 * VisualTreeHelper.GetDpi(Root).DpiScaleY;

    public void ShowBar()
    {
        _lastHot = DateTime.Now;
        _barBody.Width = Math.Max(0, Root.ActualWidth);
        UpdateLabels();
        if (!_bar.IsOpen) { _bar.HorizontalOffset = 0; _bar.VerticalOffset = 0; _bar.IsOpen = true; }
    }

    public void HideBarSoon()
    {
        if (!_bar.IsOpen || BarHot) return;
        if ((DateTime.Now - _lastHot).TotalMilliseconds > 500) _bar.IsOpen = false;
    }

    public void HideBar()
    {
        if (_dragging || _menuOpen) return;
        _bar.IsOpen = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _refreshTimer.Stop(); _retryTimer.Stop();
        try { Clicker?.Stop(); Clicker?.HideMarkers(); } catch { }
        try { _labelPop.IsOpen = false; _countPop.IsOpen = false; } catch { }
        _bar.IsOpen = false;
        try { _web.Dispose(); } catch { }
    }
}
