using System.IO;

namespace GridDeck;

/// 記錄只寫「哪一格、發生什麼事」。網址一律去掉 ?參數 和 #片段，不寫 PIN、密碼、cookie、token。
public static class Log
{
    static readonly object Gate = new();

    public static void Cleanup()
    {
        try
        {
            if (!Directory.Exists(ConfigStore.LogDir)) return;
            foreach (var f in Directory.GetFiles(ConfigStore.LogDir, "*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-7)) File.Delete(f);
        }
        catch { }
    }

    public static void Write(string msg)
    {
        try
        {
            if (ConfigStore.Dir == null) return;
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.LogDir);
                File.AppendAllText(Path.Combine(ConfigStore.LogDir, $"{DateTime.Now:yyyy-MM-dd}.log"),
                    $"{DateTime.Now:HH:mm:ss} {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }

    public static string SafeUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            return $"{u.Scheme}://{u.Host}{(u.IsDefaultPort ? "" : ":" + u.Port)}{u.AbsolutePath}";
        var i = url.IndexOfAny(new[] { '?', '#' });
        return i >= 0 ? url[..i] : url;
    }
}
