using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace GridDeck;

public class AppConfig
{
    public LayoutConfig Layout { get; set; } = new();
    public string ActiveGroup { get; set; } = "all";
    public List<CellConfig> Cells { get; set; } = new();
    public WindowConfig Window { get; set; } = new();
    public bool HardwareDecode { get; set; } = true;
    /// 關閉顯示卡加速（畫面黑掉、整台卡死時開；改用 CPU 畫，要重開 GridDeck 才生效）
    public bool DisableGpu { get; set; }
    /// 省記憶體模式：每一格都請 WebView2 盡量少用記憶體（不用重開）
    public bool LowMemory { get; set; } = true;
    /// 縮小時照常跑：視窗縮到最小或被蓋住時，網頁不要變慢（遊戲、計時照常；代價是一樣吃電吃 CPU；重開生效）
    public bool KeepRunning { get; set; } = true;
    /// 「輪流點擊」用哪一種：deal＝🃏 發牌、turn＝🔁 一格一輪（選了只是選好，要按開始才跑）
    public string TurnMode { get; set; } = "deal";
    public HotkeyConfig Hotkeys { get; set; } = new();
    public UpdateConfig Update { get; set; } = new();
    /// 每一組（3060／1060／all…）各自記住自己的排法、行列
    public Dictionary<string, GroupView> GroupViews { get; set; } = new();
    /// 主控列「網址」下拉：常用網址，選一組就讓格子一起換過去
    public List<UrlPreset> UrlPresets { get; set; } = new();
    public string ActivePreset { get; set; } = "";
    /// 👥 帳號組：同樣這幾格，換一批帳號（身分＋編號）。切換時格子的網址、自動點擊設定都不變
    public List<AccountSet> AccountSets { get; set; } = new();
    public string ActiveAccountSet { get; set; } = "";

    // 之後幾期的欄位（actions、schedules、batch…）先原封不動保留
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
}

/// 自動點擊：一連串步驟，跑幾輪。
/// 上面這幾個欄位（Steps、Rounds…）是「目前使用中的方案」，執行就照它跑；
/// Schemes 存所有方案（方案一、方案二…），切換時把目前的存回去、再載入另一套。
public class ClickerConfig
{
    public List<ClickStep> Steps { get; set; } = new();
    /// 總共幾輪，0＝一直跑到按停止
    public int Rounds { get; set; }
    /// 每輪跑完再等幾秒
    public double RoundGap { get; set; }
    /// 每次點的位置隨機偏移幾像素（0＝不偏）
    public int JitterPx { get; set; }
    /// 每段等待時間隨機 ± 幾 %（0＝不隨機）
    public int JitterPct { get; set; }
    /// 所有存起來的方案
    public List<ClickScheme> Schemes { get; set; } = new();
    /// 目前使用中的方案名稱
    public string ActiveScheme { get; set; } = "";
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    [JsonIgnore] public ClickScheme Active => Schemes?.FirstOrDefault(x => x.Name == ActiveScheme);

    /// 第一次用：把現在這套變成「方案一」
    public void EnsureSchemes()
    {
        Steps ??= new();
        Schemes ??= new();
        Schemes.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Name));
        if (Schemes.Count == 0) { Schemes.Add(new ClickScheme { Name = "方案一" }); ActiveScheme = "方案一"; }
        if (Active == null) ActiveScheme = Schemes[0].Name;
        SyncActive();
    }

    /// 把目前使用中的設定存回它的方案
    public void SyncActive()
    {
        var a = Active;
        if (a == null) return;
        a.Steps = Steps; a.Rounds = Rounds; a.RoundGap = RoundGap; a.JitterPx = JitterPx; a.JitterPct = JitterPct;
    }

    /// 切到另一個方案（目前的先存好）
    public void Load(string name)
    {
        SyncActive();
        var s = Schemes.FirstOrDefault(x => x.Name == name);
        if (s == null) return;
        ActiveScheme = s.Name;
        Steps = s.Steps ??= new();
        Rounds = s.Rounds; RoundGap = s.RoundGap; JitterPx = s.JitterPx; JitterPct = s.JitterPct;
    }

    /// 目前這套另存一份（深拷貝）
    public ClickScheme Snapshot(string name) => new()
    {
        Name = name, Steps = (Steps ?? new()).Select(x => x.Clone()).ToList(),
        Rounds = Rounds, RoundGap = RoundGap, JitterPx = JitterPx, JitterPct = JitterPct,
    };

    /// 從別格複製來的方案：同名的蓋掉，沒有就新增，並切到它
    public void ImportScheme(ClickScheme s)
    {
        EnsureSchemes();
        var copy = s.Clone();
        Schemes.RemoveAll(x => x.Name == copy.Name);
        Schemes.Add(copy);
        ActiveScheme = copy.Name;
        Steps = copy.Steps; Rounds = copy.Rounds; RoundGap = copy.RoundGap; JitterPx = copy.JitterPx; JitterPct = copy.JitterPct;
    }

    public ClickerConfig Clone()
    {
        SyncActive();
        var c = new ClickerConfig
        {
            Steps = (Steps ?? new()).Select(x => x.Clone()).ToList(),
            Rounds = Rounds, RoundGap = RoundGap, JitterPx = JitterPx, JitterPct = JitterPct,
            Schemes = (Schemes ?? new()).Select(x => x.Clone()).ToList(),
            ActiveScheme = ActiveScheme,
        };
        if (c.Active != null) c.Active.Steps = c.Steps;   // 使用中的方案跟上面同一份
        return c;
    }
}

/// 一套點擊設定（方案）
public class ClickScheme
{
    public string Name { get; set; } = "";
    public List<ClickStep> Steps { get; set; } = new();
    public int Rounds { get; set; }
    public double RoundGap { get; set; }
    public int JitterPx { get; set; }
    public int JitterPct { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    public ClickScheme Clone() => new()
    {
        Name = Name, Steps = (Steps ?? new()).Select(x => x.Clone()).ToList(),
        Rounds = Rounds, RoundGap = RoundGap, JitterPx = JitterPx, JitterPct = JitterPct,
    };
}

public class ClickStep : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    void On(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new(n)); }

    public string Name { get; set; } = "";

    double _dx = 100, _dy = 100;
    /// 從格子右下角算：離右邊幾像素、離下面幾像素（視窗怎麼拉都跟著右下角）
    public double Dx { get => _dx; set { _dx = value; On(nameof(Dx)); } }
    public double Dy { get => _dy; set { _dy = value; On(nameof(Dy)); } }

    string _mode = "click";
    /// click 單擊、double 雙擊、repeat 連點、hold 長按
    public string Mode { get => _mode; set { _mode = value; On(nameof(Mode)); } }

    string _button = "left", _key = "";
    /// 按什麼：left 左鍵、right 右鍵、middle 中鍵、key 鍵盤按鍵（存檔用，畫面用 Input）
    public string Button { get => _button; set { _button = value; On(nameof(Button), nameof(Input), nameof(IsKey)); } }
    /// 鍵盤按鍵（Button＝key 時）
    public string Key { get => _key; set { _key = value; On(nameof(Key), nameof(Input)); } }

    /// 畫面上的「按什麼」只有一個選單：left／right／middle，或 key:A 這種鍵盤按鍵。只能選一個。
    [JsonIgnore]
    public string Input
    {
        get => _button == "key" ? "key:" + (_key ?? "") : _button;
        set
        {
            if (value != null && value.StartsWith("key:")) { _key = value[4..]; _button = "key"; }
            else { _button = string.IsNullOrEmpty(value) ? "left" : value; _key = ""; }
            On(nameof(Button), nameof(Key), nameof(Input), nameof(IsKey));
        }
    }
    [JsonIgnore] public bool IsKey => _button == "key";

    /// 這步開始前先等幾秒
    public double PreDelay { get; set; }
    /// 連點次數（repeat 用）
    public int Count { get; set; } = 10;
    /// 連點間隔（存成毫秒，畫面用秒 IntervalSec）
    public int IntervalMs { get; set; } = 300;
    /// 長按多久（存成毫秒，畫面用秒 HoldSec）
    public int HoldMs { get; set; } = 500;
    [JsonIgnore] public double IntervalSec { get => IntervalMs / 1000.0; set => IntervalMs = (int)Math.Round(Math.Max(0.01, value) * 1000); }
    [JsonIgnore] public double HoldSec { get => HoldMs / 1000.0; set => HoldMs = (int)Math.Round(Math.Max(0.01, value) * 1000); }
    /// 點完再等幾秒才做下一步
    public double PostDelay { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    public ClickStep Clone() => new()
    {
        Name = Name, Dx = Dx, Dy = Dy, Mode = Mode, Button = Button, Key = Key, PreDelay = PreDelay, Count = Count,
        IntervalMs = IntervalMs, HoldMs = HoldMs, PostDelay = PostDelay, Enabled = Enabled,
    };
}

public class AccountSet
{
    public string Name { get; set; } = "";
    public List<AccountSlot> Slots { get; set; } = new();
}

/// 帳號組裡的一格：哪一格（CellId）用哪個身分、左上角編號寫什麼
public class AccountSlot
{
    public string CellId { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Label { get; set; } = "";
}

public class UrlPreset
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
}

public class GroupView
{
    public string Mode { get; set; }
    public int Cols { get; set; }
    public int Rows { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
}

public class LayoutConfig
{
    /// grid（田字形）、columns（直式並列）、rows（橫式疊排）、single（單格放大）
    public string Mode { get; set; } = "columns";
    public List<string> Order { get; set; } = new();
    public List<double> Widths { get; set; } = new();
    public List<double> Heights { get; set; } = new();
    public List<double> GridCols { get; set; } = new();
    public List<double> GridRows { get; set; } = new();
    /// 田字形時指定幾行幾列，0＝自動（照格數算）
    public int Cols { get; set; }
    public int Rows { get; set; }
    public int Gap { get; set; } = 1;
    public string GapColor { get; set; } = "#3A3A3A";
    public string SingleId { get; set; }
    public string PrevMode { get; set; }
    public bool BarCollapsed { get; set; }
    public bool StatusStrip { get; set; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
}

public class CellConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public List<string> Group { get; set; } = new();
    public double Zoom { get; set; } = 1.0;
    public string Profile { get; set; } = "";
    public bool AutoPauseMedia { get; set; }
    public bool Muted { get; set; }
    public double AutoRefreshMinutes { get; set; }
    public int RetrySeconds { get; set; } = 15;
    /// window（WebView2 小視窗，Google 登入用這個最穩）、external（外部 Edge）、same（在這格開）、block（擋掉）
    public string Popup { get; set; } = "window";
    public bool Enabled { get; set; } = true;
    /// 主控列「網址」下拉換網址時，這格要不要跟著換
    public bool FollowPreset { get; set; } = true;
    /// 這格的網路限速（KB/s），0＝不限。網速變慢時，多數影片播放器會自己換低畫質
    public int ThrottleKBps { get; set; }
    /// 浮在格子左上角的大字編號（例如 001），滑鼠移過去會暫時消失
    public string Label { get; set; } = "";
    /// 這格的自動點擊腳本
    public ClickerConfig Clicker { get; set; } = new();
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    public CellConfig Clone()
    {
        var c = (CellConfig)MemberwiseClone();
        c.Group = new List<string>(Group ?? new());
        c.Clicker = Clicker?.Clone() ?? new();
        return c;
    }
}

public class WindowConfig
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
}

public class UpdateConfig
{
    /// 更新包放在哪個 GitHub repo（要是公開的，程式才下載得到）
    public string Repo { get; set; } = "tpc20001/GridDeck";
    /// ask：有新版時主控列出現「☁ 有新版」，按一下更新並重開；auto：自動下載，關掉程式時換成新版；off：不檢查
    public string Mode { get; set; } = "ask";
    public double CheckEveryHours { get; set; } = 6;
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
}

public class HotkeyConfig
{
    public string RefreshAll { get; set; } = "Ctrl+Shift+R";
    public string ForceRefreshAll { get; set; } = "Ctrl+Shift+F5";
    public string Fullscreen { get; set; } = "F11";
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
}

public static class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 中文直接寫，人看得懂
    };

    public static string ExeDir => AppContext.BaseDirectory;
    public static string Dir { get; private set; }
    public static string FilePath => Path.Combine(Dir, "config.json");
    public static string ProfilesDir => Path.Combine(Dir, "Profiles");
    public static string LogDir => Path.Combine(Dir, "logs");
    public static string BackupDir => Path.Combine(Dir, "backups");

    static DateTime _lastBackup = DateTime.MinValue;

    /// exe 旁邊有 config.json（或 portable.txt）就是隨身碟模式，全部放 exe 旁邊；否則放 %AppData%\GridDeck
    public static void ResolveDir()
    {
        if (File.Exists(Path.Combine(ExeDir, "config.json")) || File.Exists(Path.Combine(ExeDir, "portable.txt")))
            Dir = ExeDir;
        else
            Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GridDeck");
        Directory.CreateDirectory(Dir);
    }

    public static AppConfig Load()
    {
        if (Dir == null) ResolveDir();
        if (!File.Exists(FilePath))
        {
            var example = Path.Combine(ExeDir, "config.example.json");
            if (File.Exists(example)) File.Copy(example, FilePath);
            else { var d = Default(); Write(d); return d; }
        }
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json) ?? Default();
            Normalize(cfg);
            return cfg;
        }
        catch (Exception ex)
        {
            var broken = Path.Combine(Dir, $"config.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(FilePath, broken, true); } catch { }
            MessageBox.Show($"config.json 格式有錯，先用備份或預設值開啟。\n壞掉的檔案另存為：\n{broken}\n\n錯誤：{ex.Message}", "GridDeck");
            Log.Write($"config.json 讀取失敗：{ex.Message}");
            var fromBackup = LatestBackup();
            if (fromBackup != null) { Normalize(fromBackup); return fromBackup; }
            return Default();
        }
    }

    static AppConfig LatestBackup()
    {
        try
        {
            if (!Directory.Exists(BackupDir)) return null;
            foreach (var f in Directory.GetFiles(BackupDir, "config_*.json").OrderByDescending(x => x))
            {
                try { return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(f), Json); } catch { }
            }
        }
        catch { }
        return null;
    }

    public static void Normalize(AppConfig cfg)
    {
        cfg.Layout ??= new();
        cfg.Cells ??= new();
        cfg.Window ??= new();
        cfg.Hotkeys ??= new();
        cfg.Update ??= new();
        cfg.GroupViews ??= new(StringComparer.OrdinalIgnoreCase);
        cfg.UrlPresets ??= new();
        cfg.UrlPresets.RemoveAll(p => p == null);
        cfg.AccountSets ??= new();
        cfg.AccountSets.RemoveAll(a => a == null || string.IsNullOrWhiteSpace(a.Name));
        foreach (var a in cfg.AccountSets) { a.Slots ??= new(); a.Slots.RemoveAll(x => x == null); }
        cfg.ActiveAccountSet ??= "";
        cfg.Layout.Order ??= new();
        cfg.Layout.Widths ??= new(); cfg.Layout.Heights ??= new();
        cfg.Layout.GridCols ??= new(); cfg.Layout.GridRows ??= new();
        if (string.IsNullOrWhiteSpace(cfg.ActiveGroup)) cfg.ActiveGroup = "all";
        cfg.Layout.Gap = Math.Clamp(cfg.Layout.Gap, 0, 6);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int n = 1;
        foreach (var c in cfg.Cells)
        {
            if (string.IsNullOrWhiteSpace(c.Id)) c.Id = "cell" + n;
            while (!seen.Add(c.Id)) c.Id = c.Id + "_" + (++n);
            n++;
            c.Group ??= new();
            if (string.IsNullOrWhiteSpace(c.Name)) c.Name = c.Id;
            if (string.IsNullOrWhiteSpace(c.Profile)) c.Profile = c.Id;
            if (c.Zoom <= 0) c.Zoom = 1;
            c.Zoom = Math.Clamp(c.Zoom, 0.25, 5.0);
            if (string.IsNullOrWhiteSpace(c.Popup)) c.Popup = "window";
            c.Clicker ??= new();
            c.Clicker.Steps ??= new();
            c.Clicker.Steps.RemoveAll(x => x == null);
            c.Clicker.EnsureSchemes();
        }
    }

    public static AppConfig Default()
    {
        var cfg = new AppConfig();
        for (int i = 1; i <= 4; i++)
            cfg.Cells.Add(new CellConfig { Id = "cell" + i, Name = "格子 " + i, Url = "", Profile = "cell" + i });
        Normalize(cfg);
        return cfg;
    }

    public static void Save(AppConfig cfg)
    {
        try
        {
            if (File.Exists(FilePath) && (DateTime.Now - _lastBackup).TotalSeconds > 60)
            {
                Directory.CreateDirectory(BackupDir);
                File.Copy(FilePath, Path.Combine(BackupDir, $"config_{DateTime.Now:yyyyMMdd_HHmmss}.json"), true);
                _lastBackup = DateTime.Now;
                foreach (var old in Directory.GetFiles(BackupDir, "config_*.json").OrderByDescending(x => x).Skip(5))
                    File.Delete(old);
            }
            Write(cfg);
        }
        catch (Exception ex) { Log.Write($"設定存檔失敗：{ex.Message}"); }
    }

    static void Write(AppConfig cfg)
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, Json));
        File.Move(tmp, FilePath, true);
    }
}
