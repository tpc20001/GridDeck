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
    public HotkeyConfig Hotkeys { get; set; } = new();
    public UpdateConfig Update { get; set; } = new();
    /// 每一組（3060／1060／all…）各自記住自己的排法、行列
    public Dictionary<string, GroupView> GroupViews { get; set; } = new();
    /// 主控列「網址」下拉：常用網址，選一組就讓格子一起換過去
    public List<UrlPreset> UrlPresets { get; set; } = new();
    public string ActivePreset { get; set; } = "";

    // 之後幾期的欄位（actions、schedules、batch…）先原封不動保留
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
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
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    public CellConfig Clone()
    {
        var c = (CellConfig)MemberwiseClone();
        c.Group = new List<string>(Group ?? new());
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
