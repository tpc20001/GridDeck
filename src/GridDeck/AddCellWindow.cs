using System.Windows;
using System.Windows.Controls;

namespace GridDeck;

/// 主控列「＋ 新增格子」：填名稱、網址、組別，確定後回傳一個新格子
public class AddCellWindow : Window
{
    public CellConfig Result { get; private set; }

    readonly AppConfig _cfg;
    readonly TextBox _name, _url, _group;

    public AddCellWindow(Window owner, AppConfig cfg)
    {
        _cfg = cfg;
        Title = "新增格子";
        Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new System.Windows.Media.FontFamily("Microsoft JhengHei UI");

        var g = new Grid { Margin = new Thickness(14) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 4; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _name = Row(g, 0, "名稱", "例如 TikLive 3060");
        _url = Row(g, 1, "網址", "https://… （留空之後再填也可以）");
        _group = Row(g, 2, "組別", "例如 3060，多個用逗號分開，可留空");

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "新增", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(0, 3, 0, 3) };
        var cancel = new Button { Content = "取消", IsCancel = true, Width = 80, Padding = new Thickness(0, 3, 0, 3) };
        ok.Click += (_, _) => OnOk();
        btns.Children.Add(ok); btns.Children.Add(cancel);
        Grid.SetRow(btns, 3); Grid.SetColumn(btns, 0); Grid.SetColumnSpan(btns, 2);
        g.Children.Add(btns);

        Content = g;
        Loaded += (_, _) => { _name.Focus(); };
    }

    TextBox Row(Grid g, int r, string label, string hint)
    {
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 10, 6) };
        Grid.SetRow(l, r); Grid.SetColumn(l, 0); g.Children.Add(l);
        var tb = new TextBox { Margin = new Thickness(0, 6, 0, 6), Padding = new Thickness(4, 3, 4, 3), ToolTip = hint };
        Grid.SetRow(tb, r); Grid.SetColumn(tb, 1); g.Children.Add(tb);
        return tb;
    }

    void OnOk()
    {
        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) name = "新格子";
        // 產生一個沒用過的 id
        string baseId = "cell";
        int i = _cfg.Cells.Count + 1;
        string id;
        do { id = baseId + i++; } while (_cfg.Cells.Any(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));

        Result = new CellConfig
        {
            Id = id,
            Name = name,
            Url = (_url.Text ?? "").Trim(),
            Group = (_group.Text ?? "").Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList(),
            Profile = id,
            AutoPauseMedia = true,
            Muted = true,
            Zoom = 0.5,
            RetrySeconds = 15,
            Popup = "window",
            Enabled = true,
        };
        DialogResult = true;
    }
}
