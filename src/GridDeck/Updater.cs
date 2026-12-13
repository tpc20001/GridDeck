using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace GridDeck;

/// 「☁ 更新」：看 GitHub Releases 最新版，有新版就下載 zip、關掉程式、換檔、重開。
/// 設定（config.json）、登入資料（Profiles）、記錄、備份都不會被動到。
public static class Updater
{
    public record Release(Version Version, string Tag, string ZipUrl, string Notes);

    public static Version Current => typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0);

    static HttpClient Http()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("GridDeck/" + Current);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// 有新版回傳 Release，沒有回傳 null；連不上丟例外
    public static async Task<Release> CheckAsync(string repo)
    {
        using var http = Http();
        var json = await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        string zip = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.StartsWith("GridDeck", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            { zip = a.GetProperty("browser_download_url").GetString(); break; }
        }
        if (zip == null) return null;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return Normalize(v) > Normalize(Current) ? new Release(v, tag, zip, notes) : null;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// 下載並準備好換檔腳本，回傳腳本路徑。restart＝換完要不要自己重開。
    public static async Task<string> DownloadAndStageAsync(Release r, bool restart, IProgress<string> progress)
    {
        var work = Path.Combine(Path.GetTempPath(), "GridDeck_update");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        var zipPath = Path.Combine(work, "update.zip");

        progress?.Report("下載中…");
        using (var http = Http())
        using (var resp = await http.GetAsync(r.ZipUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(zipPath);
            var buf = new byte[1 << 16];
            long done = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0 && (DateTime.Now - last).TotalMilliseconds > 300)
                { progress?.Report($"下載中 {done * 100 / total}%"); last = DateTime.Now; }
            }
        }

        progress?.Report("解壓縮…");
        var unpack = Path.Combine(work, "new");
        ZipFile.ExtractToDirectory(zipPath, unpack);
        var exe = Directory.GetFiles(unpack, "GridDeck.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (exe == null) throw new Exception("更新包裡找不到 GridDeck.exe");
        var newDir = Path.GetDirectoryName(exe);
        var appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');

        // 等舊程式關掉 → 複製新檔（不動設定與登入資料）→ 重開
        int pid = Environment.ProcessId;
        var cmd = new StringBuilder();
        cmd.AppendLine("@echo off");
        cmd.AppendLine("chcp 65001 >nul");
        cmd.AppendLine(":wait");
        cmd.AppendLine($"tasklist /FI \"PID eq {pid}\" | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto wait)");
        cmd.AppendLine($"robocopy \"{newDir}\" \"{appDir}\" /E /R:5 /W:1 /XF config.json portable.txt vault.dat /XD Profiles logs backups >nul");
        if (restart) cmd.AppendLine($"start \"\" \"{Path.Combine(appDir, "GridDeck.exe")}\"");
        var cmdPath = Path.Combine(work, "update.cmd");
        File.WriteAllText(cmdPath, cmd.ToString(), new UTF8Encoding(false));

        Log.Write($"更新：{Current} → {r.Version}，已下載好");
        return cmdPath;
    }

    /// 執行換檔腳本（它會等 GridDeck 關掉才動手），呼叫完就關程式
    public static void Launch(string cmdPath)
    {
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmdPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }
}
