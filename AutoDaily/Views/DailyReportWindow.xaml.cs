using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AutoDaily.Models;
using AutoDaily.Services;

namespace AutoDaily.Views;

/// <summary>每日紀錄：選一天，看每款遊戲實際跑了哪些項目、有沒有比最近少跑，以及工具的原始記錄。</summary>
public partial class DailyReportWindow : Window
{
    private static readonly CultureInfo ZhTw = new("zh-TW");

    private readonly IReadOnlyList<GameTask> _tasks;
    private DateTime _day;
    private int _version;

    public DailyReportWindow(IEnumerable<GameTask> tasks, DateTime? day = null)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);
        // 複本：背景讀記錄時不碰畫面上的物件
        _tasks = tasks.Select(t => t.Clone()).ToList();
        _day = (day ?? DateTime.Today).Date;
        Loaded += async (_, _) => await LoadAsync();
    }

    /// <summary>讀完記錄、畫面也排好時完成（給截圖用）。</summary>
    public Task Ready => _ready.Task;
    private readonly TaskCompletionSource _ready = new();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowEffects.Apply(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Prev_Click(object sender, RoutedEventArgs e)
    {
        _day = _day.AddDays(-1);
        await LoadAsync();
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_day >= DateTime.Today) return;
        _day = _day.AddDays(1);
        await LoadAsync();
    }

    private async void Today_Click(object sender, RoutedEventArgs e)
    {
        _day = DateTime.Today;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var version = ++_version;
        var day = _day;
        var relative = day == DateTime.Today ? "（今天）" : day == DateTime.Today.AddDays(-1) ? "（昨天）" : "";
        DateText.Text = $"{day.ToString("M 月 d 日 dddd", ZhTw)}{relative}";
        NextButton.IsEnabled = day < DateTime.Today;
        TodayButton.Visibility = day == DateTime.Today ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Text = "正在讀取各工具的記錄…";

        List<TaskDayReport> reports;
        AutoDailyDay autoDaily;
        try
        {
            (reports, autoDaily) = await Task.Run(() => (DailyReport.Build(day, _tasks), DailyReport.ReadAutoDaily(day, _tasks)));
        }
        catch (Exception ex)
        {
            if (version != _version) return;
            StatusText.Text = "讀取失敗：" + ex.Message;
            return;
        }
        if (version != _version) return;

        Render(reports, autoDaily);
        StatusText.Text = "";
        Scroller.ScrollToTop();
        _ready.TrySetResult();
    }

    // ───── 畫面 ─────

    private void Render(List<TaskDayReport> reports, AutoDailyDay autoDaily)
    {
        Body.Children.Clear();

        // 有啟用的都列出來；沒啟用的只有那天有紀錄才列
        var shown = reports.Where(r => r.Task.Enabled || r.HasActivity || (r.Tool?.HasLog ?? false)).ToList();
        var warned = shown.Count(r => r.Warnings.Count > 0);
        var anySteps = shown.Any(r => r.Tool?.Steps.Count > 0);

        if (warned > 0)
            Body.Children.Add(Banner($"⚠  有 {warned} 款遊戲跟最近 {DailyReport.CompareDays} 天比起來可能少跑了項目，請看下方黃色標示。", "WarnBrush", "#14FBBF24", "#33FBBF24"));
        else if (anySteps)
            Body.Children.Add(Banner($"✓  和最近 {DailyReport.CompareDays} 天比，沒有發現少跑的項目。", "SuccessBrush", "#1434D399", "#3334D399"));

        foreach (var report in shown) Body.Children.Add(Card(report));

        if (shown.Count == 0)
            Body.Children.Add(Text("沒有任何任務。", 13, "TextMuteBrush", margin: new Thickness(4, 20, 0, 0)));

        // 全自動每日本身這天的紀錄
        var own = new StackPanel { Margin = new Thickness(4, 18, 0, 0) };
        own.Children.Add(LogExpander($"全自動每日這天的執行紀錄（{autoDaily.Lines.Count} 行）", autoDaily.Lines, truncated: false));
        Body.Children.Add(own);
    }

    private Border Card(TaskDayReport r)
    {
        var panel = new StackPanel();
        var card = new Border
        {
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(18, 14, 18, 14),
            Background = Res("CardBg"),
            BorderBrush = r.Warnings.Count > 0 ? Brush("#5CFBBF24") : Res("Line1"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = panel,
        };

        // 標題：圖示、名稱、這天的結果
        var header = new DockPanel { LastChildFill = true };
        var (chipText, chipBrush) = Outcome(r);
        var chip = new Border
        {
            Padding = new Thickness(10, 3, 10, 4),
            CornerRadius = new CornerRadius(9),
            Background = Brush(chipBrush, 0.14),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = chipText, FontSize = 12, Foreground = Brush(chipBrush) },
        };
        DockPanel.SetDock(chip, Dock.Right);
        header.Children.Add(chip);
        var badge = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(8),
            Background = Brush(r.Task.Color, 0.18),
            Child = new TextBlock
            {
                Text = r.Task.Badge, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brush(r.Task.Color),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        DockPanel.SetDock(badge, Dock.Left);
        header.Children.Add(badge);
        header.Children.Add(new TextBlock
        {
            Text = r.Task.Name, Margin = new Thickness(10, 0, 0, 0), FontSize = 15, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(header);

        // 全自動每日記下的結果
        foreach (var result in r.Results)
            panel.Children.Add(Text($"{result.Time}　{result.Message}", 12, result.Level switch
            {
                LogLevel.Success => "TextDimBrush",
                LogLevel.Error => "DangerBrush",
                LogLevel.Warn => "WarnBrush",
                _ => "TextDimBrush",
            }, margin: new Thickness(36, 6, 0, 0)));

        var tool = r.Tool;
        var body = new StackPanel { Margin = new Thickness(36, 0, 0, 0) };
        panel.Children.Add(body);

        if (r.Note != null)
            body.Children.Add(Text(r.Note, 12, "TextMuteBrush", margin: new Thickness(0, 8, 0, 0)));

        if (tool == null)
        {
            if (r.Note == null && !DailyReport.SupportsSteps(r.Task))
                body.Children.Add(Text("這個工具還不支援逐項整理，只顯示全自動每日的結果。", 12, "TextMuteBrush", margin: new Thickness(0, 8, 0, 0)));
            return card;
        }

        if (!tool.HasLog)
        {
            body.Children.Add(Text($"找不到這天 {tool.ToolName} 的記錄（這天沒執行，或記錄已被工具刪除）。", 12, "TextMuteBrush",
                margin: new Thickness(0, 8, 0, 0)));
            AddDisabled(body, tool);
            return card;
        }

        // 警告
        foreach (var warning in r.Warnings)
        {
            body.Children.Add(new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Padding = new Thickness(10, 6, 10, 7),
                CornerRadius = new CornerRadius(8),
                Background = Brush("#14FBBF24"),
                BorderBrush = Brush("#33FBBF24"),
                BorderThickness = new Thickness(1),
                Child = Text("⚠  " + warning, 12.5, "WarnBrush"),
            });
        }

        // 跑了哪些項目
        var planned = tool.Planned is int p ? $"（排了 {p} 個）" : "";
        if (tool.Steps.Count > 0)
        {
            body.Children.Add(Text($"跑了這些項目{planned}", 12, "TextMuteBrush", margin: new Thickness(0, 10, 0, 6)));
            var wrap = new WrapPanel();
            foreach (var step in tool.Steps) wrap.Children.Add(StepChip(step));
            body.Children.Add(wrap);

            // 最後一次被判沒完成，但每個項目這天其實都成功過（例如重跑時樹脂已經用完）
            if (r.Results.LastOrDefault() is { Level: not LogLevel.Success } && r.Warnings.Count == 0
                && tool.Steps.All(s => s.Status is StepStatus.Ran or StepStatus.Ignored))
                body.Children.Add(Text("雖然最後一次被判定沒完成，但每個項目這天都至少成功過一次。", 12, "SuccessBrush",
                    margin: new Thickness(0, 2, 0, 0)));
        }
        else
        {
            body.Children.Add(Text($"這天的記錄裡沒有看到執行任何項目{planned}。", 12, "TextMuteBrush", margin: new Thickness(0, 10, 0, 0)));
        }

        foreach (var problem in tool.Problems)
            body.Children.Add(Text("✗  " + problem, 12, "DangerBrush", margin: new Thickness(0, 6, 0, 0)));

        AddDisabled(body, tool);

        var lines = tool.Lines;
        if (lines.Count > 0)
        {
            var title = $"{tool.ToolName} 的記錄（{lines.Count} 行{(tool.LinesTruncated ? "，只留最後這些" : "")}）";
            var holder = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            holder.Children.Add(LogExpander(title, lines, tool.LinesTruncated));
            body.Children.Add(holder);
        }
        return card;
    }

    private void AddDisabled(Panel body, ToolDay tool)
    {
        if (tool.Disabled.Count == 0) return;
        body.Children.Add(Text($"沒啟用的項目（{tool.DisabledSource}）：{string.Join("、", tool.Disabled)}", 11.5, "TextMuteBrush",
            margin: new Thickness(0, 8, 0, 0)));
    }

    private static (string Text, string Color) Outcome(TaskDayReport r)
    {
        var last = r.Results.LastOrDefault();
        if (last != null)
        {
            return last.Level switch
            {
                LogLevel.Success => (r.Warnings.Count > 0 ? "完成（少跑項目）" : "完成", r.Warnings.Count > 0 ? "#FBBF24" : "#34D399"),
                LogLevel.Error => ("失敗", "#F87171"),
                _ => (last.Message.StartsWith("已由使用者中止") ? "已中止" : "沒完成", "#FBBF24"),
            };
        }
        if (r.Tool?.Steps.Count > 0) return ("手動執行", "#A3ABBD");
        return ("沒有執行", "#697186");
    }

    private Border StepChip(StepResult step)
    {
        var (prefix, suffix, color, tip) = step.Status switch
        {
            StepStatus.Failed => ("✗ ", "", "#F87171", "這個項目失敗了"),
            StepStatus.Ignored => ("⊘ ", "（已忽略）", "#A3ABBD", "失敗了，但在「可以忽略的失敗」清單裡"),
            StepStatus.Interrupted => ("⋯ ", "（中斷）", "#FBBF24", "開始了但沒有正常結束（工具中途被關掉）"),
            _ when step.FailedEarlier => ("✓ ", "（重跑後成功）", "#34D399", "這天失敗或中斷過，之後再跑成功了"),
            _ => ("✓ ", "", "#34D399", "有跑，沒有看到失敗訊息"),
        };
        return new Border
        {
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(9, 3, 9, 4),
            CornerRadius = new CornerRadius(8),
            Background = Brush(color, 0.12),
            BorderBrush = Brush(color, 0.28),
            BorderThickness = new Thickness(1),
            ToolTip = tip,
            Child = new TextBlock { Text = prefix + step.Name + suffix, FontSize = 12.5, Foreground = Brush(color) },
        };
    }

    /// <summary>可以展開的原始記錄；展開時才建立文字框，記錄很長也不會拖慢畫面。</summary>
    private UIElement LogExpander(string title, IReadOnlyList<string> lines, bool truncated)
    {
        var panel = new StackPanel();
        var toggle = new ToggleButton { Content = title, Style = (Style)FindResource("ExpanderToggle"), FontSize = 12.5 };
        toggle.SetResourceReference(ForegroundProperty, "TextDimBrush");
        panel.Children.Add(toggle);
        TextBox? box = null;
        toggle.Checked += (_, _) =>
        {
            if (box == null)
            {
                box = new TextBox
                {
                    Text = string.Join(Environment.NewLine, lines),
                    IsReadOnly = true,
                    Style = (Style)FindResource("MultiLineBox"),
                    MaxHeight = 340,
                    Margin = new Thickness(0, 8, 0, 0),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                };
                panel.Children.Add(box);
            }
            box.Visibility = Visibility.Visible;
        };
        toggle.Unchecked += (_, _) =>
        {
            if (box != null) box.Visibility = Visibility.Collapsed;
        };
        if (lines.Count == 0) toggle.IsEnabled = false;
        return panel;
    }

    private Border Banner(string text, string fg, string bg, string border) => new()
    {
        Margin = new Thickness(0, 4, 0, 2),
        Padding = new Thickness(14, 9, 14, 10),
        CornerRadius = new CornerRadius(10),
        Background = Brush(bg),
        BorderBrush = Brush(border),
        BorderThickness = new Thickness(1),
        Child = Text(text, 13, fg),
    };

    private TextBlock Text(string text, double size, string brushKey, Thickness? margin = null)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness() };
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return block;
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private static Brush Brush(string hex, double opacity = 1)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        if (opacity < 1) color.A = (byte)Math.Round(255 * opacity);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
