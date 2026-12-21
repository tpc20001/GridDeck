using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GridDeck;

/// 一格的自動點擊。
/// 點擊和按鍵用 WebView2 的 DevTools 直接送進這格網頁（Input.dispatchMouseEvent／dispatchKeyEvent），
/// 不會移動實體滑鼠、不搶焦點、不經過 Windows 輸入法（中文模式也不會卡住）。四格各跑各的。
/// 位置存成「離格子右下角多遠」，視窗怎麼拉都跟著右下角。
public sealed class ClickRunner
{
    /// Ctrl+G 介入中：全部暫停，你的滑鼠可以操作
    public static bool Intervening { get; set; }

    readonly Cell _cell;
    readonly Random _rnd = new();
    CancellationTokenSource _cts;
    public bool Running => _cts != null;
    public int Round { get; private set; }
    DateTime _startedAt;
    double _pausedSec;
    /// 跑了多久（不算 Ctrl+G 介入暫停的時間）
    public double ElapsedSec => Running ? Math.Max(0, (DateTime.Now - _startedAt).TotalSeconds - _pausedSec) : 0;

    /// 估算一輪要幾秒（照設定算，不含隨機；按一下／長按本身很快，忽略不計）
    public static double EstimateRoundSec(ClickerConfig c)
    {
        double t = 0;
        foreach (var s in c?.Steps ?? new())
        {
            if (!s.Enabled) continue;
            t += Math.Max(0, s.PreDelay) + Math.Max(0, s.PostDelay);
            t += s.Mode switch
            {
                "repeat" => Math.Max(1, s.Count) * Math.Max(0.01, s.IntervalSec),
                "hold" => Math.Max(0.01, s.HoldSec),
                "double" => 0.06,
                _ => 0,
            };
        }
        return t;
    }

    /// 全部要幾秒；輪數 0（一直跑）回傳 -1。最後一輪跑完就停，所以輪間等待少一次。
    public static double EstimateTotalSec(ClickerConfig c)
    {
        if (c == null || c.Rounds <= 0) return -1;
        return EstimateRoundSec(c) * c.Rounds + Math.Max(0, c.RoundGap) * (c.Rounds - 1);
    }

    public static string Fmt(double sec)
    {
        if (sec < 0) return "—";
        var ts = TimeSpan.FromSeconds(Math.Round(sec));
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours} 小時 {ts.Minutes} 分 {ts.Seconds} 秒";
        if (ts.TotalMinutes >= 1) return $"{ts.Minutes} 分 {ts.Seconds} 秒";
        return $"{ts.Seconds} 秒";
    }
    public string Now { get; private set; } = "";
    public event Action StateChanged;

    public ClickRunner(Cell cell)
    {
        _cell = cell;
        _cell.Root.SizeChanged += (_, _) => RepositionMarkers();
    }

    ClickerConfig Cfg => _cell.Cfg.Clicker ??= new();
    public string CellId => _cell.Cfg.Label is { Length: > 0 } l ? l : _cell.Id;

    // ================================================================ 執行
    public async void Start()
    {
        if (Running) return;
        if (!Cfg.Steps.Any(s => s.Enabled)) { MessageBox.Show("這格還沒有任何步驟。按 🖱 新增步驟。", "GridDeck 自動點擊"); return; }
        if (!_cell.Ready) { MessageBox.Show("這格的網頁還沒載入好。", "GridDeck 自動點擊"); return; }
        var cts = _cts = new CancellationTokenSource();
        _cell.SetInputLocked(!Intervening);
        Round = 0;
        _startedAt = DateTime.Now; _pausedSec = 0;
        StateChanged?.Invoke();
        Log.Write($"[{_cell.Id}] 自動點擊開始");
        try
        {
            while (!cts.IsCancellationRequested)
            {
                await ClickDealer.WaitRoundTurn(this, cts.Token);   // 一格一輪：輪到才開始
                Round++;
                foreach (var step in Cfg.Steps.ToList())   // 每輪重抓，跑的時候改設定也會生效
                {
                    if (!step.Enabled) continue;
                    var label = string.IsNullOrWhiteSpace(step.Name) ? $"第 {Cfg.Steps.IndexOf(step) + 1} 步" : step.Name;
                    Now = $"{label}：等待"; StateChanged?.Invoke();
                    await Wait(step.PreDelay, cts.Token);
                    Now = $"{label}：執行"; StateChanged?.Invoke();
                    await DoStep(step, cts.Token);
                    Now = $"{label}：點完等待"; StateChanged?.Invoke();
                    await Wait(step.PostDelay, cts.Token);
                }
                ClickDealer.RoundDone(this);
                if (Cfg.Rounds > 0 && Round >= Cfg.Rounds) break;
                Now = "輪間等待"; StateChanged?.Invoke();
                await Wait(Cfg.RoundGap, cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Write($"[{_cell.Id}] 自動點擊錯誤：{ex.Message}"); }
        finally
        {
            if (_cts == cts) { _cts = null; }
            ClickDealer.Leave(this);
            cts.Dispose();
            _cell.SetInputLocked(false);
            Now = "";
            Log.Write($"[{_cell.Id}] 自動點擊停止（跑了 {Round} 輪）");
            StateChanged?.Invoke();
        }
    }

    public void Stop() => _cts?.Cancel();

    /// 等幾秒；介入中（Ctrl+G）時間暫停不算
    async Task Wait(double seconds, CancellationToken ct)
    {
        double ms = Math.Max(0, seconds) * 1000 * JitterFactor();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!Intervening)
            {
                if (ms <= 0) return;
                var slice = Math.Min(50, ms);
                await Task.Delay(TimeSpan.FromMilliseconds(slice), ct);
                ms -= slice;
            }
            else { await Task.Delay(100, ct); _pausedSec += 0.1; }
        }
    }

    async Task WaitMs(int ms, CancellationToken ct) => await Wait(ms / 1000.0, ct);

    double JitterFactor()
    {
        var p = Math.Clamp(Cfg.JitterPct, 0, 90);
        return p == 0 ? 1 : 1 + (_rnd.NextDouble() * 2 - 1) * p / 100.0;
    }

    double _dealGap = 0.3;

    async Task DoStep(ClickStep s, CancellationToken ct)
    {
        await Wait(0, ct);   // 介入中就在這裡等
        _dealGap = s.Mode == "repeat" ? s.IntervalSec : 0.3;
        bool key = s.Button == "key";
        switch (s.Mode)
        {
            case "double":
                if (key) { await SendKey(s, ct); await WaitMs(60, ct); await SendKey(s, ct); }
                else await SendMouse(s, 2, 0, ct);
                break;
            case "repeat":
                for (int i = 0; i < Math.Max(1, s.Count); i++)
                {
                    if (key) await SendKey(s, ct); else await SendMouse(s, 1, 0, ct);
                    if (!(ClickDealer.On && ClickDealer.Mode == ClickDealer.Kind.Deal && ClickDealer.Has(this)))
                        await WaitMs(Math.Max(10, s.IntervalMs), ct);   // 發牌時由輪流那邊控制節奏
                }
                break;
            case "hold":
                if (key) await SendKey(s, ct, Math.Max(10, s.HoldMs)); else await SendMouse(s, 1, Math.Max(10, s.HoldMs), ct);
                break;
            default:
                if (key) await SendKey(s, ct); else await SendMouse(s, 1, 0, ct);
                break;
        }
    }

    // ---------------------------------------------------------------- 送滑鼠
    (double x, double y) PagePoint(ClickStep s)
    {
        var w = _cell.WebWidth; var h = _cell.WebHeight;
        var z = Math.Max(0.1, _cell.Cfg.Zoom);
        double jx = 0, jy = 0;
        if (Cfg.JitterPx > 0) { jx = _rnd.Next(-Cfg.JitterPx, Cfg.JitterPx + 1); jy = _rnd.Next(-Cfg.JitterPx, Cfg.JitterPx + 1); }
        var x = Math.Clamp(w - s.Dx + jx, 0, Math.Max(0, w - 1));
        var y = Math.Clamp(h - s.Dy + jy, 0, Math.Max(0, h - 1));
        return (x / z, y / z);   // 格子裡的像素 → 網頁的 CSS 像素（有縮放要換算）
    }

    async Task SendMouse(ClickStep s, int clickCount, int holdMs, CancellationToken ct)
    {
        await ClickDealer.WaitTurn(this, _dealGap, ct);   // 輪流點擊時：輪到這格才點
        var (x, y) = PagePoint(s);
        var btn = s.Button switch { "right" => "right", "middle" => "middle", _ => "left" };
        int bits = btn switch { "right" => 2, "middle" => 4, _ => 1 };
        await Cdp("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y, button = "none", buttons = 0 });
        await Cdp("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = btn, buttons = bits, clickCount });
        _cell.AddCount();
        if (holdMs > 0) await WaitMs(holdMs, ct);
        await Cdp("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = btn, buttons = 0, clickCount });
    }

    // ---------------------------------------------------------------- 送按鍵（不經過輸入法）
    async Task SendKey(ClickStep s, CancellationToken ct, int holdMs = 0)
    {
        await ClickDealer.WaitTurn(this, _dealGap, ct);
        var k = KeyInfo(s.Key);
        if (k == null) { Log.Write($"[{_cell.Id}] 不認得的按鍵「{s.Key}」"); return; }
        var down = new Dictionary<string, object>
        {
            ["type"] = k.Value.text != null ? "keyDown" : "rawKeyDown",
            ["key"] = k.Value.key, ["code"] = k.Value.code,
            ["windowsVirtualKeyCode"] = k.Value.vk, ["nativeVirtualKeyCode"] = k.Value.vk,
        };
        if (k.Value.text != null) { down["text"] = k.Value.text; down["unmodifiedText"] = k.Value.text; }
        await Cdp("Input.dispatchKeyEvent", down);
        _cell.AddCount();
        if (holdMs > 0) await WaitMs(holdMs, ct);
        await Cdp("Input.dispatchKeyEvent", new Dictionary<string, object>
        {
            ["type"] = "keyUp", ["key"] = k.Value.key, ["code"] = k.Value.code,
            ["windowsVirtualKeyCode"] = k.Value.vk, ["nativeVirtualKeyCode"] = k.Value.vk,
        });
    }

    public static readonly string[] KeyNames =
        "A B C D E F G H I J K L M N O P Q R S T U V W X Y Z 0 1 2 3 4 5 6 7 8 9 Space Enter Esc Tab Backspace Up Down Left Right F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12"
        .Split(' ');

    static (string key, string code, int vk, string text)? KeyInfo(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 1)
        {
            char c = char.ToUpperInvariant(name[0]);
            if (c >= 'A' && c <= 'Z') { var l = char.ToLowerInvariant(c).ToString(); return (l, "Key" + c, c, l); }
            if (c >= '0' && c <= '9') return (c.ToString(), "Digit" + c, c, c.ToString());
        }
        switch (name.ToLowerInvariant())
        {
            case "space": case "空白": return (" ", "Space", 32, " ");
            case "enter": return ("Enter", "Enter", 13, "\r");
            case "esc": case "escape": return ("Escape", "Escape", 27, null);
            case "tab": return ("Tab", "Tab", 9, null);
            case "backspace": return ("Backspace", "Backspace", 8, null);
            case "up": return ("ArrowUp", "ArrowUp", 38, null);
            case "down": return ("ArrowDown", "ArrowDown", 40, null);
            case "left": return ("ArrowLeft", "ArrowLeft", 37, null);
            case "right": return ("ArrowRight", "ArrowRight", 39, null);
        }
        if (name.Length >= 2 && (name[0] == 'F' || name[0] == 'f') && int.TryParse(name[1..], out var fn) && fn >= 1 && fn <= 12)
            return ("F" + fn, "F" + fn, 111 + fn, null);
        return null;
    }

    async Task Cdp(string method, object args)
    {
        var core = _cell.Core;
        if (core == null) return;
        await core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args));
    }

    // ================================================================ 位置圓點（設定時顯示，可拖曳）
    readonly List<Popup> _markers = new();
    Action _onMoved;
    int _highlight = -1;

    public void ShowMarkers(Action onMoved)
    {
        _onMoved = onMoved;
        HideMarkers();
        var steps = Cfg.Steps;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            bool isKey = step.Button == "key";
            var text = new TextBlock
            {
                Text = (i + 1).ToString() + (isKey ? "⌨" : ""),
                Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var dot = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(i == _highlight ? Color.FromArgb(0xE0, 0x2E, 0x7D, 0x32) : Color.FromArgb(0xD0, 0xE5, 0x48, 0x48)),
                BorderBrush = Brushes.White, BorderThickness = new Thickness(2),
                Child = text, Cursor = Cursors.SizeAll,
                ToolTip = isKey ? $"第 {i + 1} 步（鍵盤 {step.Key}，位置不影響）" : $"第 {i + 1} 步：按住拖到要點的地方",
                Opacity = step.Enabled ? 1 : 0.45,
            };
            var pop = new Popup
            {
                Child = dot, AllowsTransparency = true, PlacementTarget = _cell.Root,
                Placement = PlacementMode.Relative, StaysOpen = true, Focusable = false,
            };
            bool drag = false;
            dot.MouseLeftButtonDown += (_, e) => { drag = true; dot.CaptureMouse(); e.Handled = true; };
            dot.MouseMove += (_, e) =>
            {
                if (!drag) return;
                var p = e.GetPosition(_cell.Root);
                step.Dx = Math.Round(Math.Clamp(_cell.Root.ActualWidth - p.X, 0, _cell.Root.ActualWidth), 1);
                step.Dy = Math.Round(Math.Clamp(_cell.Root.ActualHeight - p.Y, 0, _cell.Root.ActualHeight), 1);
                Place(pop, step);
            };
            dot.MouseLeftButtonUp += (_, _) => { if (!drag) return; drag = false; dot.ReleaseMouseCapture(); _onMoved?.Invoke(); };
            _markers.Add(pop);
            Place(pop, step);
            pop.IsOpen = _cell.IsVisibleCell;
        }
    }

    public void Highlight(int index)
    {
        if (_highlight == index) return;
        _highlight = index;
        if (_markers.Count > 0) ShowMarkers(_onMoved);
    }

    void Place(Popup pop, ClickStep s)
    {
        // 右下角當原點：離右邊 Dx、離下面 Dy
        pop.HorizontalOffset = _cell.Root.ActualWidth - s.Dx - 13;
        pop.VerticalOffset = _cell.Root.ActualHeight - s.Dy - 13;
    }

    public void HideMarkers()
    {
        foreach (var p in _markers) p.IsOpen = false;
        _markers.Clear();
    }

    /// 視窗移動或格子大小改變時，圓點重新對齊右下角
    public void RepositionMarkers()
    {
        var steps = Cfg.Steps;
        for (int i = 0; i < _markers.Count && i < steps.Count; i++)
        {
            var pop = _markers[i];
            pop.IsOpen = _cell.IsVisibleCell;
            Place(pop, steps[i]);
            pop.HorizontalOffset += 0.1; pop.HorizontalOffset -= 0.1;   // 逼 Popup 重新定位
        }
    }

    public bool MarkersShown => _markers.Count > 0;
}

/// 輪流點擊：參加的格子排成一圈，同一時間只有一格在點，避免四個帳號同時點被遊戲吃掉。
/// Deal（🃏 發牌）：一下一下輪流。每格自己的「連點間隔」不變（填 0.8＝每格每 0.8 秒一下），
///   全場間隔＝間隔 ÷ 格數（四格就是每 0.2 秒一下），輪一圈回來剛好 0.8 秒。
/// Turn（🔁 一格一輪）：第一格跑完一輪，換第二格跑一輪…，照各格的輪數一直輪下去。
public static class ClickDealer
{
    public enum Kind { Deal, Turn }
    public static bool On { get; private set; }
    public static Kind Mode { get; private set; }
    static readonly List<ClickRunner> Order = new();
    static readonly Dictionary<ClickRunner, (TaskCompletionSource<bool> tcs, double gap)> Waiting = new();
    static int _next;
    static DateTime _last = DateTime.MinValue;
    static readonly Dictionary<ClickRunner, DateTime> LastFor = new();   // 每格上次點的時間（每格自己的間隔不能被縮短）
    static System.Windows.Threading.DispatcherTimer _timer;

    public static void Begin(IEnumerable<ClickRunner> order, Kind kind)
    {
        End();
        Order.AddRange(order);
        Shuffle(null);   // 每次按開始都打亂順序，不會老是第一格先跑
        Mode = kind;
        _next = 0; _last = DateTime.MinValue;
        LastFor.Clear();
        On = Order.Count > 0;
        _timer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        _timer.Tick -= Tick; _timer.Tick += Tick;
        if (On) _timer.Start();
    }

    public static bool Has(ClickRunner r) => On && Order.Contains(r);

    static Task Enqueue(ClickRunner r, double gap, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Waiting[r] = (tcs, gap);
        ct.Register(() => { Waiting.Remove(r); tcs.TrySetCanceled(); });
        return tcs.Task;
    }

    /// 🃏 發牌：每點一下之前呼叫，輪到這格才放行
    public static Task WaitTurn(ClickRunner r, double cellGapSec, CancellationToken ct)
    {
        if (!Has(r) || Mode != Kind.Deal) return Task.CompletedTask;
        return Enqueue(r, Math.Max(0.02, cellGapSec), ct);
    }

    /// 🔁 一格一輪：每一輪開始前呼叫，輪到這格才開始這一輪
    public static Task WaitRoundTurn(ClickRunner r, CancellationToken ct)
    {
        if (!Has(r) || Mode != Kind.Turn) return Task.CompletedTask;
        if (Order[_next] == r) return Task.CompletedTask;
        return Enqueue(r, 0, ct);
    }

    /// 🔁 一格一輪：這格跑完一輪，換下一格
    public static void RoundDone(ClickRunner r)
    {
        if (!Has(r) || Mode != Kind.Turn) return;
        if (Order[_next] != r) return;
        _next++;
        if (_next >= Order.Count)
        {
            _next = 0;
            Shuffle(r);   // 每一圈（每格都跑到一次）重新打亂順序；剛跑完的這格不會排第一個
        }
    }

    static readonly Random Rnd = new();

    /// 打亂輪流順序。lastRan：上一圈最後跑的那格，不要讓它排在新一圈的第一個（避免連跑兩輪）
    static void Shuffle(ClickRunner lastRan)
    {
        for (int i = Order.Count - 1; i > 0; i--)
        {
            int j = Rnd.Next(i + 1);
            (Order[i], Order[j]) = (Order[j], Order[i]);
        }
        if (lastRan != null && Order.Count > 1 && Order[0] == lastRan)
        {
            int j = 1 + Rnd.Next(Order.Count - 1);
            (Order[0], Order[j]) = (Order[j], Order[0]);
        }
        Log.Write("輪流順序：" + string.Join("、", Order.Select(o => o.CellId)));
    }

    /// 某格停了就退出這一圈；全部退出就結束
    public static void Leave(ClickRunner r)
    {
        if (Waiting.TryGetValue(r, out var w)) { Waiting.Remove(r); w.tcs.TrySetResult(true); }
        int i = Order.IndexOf(r);
        if (i >= 0) { Order.RemoveAt(i); if (_next > i) _next--; if (Order.Count > 0) _next %= Order.Count; else _next = 0; }
        if (Order.Count == 0) End();
    }

    public static void End()
    {
        On = false;
        _timer?.Stop();
        foreach (var w in Waiting.Values.ToList()) w.tcs.TrySetResult(true);
        Waiting.Clear();
        Order.Clear();
        LastFor.Clear();
    }

    static void Tick(object s, EventArgs e)
    {
        if (!On || ClickRunner.Intervening || Waiting.Count == 0 || Order.Count == 0) return;
        if (Mode == Kind.Turn)
        {
            var cur = Order[_next % Order.Count];
            if (Waiting.TryGetValue(cur, out var w)) { Waiting.Remove(cur); w.tcs.TrySetResult(true); }
            return;
        }
        // 🃏 發牌：從輪到的那格開始找；正在「點完等」之類的格子先跳過，輪下一格
        for (int k = 0; k < Order.Count; k++)
        {
            int i = (_next + k) % Order.Count;
            var r = Order[i];
            if (!Waiting.TryGetValue(r, out var w)) continue;
            var globalGap = w.gap / Order.Count;   // 每格 0.8 秒、四格 → 全場每 0.2 秒一下
            if ((DateTime.Now - _last).TotalSeconds < globalGap) return;
            if (LastFor.TryGetValue(r, out var lf) && (DateTime.Now - lf).TotalSeconds < w.gap) continue;   // 這格自己還沒到 0.8 秒，先換別格
            Waiting.Remove(r);
            _last = DateTime.Now;
            LastFor[r] = _last;
            _next = (i + 1) % Order.Count;
            w.tcs.TrySetResult(true);
            return;
        }
    }
}
