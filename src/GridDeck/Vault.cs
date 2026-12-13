using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GridDeck;

/// 一個帳號一列。備用碼另存成清單。
public class VaultAccount
{
    public string Service { get; set; } = "Google";
    public string Account { get; set; } = "";
    public string Password { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string RecoveryEmail { get; set; } = "";
    public string RecoveryPhone { get; set; } = "";
    public string TwoFA { get; set; } = "";
    public string CreatedWhen { get; set; } = "";
    public string OldPasswords { get; set; } = "";
    public string PasswordRule { get; set; } = "";
    public string LoggedInDevices { get; set; } = "";
    public string PasskeyDevices { get; set; } = "";
    public string Note { get; set; } = "";
    public string CellId { get; set; } = "";
    public List<string> BackupCodes { get; set; } = new();
    public string Updated { get; set; } = "";
}

public class VaultData
{
    public List<VaultAccount> Accounts { get; set; } = new();
}

/// 存在本機 vault.dat，用 Windows DPAPI（綁這台電腦的 Windows 帳號）加密。
/// 不寫進 config.json、不寫 LOG、不上傳。換一台電腦或換 Windows 帳號會解不開（正常）。
public static class VaultStore
{
    public static string FilePath => Path.Combine(ConfigStore.Dir, "vault.dat");
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GridDeck.vault.v1");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public enum LoadState { Ok, Empty, Unreadable }

    public static VaultData Load(out LoadState state)
    {
        state = LoadState.Empty;
        if (!File.Exists(FilePath)) return new VaultData();
        try
        {
            var enc = File.ReadAllBytes(FilePath);
            var plain = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
            var data = JsonSerializer.Deserialize<VaultData>(plain, Json) ?? new VaultData();
            data.Accounts ??= new();
            foreach (var a in data.Accounts) a.BackupCodes ??= new();
            state = LoadState.Ok;
            return data;
        }
        catch
        {
            // 解不開（多半是換了電腦／Windows 帳號）。不要蓋掉，先留著原檔。
            state = LoadState.Unreadable;
            return new VaultData();
        }
    }

    public static void Save(VaultData data)
    {
        Directory.CreateDirectory(ConfigStore.Dir);
        var plain = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        var enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, enc);
        File.Move(tmp, FilePath, true);
    }

    /// 解不開時，把原檔改名保留，避免被新資料蓋掉
    public static void BackupUnreadable()
    {
        try
        {
            if (File.Exists(FilePath))
                File.Move(FilePath, Path.Combine(ConfigStore.Dir, $"vault.broken-{DateTime.Now:yyyyMMdd-HHmmss}.dat"), true);
        }
        catch { }
    }

    /// 把整段貼上的備用碼拆成一組一組：照行與空白切開，去掉空白、連字號
    public static List<string> SplitBackupCodes(string pasted)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(pasted)) return list;
        foreach (var tok in pasted.Split(new[] { '\r', '\n', '\t', ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = tok.Replace("-", "").Replace(" ", "").Trim();
            if (clean.Length > 0) list.Add(clean);
        }
        return list;
    }
}
