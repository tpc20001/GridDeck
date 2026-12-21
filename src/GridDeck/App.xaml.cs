using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace GridDeck;

public partial class App : Application
{
    const string MutexName = "Local\\GridDeck_SingleInstance";
    const string ActivateEventName = "Local\\GridDeck_Activate";
    static Mutex _mutex;
    static EventWaitHandle _activate;

    static readonly Dictionary<string, Task<CoreWebView2Environment>> Envs = new(StringComparer.OrdinalIgnoreCase);

    protected override void OnStartup(StartupEventArgs e)
    {
        // 單一執行個體：重複點圖示只叫出已開的視窗
        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(ActivateEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write($"未處理的錯誤：{ex.Exception.GetType().Name} {ex.Exception.Message}");
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            Log.Write($"程式當掉：{(ex.ExceptionObject as Exception)?.GetType().Name} {(ex.ExceptionObject as Exception)?.Message}");
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Write($"背景錯誤：{ex.Exception.InnerException?.GetType().Name} {ex.Exception.InnerException?.Message}");
            ex.SetObserved();
        };

        ConfigStore.ResolveDir();
        Log.Cleanup();
        Log.Write("GridDeck 啟動 " + typeof(App).Assembly.GetName().Version);

        // GridDeck 自己的介面（工具列、編號、計數器）用 CPU 畫：顯示卡驅動重置時 WPF 不會整個被關掉。
        // 網頁（WebView2）是另外的程式，還是用顯示卡畫，遊戲不受影響。
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        var win = new MainWindow();
        MainWindow = win;
        win.Show();

        var t = new Thread(() =>
        {
            while (true)
            {
                _activate.WaitOne();
                Dispatcher.InvokeAsync(() => win.BringToFront());
            }
        }) { IsBackground = true };
        t.Start();
    }

    /// 每個「身分」一個 WebView2 資料夾（cookie、登入、PIN 各自記住）。同一身分的格子共用同一個環境。
    public static Task<CoreWebView2Environment> GetEnvironment(string profile, AppConfig app)
    {
        if (!Envs.TryGetValue(profile, out var task))
        {
            var folder = Path.Combine(ConfigStore.ProfilesDir, SafeName(profile));
            Directory.CreateDirectory(folder);
            var list = new List<string>();
            if (!app.HardwareDecode) list.Add("--disable-accelerated-video-decode");
            if (app.DisableGpu) { list.Add("--disable-gpu"); list.Add("--disable-gpu-compositing"); }
            if (app.LowMemory) { list.Add("--disable-background-networking"); list.Add("--disable-component-update"); }
            if (app.KeepRunning)
            {
                list.Add("--disable-backgrounding-occluded-windows");
                list.Add("--disable-renderer-backgrounding");
                list.Add("--disable-background-timer-throttling");
                list.Add("--disable-features=CalculateNativeWinOcclusion");
            }
            var args = list.Count == 0 ? null : string.Join(" ", list);
            var opts = new CoreWebView2EnvironmentOptions(args);
            task = CoreWebView2Environment.CreateAsync(null, folder, opts);
            Envs[profile] = task;
        }
        return task;
    }

    /// 瀏覽器整個結束時，把這個身分的環境丟掉，下次建立格子會重開一個新的
    public static void ForgetEnvironment(string profile)
    {
        if (profile != null) Envs.Remove(profile);
    }

    public static string SafeName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var r = new string((s ?? "default").Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrEmpty(r) ? "default" : r;
    }
}
