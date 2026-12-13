using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ClosedXML.Excel;
using Microsoft.Win32;

namespace GridDeck;

/// 🔑 帳密管理（臨時工具）：整理帳號、備用碼，輸出 Excel／TXT／Bitwarden CSV。
/// 資料只存在本機 vault.dat（DPAPI 加密），不上傳、不寫 LOG。
/// 刻意沒有「全部刪除／清空」按鈕，只能一列一列刪（還要再確認一次）。
public class VaultWindow : Window
{
    // Google 設定頁（固定網址，偶爾會被 Google 改）
    const string UrlBackupCodes = "https://myaccount.google.com/two-step-verification/backup-codes";
    const string UrlRecoveryEmail = "https://myaccount.google.com/recovery/email";
    const string UrlRecoveryPhone = "https://myaccount.google.com/recovery/phone";
    const string UrlSecurity = "https://myaccount.google.com/security";

    readonly MainWindow _main;
    readonly VaultData _data;
    readonly ObservableCollection<VaultAccount> _rows;
    readonly DataGrid _grid;
    bool _wasUnreadable;

    public VaultWindow(MainWindow main)
    {
        _main = main;
        Title = "🔑 帳密管理（資料只存在本機，不上傳）";
        Width = 1280; Height = 640; MinWidth = 820; MinHeight = 400;
        FontFamily = new FontFamily("Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _data = VaultStore.Load(out var st);
        _wasUnreadable = st == VaultStore.LoadState.Unreadable;
        _rows = new ObservableCollection<VaultAccount>(_data.Accounts);

        _grid = BuildGrid();
        _grid.CellEditEnding += (_, _) => Dispatcher.InvokeAsync(SaveQuiet, System.Windows.Threading.DispatcherPriority.Background);

        var root = new DockPanel();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        // 說明列
        var tip = new TextBlock
        {
            Margin = new Thickness(10, 6, 10, 6),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Text = "每個帳號一列。「跳轉」會在對應的那一格打開 Google 設定頁（備用碼、備援 email、安全性），你再自己複製或用 Google 的下載鍵；" +
                   "備用碼可以整段貼上，會自動拆成一組一組。資料只存在這台電腦、加密保存，不會上傳、也不會給別人看。",
        };
        DockPanel.SetDock(tip, Dock.Top);

        root.Children.Add(toolbar);
        root.Children.Add(tip);
        root.Children.Add(_grid);
        Content = root;

        Loaded += (_, _) =>
        {
            if (_wasUnreadable)
                MessageBox.Show(this,
                    "偵測到 vault.dat，但這台電腦（這個 Windows 帳號）解不開——通常是檔案是從別台電腦搬過來的。\n\n" +
                    "原檔會先保留成 vault.broken-日期.dat，不會被蓋掉。現在先開一個空白的。",
                    "GridDeck 帳密管理");
        };
        Closed += (_, _) => SaveQuiet();
    }

    // ---------------------------------------------------------------- 表格
    DataGrid BuildGrid()
    {
        var g = new DataGrid
        {
            ItemsSource = _rows,
            AutoGenerateColumns = false,
            CanUserAddRows = false,      // 新增只走工具列按鈕
            CanUserDeleteRows = false,   // 刪除只走按鈕＋確認，避免 Delete 鍵誤刪
            SelectionMode = DataGridSelectionMode.Single,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Margin = new Thickness(8),
            ColumnWidth = new DataGridLength(110),
        };
        Txt(g, "服務", nameof(VaultAccount.Service), 90);
        Txt(g, "帳號", nameof(VaultAccount.Account), 180);
        Txt(g, "密碼", nameof(VaultAccount.Password), 130);
        Txt(g, "暱稱", nameof(VaultAccount.Nickname), 100);
        Txt(g, "備援 email", nameof(VaultAccount.RecoveryEmail), 170);
        Txt(g, "備援電話", nameof(VaultAccount.RecoveryPhone), 110);

        // 備用碼：按鈕，顯示幾組，點開貼上視窗
        var codes = new DataGridTemplateColumn { Header = "備用碼", Width = 110 };
        var f = new FrameworkElementFactory(typeof(Button));
        f.SetBinding(Button.ContentProperty, new Binding(nameof(VaultAccount.BackupCodes)) { Converter = new CodeCountConverter() });
        f.SetValue(Button.MarginProperty, new Thickness(2));
        f.SetValue(Button.PaddingProperty, new Thickness(4, 1, 4, 1));
        f.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if ((s as FrameworkElement)?.DataContext is VaultAccount a) EditCodes(a);
        }));
        codes.CellTemplate = new DataTemplate { VisualTree = f };
        g.Columns.Add(codes);

        // 對應格子：選這個帳號是開在哪一格（跳轉用）
        var cellItems = new List<CellRef> { new CellRef { Id = "", Name = "（不指定）" } };
        cellItems.AddRange(_main.CellList().Select(c => new CellRef { Id = c.Id, Name = c.Name }));
        var cellCol = new DataGridComboBoxColumn
        {
            Header = "對應格子",
            SelectedValueBinding = new Binding(nameof(VaultAccount.CellId)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            SelectedValuePath = "Id",
            DisplayMemberPath = "Name",
            Width = 120,
        };
        cellCol.ItemsSource = cellItems;
        g.Columns.Add(cellCol);

        Txt(g, "兩步驟驗證", nameof(VaultAccount.TwoFA), 110);
        Txt(g, "建立年月", nameof(VaultAccount.CreatedWhen), 90);
        Txt(g, "以前用過的密碼", nameof(VaultAccount.OldPasswords), 140);
        Txt(g, "密碼規則", nameof(VaultAccount.PasswordRule), 120);
        Txt(g, "passkey 裝置", nameof(VaultAccount.PasskeyDevices), 120);
        Txt(g, "已登入裝置", nameof(VaultAccount.LoggedInDevices), 120);
        Txt(g, "備註", nameof(VaultAccount.Note), 150);
        var upd = new DataGridTextColumn { Header = "更新日期", Binding = new Binding(nameof(VaultAccount.Updated)), Width = 100, IsReadOnly = true };
        g.Columns.Add(upd);
        return g;
    }

    static void Txt(DataGrid g, string header, string path, double width) =>
        g.Columns.Add(new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
            Width = width,
        });

    // ---------------------------------------------------------------- 工具列
    StackPanel BuildToolbar()
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 0) };
        p.Children.Add(Btn("＋ 新增帳號", AddAccount));

        var jump = new Button { Content = "↗ 跳到 Google 設定 ▾", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 3, 10, 3) };
        var menu = new ContextMenu();
        menu.Items.Add(MenuItem("備用碼頁", () => Jump(UrlBackupCodes)));
        menu.Items.Add(MenuItem("備援 email", () => Jump(UrlRecoveryEmail)));
        menu.Items.Add(MenuItem("備援電話", () => Jump(UrlRecoveryPhone)));
        menu.Items.Add(MenuItem("安全性總覽", () => Jump(UrlSecurity)));
        jump.Click += (_, _) => { menu.PlacementTarget = jump; menu.IsOpen = true; };
        p.Children.Add(jump);

        p.Children.Add(Btn("🔎 檢查／備援對照", CheckAndCrossRef));
        p.Children.Add(Sep());
        p.Children.Add(Btn("📄 輸出 Excel", ExportExcel));
        p.Children.Add(Btn("📄 輸出 TXT", ExportTxt));
        p.Children.Add(Btn("📄 輸出 Bitwarden CSV", ExportBitwarden));
        p.Children.Add(Sep());
        p.Children.Add(Btn("🗑 刪除這列", DeleteSelected));
        return p;
    }

    static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 3, 10, 3) };
        b.Click += (_, _) => click();
        return b;
    }

    static MenuItem MenuItem(string text, Action click)
    {
        var m = new MenuItem { Header = text };
        m.Click += (_, _) => click();
        return m;
    }

    static Border Sep() => new() { Width = 1, Background = Brushes.LightGray, Margin = new Thickness(4, 2, 10, 2) };

    // ---------------------------------------------------------------- 動作
    void AddAccount()
    {
        var a = new VaultAccount { Service = "Google", Updated = Today() };
        _rows.Add(a);
        _data.Accounts.Add(a);
        _grid.SelectedItem = a;
        _grid.ScrollIntoView(a);
        SaveQuiet();
    }

    void DeleteSelected()
    {
        if (_grid.SelectedItem is not VaultAccount a) { MessageBox.Show(this, "先點一列要刪的帳號。", "GridDeck"); return; }
        var who = string.IsNullOrWhiteSpace(a.Account) ? a.Service : a.Account;
        if (MessageBox.Show(this, $"確定刪除這一列？\n\n{a.Service}　{who}\n\n（只刪這一列，其他都保留）", "刪除確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _rows.Remove(a);
        _data.Accounts.Remove(a);
        SaveQuiet();
    }

    void EditCodes(VaultAccount a)
    {
        var dlg = new BackupCodesWindow(a) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            a.Updated = Today();
            _grid.Items.Refresh();
            SaveQuiet();
        }
    }

    void Jump(string url)
    {
        var a = _grid.SelectedItem as VaultAccount;
        var cellId = a?.CellId ?? "";
        if (!_main.NavigateCell(cellId, url))
            MessageBox.Show(this, "找不到可以開的格子。先在主畫面至少留一格。", "GridDeck");
    }

    void CheckAndCrossRef()
    {
        var sb = new StringBuilder();
        var issues = new List<string>();
        var byRecovery = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var a in _rows)
        {
            var who = string.IsNullOrWhiteSpace(a.Account) ? (string.IsNullOrWhiteSpace(a.Nickname) ? "(未命名)" : a.Nickname) : a.Account;
            if (!string.IsNullOrWhiteSpace(a.Account) && !a.Account.Contains("@") && a.Service.Equals("Google", StringComparison.OrdinalIgnoreCase))
                issues.Add($"・{who}：Google 帳號看起來不是 email");
            if (!string.IsNullOrWhiteSpace(a.RecoveryEmail) && !a.RecoveryEmail.Contains("@"))
                issues.Add($"・{who}：備援 email 格式怪怪的");
            if (string.IsNullOrWhiteSpace(a.RecoveryEmail) && string.IsNullOrWhiteSpace(a.RecoveryPhone) && a.BackupCodes.Count == 0)
                issues.Add($"・{who}：沒有任何救援方式（備援 email／電話／備用碼都空）");
            if (a.BackupCodes.Count > 0 && a.BackupCodes.Count != 10)
                issues.Add($"・{who}：備用碼有 {a.BackupCodes.Count} 組，通常是 10 組");
            if (a.BackupCodes.Count != a.BackupCodes.Distinct().Count())
                issues.Add($"・{who}：備用碼有重複");
            if ((a.Password ?? "") != (a.Password ?? "").Trim())
                issues.Add($"・{who}：密碼前後有空白");

            // 帳號重複
            if (!string.IsNullOrWhiteSpace(a.RecoveryEmail))
            {
                if (!byRecovery.TryGetValue(a.RecoveryEmail, out var l)) byRecovery[a.RecoveryEmail] = l = new();
                l.Add(who);
            }
        }
        var dupAcc = _rows.Where(a => !string.IsNullOrWhiteSpace(a.Account))
                          .GroupBy(a => a.Account, StringComparer.OrdinalIgnoreCase).Where(gp => gp.Count() > 1);
        foreach (var d in dupAcc) issues.Add($"・帳號「{d.Key}」出現 {d.Count()} 次");

        sb.AppendLine(issues.Count == 0 ? "✓ 沒發現明顯問題。" : $"發現 {issues.Count} 個要注意的地方：");
        foreach (var s in issues) sb.AppendLine(s);
        sb.AppendLine();
        sb.AppendLine("── 備援 email 交叉對照（哪個備援 email 被哪些帳號用）──");
        if (byRecovery.Count == 0) sb.AppendLine("（還沒填備援 email）");
        foreach (var kv in byRecovery.OrderByDescending(k => k.Value.Count))
            sb.AppendLine($"{kv.Key}　←　{string.Join("、", kv.Value)}");

        var win = new Window
        {
            Title = "檢查／備援對照", Owner = this, Width = 560, Height = 520,
            FontFamily = new FontFamily("Microsoft JhengHei UI"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox
            {
                Text = sb.ToString(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(10), AcceptsReturn = true,
            },
        };
        win.ShowDialog();
    }

    // ---------------------------------------------------------------- 輸出
    void ExportExcel()
    {
        Commit();
        var dlg = new SaveFileDialog { Filter = "Excel 活頁簿 (*.xlsx)|*.xlsx", FileName = $"帳密大全_{DateTime.Now:yyyyMMdd}.xlsx" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("帳號");
            string[] head = { "服務", "帳號", "密碼", "暱稱", "備援 email", "備援電話", "兩步驟驗證", "建立年月", "以前用過的密碼", "密碼規則", "passkey 裝置", "已登入裝置", "備註", "備用碼", "更新日期" };
            for (int i = 0; i < head.Length; i++) ws.Cell(1, i + 1).Value = head[i];
            ws.Row(1).Style.Font.Bold = true;
            int r = 2;
            foreach (var a in _rows)
            {
                int c = 1;
                ws.Cell(r, c++).Value = a.Service;
                ws.Cell(r, c++).Value = a.Account;
                ws.Cell(r, c++).Value = a.Password;
                ws.Cell(r, c++).Value = a.Nickname;
                ws.Cell(r, c++).Value = a.RecoveryEmail;
                ws.Cell(r, c++).Value = a.RecoveryPhone;
                ws.Cell(r, c++).Value = a.TwoFA;
                ws.Cell(r, c++).Value = a.CreatedWhen;
                ws.Cell(r, c++).Value = a.OldPasswords;
                ws.Cell(r, c++).Value = a.PasswordRule;
                ws.Cell(r, c++).Value = a.PasskeyDevices;
                ws.Cell(r, c++).Value = a.LoggedInDevices;
                ws.Cell(r, c++).Value = a.Note;
                ws.Cell(r, c++).Value = string.Join("  ", a.BackupCodes);
                ws.Cell(r, c++).Value = a.Updated;
                r++;
            }
            ws.Columns().AdjustToContents();
            ws.SheetView.FreezeRows(1);

            var wc = wb.Worksheets.Add("備用碼");
            wc.Cell(1, 1).Value = "帳號"; wc.Cell(1, 2).Value = "第幾組"; wc.Cell(1, 3).Value = "備用碼";
            wc.Row(1).Style.Font.Bold = true;
            int rr = 2;
            foreach (var a in _rows)
                for (int i = 0; i < a.BackupCodes.Count; i++)
                {
                    wc.Cell(rr, 1).Value = string.IsNullOrWhiteSpace(a.Account) ? a.Service : a.Account;
                    wc.Cell(rr, 2).Value = i + 1;
                    wc.Cell(rr, 3).Value = a.BackupCodes[i];
                    rr++;
                }
            wc.Columns().AdjustToContents();
            wb.SaveAs(dlg.FileName);
            Done(dlg.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this, "輸出 Excel 失敗：" + ex.Message, "GridDeck"); }
    }

    void ExportTxt()
    {
        Commit();
        var dlg = new SaveFileDialog { Filter = "文字檔 (*.txt)|*.txt", FileName = $"帳密大全_{DateTime.Now:yyyyMMdd}.txt" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("帳密大全　匯出於 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            sb.AppendLine(new string('=', 50));
            foreach (var a in _rows)
            {
                sb.AppendLine();
                sb.AppendLine($"【{a.Service}】{a.Nickname}");
                sb.AppendLine($"  帳號　　：{a.Account}");
                sb.AppendLine($"  密碼　　：{a.Password}");
                if (!string.IsNullOrWhiteSpace(a.RecoveryEmail)) sb.AppendLine($"  備援email：{a.RecoveryEmail}");
                if (!string.IsNullOrWhiteSpace(a.RecoveryPhone)) sb.AppendLine($"  備援電話：{a.RecoveryPhone}");
                if (!string.IsNullOrWhiteSpace(a.TwoFA)) sb.AppendLine($"  兩步驟　：{a.TwoFA}");
                if (!string.IsNullOrWhiteSpace(a.CreatedWhen)) sb.AppendLine($"  建立　　：{a.CreatedWhen}");
                if (!string.IsNullOrWhiteSpace(a.OldPasswords)) sb.AppendLine($"  舊密碼　：{a.OldPasswords}");
                if (!string.IsNullOrWhiteSpace(a.PasswordRule)) sb.AppendLine($"  密碼規則：{a.PasswordRule}");
                if (!string.IsNullOrWhiteSpace(a.PasskeyDevices)) sb.AppendLine($"  passkey ：{a.PasskeyDevices}");
                if (!string.IsNullOrWhiteSpace(a.LoggedInDevices)) sb.AppendLine($"  已登入　：{a.LoggedInDevices}");
                if (!string.IsNullOrWhiteSpace(a.Note)) sb.AppendLine($"  備註　　：{a.Note}");
                if (a.BackupCodes.Count > 0)
                {
                    sb.AppendLine("  備用碼　：");
                    for (int i = 0; i < a.BackupCodes.Count; i++) sb.AppendLine($"    {i + 1,2}. {a.BackupCodes[i]}");
                }
            }
            System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            Done(dlg.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this, "輸出 TXT 失敗：" + ex.Message, "GridDeck"); }
    }

    void ExportBitwarden()
    {
        Commit();
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"bitwarden_import_{DateTime.Now:yyyyMMdd}.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("folder,favorite,type,name,notes,fields,reprompt,login_uri,login_username,login_password,login_totp");
            foreach (var a in _rows)
            {
                var name = string.IsNullOrWhiteSpace(a.Nickname) ? $"{a.Service} {a.Account}" : $"{a.Service} {a.Nickname}";
                var notes = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(a.RecoveryEmail)) notes.Append($"備援email: {a.RecoveryEmail}\n");
                if (!string.IsNullOrWhiteSpace(a.RecoveryPhone)) notes.Append($"備援電話: {a.RecoveryPhone}\n");
                if (!string.IsNullOrWhiteSpace(a.CreatedWhen)) notes.Append($"建立: {a.CreatedWhen}\n");
                if (!string.IsNullOrWhiteSpace(a.Note)) notes.Append(a.Note + "\n");
                if (a.BackupCodes.Count > 0) notes.Append("備用碼: " + string.Join("  ", a.BackupCodes));
                string[] cols = { "", "", "login", name, notes.ToString(), "", "0", "", a.Account, a.Password, "" };
                sb.AppendLine(string.Join(",", cols.Select(Csv)));
            }
            System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            Done(dlg.FileName, "這個 CSV 可以在 Bitwarden → Tools → Import 匯入（格式選 Bitwarden csv）。匯入後請把這個檔刪掉，裡面是明文。");
        }
        catch (Exception ex) { MessageBox.Show(this, "輸出 CSV 失敗：" + ex.Message, "GridDeck"); }
    }

    static string Csv(string s)
    {
        s ??= "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n')) return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    void Done(string path, string extra = null)
    {
        var msg = "已輸出：\n" + path + "\n\n提醒：這是明文，請收好或印出來後，考慮把檔案刪掉。";
        if (extra != null) msg += "\n\n" + extra;
        MessageBox.Show(this, msg, "GridDeck 帳密管理");
    }

    // ---------------------------------------------------------------- 存檔
    void Commit()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    void SaveQuiet()
    {
        try
        {
            Commit();
            foreach (var a in _rows) if (string.IsNullOrWhiteSpace(a.Updated)) a.Updated = Today();
            if (_wasUnreadable) { VaultStore.BackupUnreadable(); _wasUnreadable = false; }  // 第一次存檔前先把解不開的原檔改名保留
            _data.Accounts = _rows.ToList();
            VaultStore.Save(_data);
        }
        catch (Exception ex) { Log.Write("帳密管理存檔失敗：" + ex.Message); }
    }

    static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    class CellRef { public string Id { get; set; } public string Name { get; set; } }
}

/// 備用碼：顯示「備用碼 (n)」
public class CodeCountConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => "備用碼 (" + ((value as List<string>)?.Count ?? 0) + ")";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// 備用碼貼上視窗：整段貼上 → 自動拆成一組一組
public class BackupCodesWindow : Window
{
    readonly VaultAccount _acc;
    readonly TextBox _paste;
    readonly TextBlock _status;

    public BackupCodesWindow(VaultAccount acc)
    {
        _acc = acc;
        Title = "備用碼（整段貼上，自動分組）";
        Width = 420; Height = 440; ResizeMode = ResizeMode.CanResize;
        FontFamily = new FontFamily("Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var dock = new DockPanel { Margin = new Thickness(12) };
        var tip = new TextBlock
        {
            Text = "把 Google 的 10 組備用碼整段貼進來（一行一組也可以）。按「分組」就會自動拆開，去掉空白和連字號。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(tip, Dock.Top); dock.Children.Add(tip);

        _status = new TextBlock { Foreground = Brushes.DimGray, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(_status, Dock.Bottom); dock.Children.Add(_status);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var split = new Button { Content = "分組", Width = 70, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 3, 0, 3) };
        var ok = new Button { Content = "存起來", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 3, 0, 3) };
        var cancel = new Button { Content = "取消", Width = 70, IsCancel = true, Padding = new Thickness(0, 3, 0, 3) };
        split.Click += (_, _) => DoSplit();
        ok.Click += (_, _) => { DoSplit(); _acc.BackupCodes = Parse(); DialogResult = true; };
        btns.Children.Add(split); btns.Children.Add(ok); btns.Children.Add(cancel);
        DockPanel.SetDock(btns, Dock.Bottom); dock.Children.Add(btns);

        _paste = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI") };
        if (_acc.BackupCodes.Count > 0) _paste.Text = string.Join("\n", _acc.BackupCodes);
        dock.Children.Add(_paste);

        Content = dock;
        Loaded += (_, _) => { _paste.Focus(); UpdateStatus(Parse().Count); };
    }

    List<string> Parse() => VaultStore.SplitBackupCodes(_paste.Text);

    void DoSplit()
    {
        var list = Parse();
        _paste.Text = string.Join("\n", list);
        UpdateStatus(list.Count);
    }

    void UpdateStatus(int n)
    {
        var bad = Parse().Where(x => !x.All(char.IsDigit) || x.Length != 8).ToList();
        var msg = $"目前 {n} 組";
        if (n == 10) msg += "（剛好 10 組 ✓）";
        else if (n > 0) msg += "（通常是 10 組，請確認）";
        if (bad.Count > 0) msg += $"；有 {bad.Count} 組不是 8 位數字，請確認";
        _status.Text = msg;
        _status.Foreground = (n == 10 && bad.Count == 0) ? Brushes.Green : Brushes.DarkOrange;
    }
}
