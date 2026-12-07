using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutoDaily.Models;

namespace AutoDaily.Services;

public enum StepStatus
{
    Ran,
    Ignored,
    Interrupted,
    Failed,
}

/// <summary>
/// 工具裡的一個項目（例如「拜訪好友」）這天的結果；同一天跑好幾次時取最好的一次。
/// <paramref name="FailedEarlier"/>：這天曾經失敗或中斷過，之後再跑才成功。
/// </summary>
public sealed record StepResult(string Name, StepStatus Status, bool FailedEarlier = false);

/// <summary>全自動每日自己的執行紀錄裡，某個任務的結果行。</summary>
public sealed record AutoDailyResult(string Time, LogLevel Level, string Message);

/// <summary>自動化工具某一天的記錄整理結果。</summary>
public sealed class ToolDay
{
    public string ToolName = "";
    public bool HasLog;
    public List<StepResult> Steps = new();

    /// <summary>項目名稱可以跨天比較（BetterGI 對不上設定時只能寫「第 N 項」，就不拿來比）。</summary>
    public bool NamesComparable = true;

    /// <summary>這天排進佇列的項目數（同一天好幾次取最多的）。</summary>
    public int? Planned;

    public List<string> Disabled = new();
    public string? DisabledSource;

    /// <summary>不屬於任何項目的失敗訊息（例如連不上模擬器）。</summary>
    public List<string> Problems = new();

    /// <summary>給人看的原始記錄（已濾掉雜訊）。</summary>
    public List<string> Lines = new();
    public bool LinesTruncated;
}

/// <summary>一個任務某一天的報告。</summary>
public sealed class TaskDayReport
{
    public required GameTask Task { get; init; }
    public List<AutoDailyResult> Results { get; } = new();
    public ToolDay? Tool { get; set; }
    public List<string> Missing { get; } = new();
    public int? RecentMaxPlanned { get; set; }
    public List<string> Warnings { get; } = new();
    public string? Note { get; set; }

    public bool HasActivity => Results.Count > 0 || (Tool?.Steps.Count ?? 0) > 0;
}

/// <summary>全自動每日自己某一天的執行紀錄。</summary>
public sealed class AutoDailyDay
{
    public List<string> Lines { get; } = new();
    public Dictionary<string, List<AutoDailyResult>> Results { get; } = new();
    public Dictionary<string, List<string>> Snippets { get; } = new();

    public List<AutoDailyResult> ResultsOf(string name) => Results.TryGetValue(name, out var r) ? r : new();
    public List<string> SnippetsOf(string name) => Snippets.TryGetValue(name, out var s) ? s : new();
}

/// <summary>
/// 每日紀錄：讀各工具某一天的記錄檔，整理出「這天實際跑了哪些項目」，並和前幾天比較，
/// 找出「最近有跑、這天沒跑」的項目（例如單獨測試後忘了把其他項目打開）。
/// </summary>
public static class DailyReport
{
    /// <summary>和前幾天比較。夠長才抓得到「已經錯了好幾天」的情況（各工具的記錄大多只留兩三週）。</summary>
    public const int CompareDays = 14;
    private const int MaxLines = 4000;

    private delegate ToolDay? Parser(GameTask task, string toolDir, DateTime day, FailureRules rules, List<string> snippets, bool withLines);

    private static Parser? ParserFor(string preset) => preset switch
    {
        "dudul" => ParseMaaDuDuL,
        "genshin" => ParseBetterGi,
        "zzz" => ParseZzz,
        "endfield" => ParseMaaEnd,
        _ => null,
    };

    /// <summary>這個任務的工具有沒有辦法看出「跑了哪些項目」。</summary>
    public static bool SupportsSteps(GameTask task) => ParserFor(task.Preset) != null;

    public static List<TaskDayReport> Build(DateTime day, IReadOnlyList<GameTask> tasks)
    {
        day = day.Date;
        var autoDaily = new Dictionary<DateTime, AutoDailyDay>();
        AutoDailyDay Day(DateTime d) => autoDaily.TryGetValue(d, out var a) ? a : autoDaily[d] = ReadAutoDaily(d, tasks);
        return tasks.Select(t => BuildOne(t, day, Day)).ToList();
    }

    /// <summary>剛跑完一個任務時檢查今天有沒有少跑項目，傳回要提醒的文字。</summary>
    public static List<string> CheckToday(GameTask task)
    {
        var today = DateTime.Today;
        var cache = new Dictionary<DateTime, AutoDailyDay>();
        AutoDailyDay Day(DateTime d) => cache.TryGetValue(d, out var a) ? a : cache[d] = ReadAutoDaily(d, new[] { task });
        return BuildOne(task, today, Day, withLines: false).Warnings;
    }

    private static TaskDayReport BuildOne(GameTask task, DateTime day, Func<DateTime, AutoDailyDay> autoDaily, bool withLines = true)
    {
        var report = new TaskDayReport { Task = task };
        report.Results.AddRange(autoDaily(day).ResultsOf(task.Name));

        var parser = ParserFor(task.Preset);
        if (parser == null) return report;
        var exe = TaskRunner.CleanPath(task.ExePath);
        if (exe.Length == 0 || !File.Exists(exe))
        {
            report.Note = "還沒設定程式路徑，讀不到工具的記錄";
            return report;
        }

        var toolDir = Path.GetDirectoryName(exe)!;
        var rules = new FailureRules(task.FailureMarkers, task.IgnoredFailures);
        ToolDay? Parse(DateTime d, bool lines)
        {
            try
            {
                return parser(task, toolDir, d, rules, autoDaily(d).SnippetsOf(task.Name), lines);
            }
            catch (Exception ex)
            {
                return new ToolDay { Problems = { $"讀取記錄時發生錯誤：{ex.Message}" } };
            }
        }

        var today = Parse(day, withLines);
        report.Tool = today;
        if (today == null || (today.Steps.Count == 0 && today.Planned == null)) return report;

        // 前幾天的資料（新的在前）
        var past = new List<(DateTime Day, ToolDay Data)>();
        for (var i = 1; i <= CompareDays; i++)
        {
            var d = day.AddDays(-i);
            if (Parse(d, false) is { } p && (p.Steps.Count > 0 || p.Planned != null)) past.Add((d, p));
        }
        var ran = today.Steps.Select(s => s.Name).ToHashSet();

        // 1. 排進佇列的數量比最多的那天少：單獨測試後忘了把其他項目打開，就算已經錯了好幾天也抓得到
        var busiest = past.Where(p => p.Data.Planned != null)
            .OrderByDescending(p => p.Data.Planned).ThenByDescending(p => p.Day).FirstOrDefault();
        if (busiest.Data != null) report.RecentMaxPlanned = busiest.Data.Planned;
        if (today.Planned is int planned && busiest.Data?.Planned is int max && planned < max)
        {
            var lost = today.NamesComparable && busiest.Data.NamesComparable
                ? busiest.Data.Steps.Select(s => s.Name).Where(n => !ran.Contains(n)).ToList()
                : new List<string>();
            report.Missing.AddRange(lost);
            report.Warnings.Add($"這天只排了 {planned} 個項目，{busiest.Day:M/d} 排了 {max} 個" +
                                (lost.Count > 0 ? $"，少了：{string.Join("、", lost)}" : ""));
        }

        // 2. 最近大多數日子都有跑、這天卻沒跑的項目（只跑過一兩次的每週項目不算；活動結束本來就不會再跑，也不算）
        if (today.NamesComparable)
        {
            var days = past.Where(p => p.Data.NamesComparable && p.Data.Steps.Count > 0).ToList();
            if (days.Count >= 2)
            {
                var regular = days.SelectMany(p => p.Data.Steps.Select(s => s.Name).Distinct())
                    .GroupBy(n => n)
                    .Where(g => g.Count() * 2 >= days.Count && !ran.Contains(g.Key) && !report.Missing.Contains(g.Key)
                                && !IsEventItem(g.Key))
                    .Select(g => g.Key)
                    .ToList();
                if (regular.Count > 0)
                {
                    report.Missing.AddRange(regular);
                    report.Warnings.Add($"最近 {CompareDays} 天大多有跑、這天沒跑：{string.Join("、", regular)}");
                }
            }
        }
        return report;
    }

    private static bool IsEventItem(string name) =>
        name.Contains("活動") || name.Contains("活动") || name.Contains("Event", StringComparison.OrdinalIgnoreCase);

    // ───── 全自動每日自己的紀錄 ─────

    private static readonly Regex AutoDailyLine = new(@"^(?<t>\d\d:\d\d):\d\d \[(?<l>\w+)\] (?<m>.*)$", RegexOptions.Compiled);

    public static AutoDailyDay ReadAutoDaily(DateTime day, IEnumerable<GameTask> tasks)
    {
        var result = new AutoDailyDay();
        var file = Path.Combine(Logger.LogDir, $"{day:yyyy-MM-dd}.log");
        if (!File.Exists(file)) return result;

        // 名稱長的先比，避免「原神」吃掉「原神2」之類的情況
        var names = tasks.Select(t => t.Name).Where(n => n.Length > 0).Distinct().OrderByDescending(n => n.Length).ToList();
        string? current = null;
        foreach (var line in ReadLines(file))
        {
            result.Lines.Add(line);
            var m = AutoDailyLine.Match(line);
            if (!m.Success) continue;
            var message = m.Groups["m"].Value;
            if (message.StartsWith("▶ "))
            {
                current = names.FirstOrDefault(n => message[2..] == n);
                continue;
            }
            if (message.StartsWith("　"))
            {
                if (current != null && (message.Contains("未完成訊息") || message.Contains("可忽略的失敗") || message.Contains("顯示沒完成")))
                    Add(result.Snippets, current, message.Trim());
                continue;
            }
            foreach (var name in names)
            {
                if (!message.StartsWith(name + "：")) continue;
                var level = Enum.TryParse<LogLevel>(m.Groups["l"].Value, out var l) ? l : LogLevel.Info;
                Add(result.Results, name, new AutoDailyResult(m.Groups["t"].Value, level, message[(name.Length + 1)..]));
                break;
            }
        }
        return result;
    }

    private static void Add<T>(Dictionary<string, List<T>> map, string key, T value)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<T>();
        list.Add(value);
    }

    // ───── MaaDuDuL ─────

    private static readonly Regex DuduStep = new(@"(?:開始任務|开始任务)：(?<n>.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex DuduRunStart = new(@"启动参数：", RegexOptions.Compiled);
    private static readonly Regex DuduRunEnd = new(@"停止前状态：|任[务務]已全部完成|任[务務](?:运行|運行)失[败敗]|应用已关闭", RegexOptions.Compiled);
    private static readonly Regex DuduPlanned = new(@"准备执行任务队列：任务数量=(?<c>\d+)", RegexOptions.Compiled);
    private static readonly Regex DuduReadable = new(@"\[op=Monitor(?:Log|Markdown)\]\s?(?<m>.*)$", RegexOptions.Compiled);

    /// <summary>MaaDuDuL 每行前面的「[時間][等級] [cfg=…][inst=…]…」。</summary>
    private static readonly Regex DuduPrefix = new(@"^\[[^\]]*\]\[\w+\]\s*(?:\[[^\]]*\])*\s*", RegexOptions.Compiled);

    private static ToolDay? ParseMaaDuDuL(GameTask task, string toolDir, DateTime day, FailureRules rules, List<string> snippets, bool withLines)
    {
        var files = DayFiles(toolDir, new[] { @"logs\log-{yyyyMMdd}.log" }, day);
        var td = new ToolDay { ToolName = "MaaDuDuL", HasLog = files.Count > 0 };
        var book = new StepBook();
        foreach (var line in files.SelectMany(ReadLines))
        {
            var time = line.Length > 20 && line[0] == '[' ? line.Substring(12, 8) : "";
            if (DuduRunStart.IsMatch(line))
            {
                book.CloseInterrupted();
                if (withLines) td.AddLine($"{time} ── 開啟 MaaDuDuL{(line.Contains("autostart") ? "（自動執行）" : "（手動）")} ──");
                continue;
            }
            if (DuduPlanned.Match(line) is { Success: true } p) td.Planned = Math.Max(td.Planned ?? 0, int.Parse(p.Groups["c"].Value));

            var step = DuduStep.Match(line);
            if (step.Success)
            {
                book.Open(ChineseScript.ToTraditional(step.Groups["n"].Value));
            }
            else if (rules.Classify(line) is var kind and not FailureRules.Kind.None)
            {
                if (book.IsOpen) book.Mark(kind);
                else if (kind == FailureRules.Kind.Failure) td.AddProblem(time, DuduReadable.Match(line) is { Success: true } r ? r.Groups["m"].Value : DuduPrefix.Replace(line, ""));
            }
            if (DuduRunEnd.IsMatch(line)) book.CloseNormal();

            if (withLines && DuduReadable.Match(line) is { Success: true } readable)
                td.AddLine($"{time} {readable.Groups["m"].Value}");
        }
        book.CloseAtEnd(day);
        td.Steps = book.Results;
        return td;
    }

    // ───── BetterGI ─────

    private static readonly Regex BgiHeader = new(@"^\[(?<t>\d\d:\d\d:\d\d)\.\d+\] \[(?<l>[A-Z]{3})\] \[[^\]]*\] \S+$", RegexOptions.Compiled);
    private static readonly Regex BgiConfig = new(@"启用一条龙配置：(?<c>.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex BgiPlanned = new(@"启用一条龙任务的数量: (?<c>\d+)", RegexOptions.Compiled);
    private static readonly Regex BgiStep = new(@"一条龙任务执行: (?<i>\d+)/(?<n>\d+)", RegexOptions.Compiled);
    private static readonly Regex BgiEnd = new(@"一条龙和配置组任务结束", RegexOptions.Compiled);

    private static ToolDay? ParseBetterGi(GameTask task, string toolDir, DateTime day, FailureRules rules, List<string> snippets, bool withLines)
    {
        var files = DayFiles(toolDir, new[] { @"log\better-genshin-impact{yyyyMMdd}.log" }, day);
        var td = new ToolDay { ToolName = "BetterGI", HasLog = files.Count > 0 };
        var book = new StepBook();
        var config = BetterGiConfig.Load(toolDir, "默认配置");
        string time = "", level = "INF";

        foreach (var line in files.SelectMany(ReadLines))
        {
            if (BgiHeader.Match(line) is { Success: true } h)
            {
                time = h.Groups["t"].Value;
                level = h.Groups["l"].Value;
                continue;
            }
            if (line.Length == 0) continue;

            if (BgiConfig.Match(line) is { Success: true } c)
            {
                book.CloseInterrupted();
                config = BetterGiConfig.Load(toolDir, c.Groups["c"].Value);
                if (withLines) td.AddLine($"{time} ── 開始一條龍：{ChineseScript.ToTraditional(c.Groups["c"].Value)} ──");
                continue;
            }
            if (BgiPlanned.Match(line) is { Success: true } p) td.Planned = Math.Max(td.Planned ?? 0, int.Parse(p.Groups["c"].Value));

            if (BgiStep.Match(line) is { Success: true } s)
            {
                var index = int.Parse(s.Groups["i"].Value);
                var count = int.Parse(s.Groups["n"].Value);
                // 用目前的一條龍設定對出名稱；當天的數量和現在的設定對不上就只能寫第幾項
                if (config != null && config.Enabled.Count == count && index >= 1 && index <= count)
                {
                    book.Open(config.Enabled[index - 1]);
                }
                else
                {
                    book.Open($"第 {index}/{count} 項");
                    td.NamesComparable = false;
                }
            }
            else if (rules.Classify(line) is var kind and not FailureRules.Kind.None)
            {
                if (book.IsOpen) book.Mark(kind);
                else if (kind == FailureRules.Kind.Failure) td.AddProblem(time, line);
            }
            if (BgiEnd.IsMatch(line)) book.CloseNormal();

            if (withLines && level != "DBG")
                td.AddLine(level is "WRN" or "ERR" ? $"{time} [{level}] {line}" : $"{time} {line}");
        }
        book.CloseAtEnd(day);
        td.Steps = book.Results;
        if (config != null && config.Disabled.Count > 0)
        {
            td.Disabled.AddRange(config.Disabled);
            td.DisabledSource = $"BetterGI 一條龍「{ChineseScript.ToTraditional(config.Name)}」目前的設定";
        }
        return td;
    }

    private sealed record BetterGiConfig(string Name, List<string> Enabled, List<string> Disabled)
    {
        public static BetterGiConfig? Load(string toolDir, string name)
        {
            var file = Path.Combine(toolDir, "User", "OneDragon", name + ".json");
            if (!File.Exists(file)) return null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var enabled = new List<string>();
                var disabled = new List<string>();
                foreach (var id in root.GetProperty("TaskOrder").EnumerateArray().Select(e => e.GetString() ?? ""))
                {
                    var label = root.GetProperty("TaskDefinitions").TryGetProperty(id, out var d) ? d.GetString() ?? id : id;
                    var on = root.GetProperty("TaskEnabledList").TryGetProperty(id, out var e) && e.ValueKind == JsonValueKind.True;
                    (on ? enabled : disabled).Add(ChineseScript.ToTraditional(label));
                }
                return new BetterGiConfig(name, enabled, disabled);
            }
            catch
            {
                return null;
            }
        }
    }

    // ───── 絕區零一條龍 ─────

    private static readonly Regex ZzzLine = new(@"^\[(?<t>\d\d:\d\d:\d\d)\.\d+\] \[[^\]]*\] \[(?<l>\w+)\]: (?<m>.*)$", RegexOptions.Compiled);
    private static readonly Regex ZzzDisabled = new(@"返回状态 应用未启用 (?<n>.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex ZzzDone = new(@"指令\[ (?<n>.+?) \] 执行(?<r>成功|失败)", RegexOptions.Compiled);
    private static readonly Regex ZzzNextApp = new(@"指令\[ 执行应用组 [^\]]+ \] 节点 执行应用 -> (?:执行应用|所有应用完成后) 返回状态 (?!应用未启用)", RegexOptions.Compiled);

    private static ToolDay? ParseZzz(GameTask task, string toolDir, DateTime day, FailureRules rules, List<string> snippets, bool withLines)
    {
        var files = DayFiles(toolDir, new[] { @".log\log.txt.{yyyy-MM-dd}", @".log\log.txt" }, day);
        var td = new ToolDay { ToolName = "絕區零一條龍", HasLog = files.Count > 0 };
        var book = new StepBook();
        (string Name, bool Ok, string Line)? last = null;

        foreach (var line in files.SelectMany(ReadLines))
        {
            var m = ZzzLine.Match(line);
            if (!m.Success) continue;
            var message = m.Groups["m"].Value;
            var time = m.Groups["t"].Value;

            if (ZzzDisabled.Match(message) is { Success: true } d)
            {
                var name = ChineseScript.ToTraditional(d.Groups["n"].Value);
                if (!td.Disabled.Contains(name)) td.Disabled.Add(name);
                continue;
            }
            // 每個應用（咖啡店、體力刷本…）結束時會寫「指令[ 名稱 ] 執行成功／失敗」，緊接著應用組換下一個。
            // 應用組自己的每一行都會把上一筆清掉，所以登入遊戲之類應用組外面的指令不會被當成應用。
            if (ZzzDone.Match(message) is { Success: true } done)
            {
                var name = done.Groups["n"].Value;
                if (!name.StartsWith("执行应用组") && name != "一条龙")
                    last = (name, done.Groups["r"].Value == "成功", message);
            }
            if (message.Contains("指令[ 执行应用组 "))
            {
                if (ZzzNextApp.IsMatch(message) && last is { } app)
                {
                    var status = app.Ok ? StepStatus.Ran : rules.IsIgnored(app.Line) ? StepStatus.Ignored : StepStatus.Failed;
                    book.Set(ChineseScript.ToTraditional(app.Name), status);
                }
                last = null;
            }

            var level = m.Groups["l"].Value;
            if (withLines && (level is "ERROR" or "WARNING" || message.Contains("执行成功") || message.Contains("执行失败") || message.Contains("剩余电量")))
                td.AddLine($"{time} {(level is "ERROR" or "WARNING" ? $"[{level}] " : "")}{message}");
        }
        td.Steps = book.Results;
        if (td.Disabled.Count > 0) td.DisabledSource = "這天一條龍的記錄";
        return td;
    }

    // ───── MaaEnd ─────

    private static readonly Regex MaaEndLine = new(@"^\d{4}-\d\d-\d\d (?<t>\d\d:\d\d:\d\d) (?<l>\w+)\s+(?<m>.*)$", RegexOptions.Compiled);
    private static readonly Regex MaaEndPlanned = new(@"开始执行任务, 数量: (?<c>\d+)", RegexOptions.Compiled);
    private static readonly Regex MaaEndEntry = new(@"任务\[\d+\]: entry=(?<n>[^,\s]+)", RegexOptions.Compiled);
    private static readonly Regex MaaEndNoise = new(@"加载导入文件|合并了 \d+ 个|state-changed", RegexOptions.Compiled);

    private static ToolDay? ParseMaaEnd(GameTask task, string toolDir, DateTime day, FailureRules rules, List<string> snippets, bool withLines)
    {
        var files = DayFiles(toolDir, new[] { @"debug\{yyyy-MM-dd}.log", @"debug\{yyyy-MM-dd}-*.log" }, day);
        var td = new ToolDay { ToolName = "MaaEnd", HasLog = files.Count > 0 };
        var labels = MaaLabels.Load(toolDir);
        var book = new StepBook();

        foreach (var line in files.SelectMany(ReadLines))
        {
            var m = MaaEndLine.Match(line);
            if (!m.Success) continue;
            var message = m.Groups["m"].Value;
            var time = m.Groups["t"].Value;

            if (MaaEndPlanned.Match(message) is { Success: true } p)
            {
                var count = int.Parse(p.Groups["c"].Value);
                td.Planned = Math.Max(td.Planned ?? 0, count);
                if (withLines) td.AddLine($"{time} ── 開始執行，排了 {count} 個項目 ──");
            }
            if (MaaEndEntry.Match(message) is { Success: true } e)
            {
                var entry = e.Groups["n"].Value;
                // MaaEnd 的每日記錄看不出單一項目成功或失敗，用全自動每日記下的失敗訊息補上
                var mention = snippets.Where(s => s.Contains($"\"entry\":\"{entry}\"")).ToList();
                var status = mention.Count == 0 ? StepStatus.Ran
                    : mention.All(s => s.Contains("可忽略")) ? StepStatus.Ignored
                    : StepStatus.Failed;
                book.Set(labels.Label(entry), status);
                if (withLines) td.AddLine($"{time}   · {labels.Label(entry)}（{entry}）");
                continue;
            }
            if (withLines && !MaaEndNoise.IsMatch(message))
                td.AddLine($"{time} {m.Groups["l"].Value} {(message.Length > 220 ? message[..220] + "…" : message)}");
        }
        td.Steps = book.Results;

        if (MaaEndConfig.DisabledTasks(toolDir, task.Arguments, labels) is { Count: > 0 } off)
        {
            td.Disabled.AddRange(off);
            td.DisabledSource = "MaaEnd 目前的配置";
        }
        return td;
    }

    /// <summary>MaaFramework 介面檔裡的項目名稱（entry → 顯示名稱，例如 DijiangRewards → 🎁基建任務）。</summary>
    private sealed class MaaLabels
    {
        private static readonly Dictionary<string, (DateTime Stamp, MaaLabels Labels)> Cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);

        public string Label(string key)
        {
            if (_map.TryGetValue(key, out var label)) return label;
            var stripped = Regex.Replace(key, "(Main|Schedule|Start)$", "");
            return _map.TryGetValue(stripped, out label) ? label : key;
        }

        public static MaaLabels Load(string toolDir)
        {
            var file = Path.Combine(toolDir, "interface.json");
            var stamp = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
            lock (Cache)
            {
                if (Cache.TryGetValue(toolDir, out var hit) && hit.Stamp == stamp) return hit.Labels;
            }

            var labels = new MaaLabels();
            try
            {
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                using var root = JsonDocument.Parse(File.ReadAllText(file), options);
                var locale = new Dictionary<string, string>();
                if (root.RootElement.TryGetProperty("languages", out var langs))
                {
                    var rel = langs.TryGetProperty("zh_tw", out var tw) ? tw.GetString()
                        : langs.TryGetProperty("zh_cn", out var cn) ? cn.GetString() : null;
                    if (rel != null && File.Exists(Path.Combine(toolDir, rel)))
                    {
                        using var loc = JsonDocument.Parse(File.ReadAllText(Path.Combine(toolDir, rel)), options);
                        foreach (var p in loc.RootElement.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String) locale[p.Name] = p.Value.GetString()!;
                    }
                }

                void AddTasks(JsonElement doc)
                {
                    if (!doc.TryGetProperty("task", out var tasks) || tasks.ValueKind != JsonValueKind.Array) return;
                    foreach (var t in tasks.EnumerateArray())
                    {
                        var name = t.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        var label = t.TryGetProperty("label", out var l) ? l.GetString() ?? name : name;
                        if (label.StartsWith('$')) label = locale.TryGetValue(label[1..], out var text) ? text : name;
                        if (name.Length > 0) labels._map[name] = label;
                        if (t.TryGetProperty("entry", out var e) && e.GetString() is { Length: > 0 } entry) labels._map[entry] = label;
                    }
                }

                AddTasks(root.RootElement);
                if (root.RootElement.TryGetProperty("import", out var imports))
                {
                    foreach (var imp in imports.EnumerateArray())
                    {
                        var path = Path.Combine(toolDir, imp.GetString() ?? "");
                        if (!File.Exists(path)) continue;
                        try
                        {
                            using var doc = JsonDocument.Parse(File.ReadAllText(path), options);
                            AddTasks(doc.RootElement);
                        }
                        catch
                        {
                            // 單一檔案壞掉不影響其他
                        }
                    }
                }
            }
            catch
            {
                // 讀不到就顯示原本的 entry 名稱
            }

            lock (Cache) Cache[toolDir] = (stamp, labels);
            return labels;
        }
    }

    private static class MaaEndConfig
    {
        /// <summary>這個任務用的 MaaEnd 配置（-i 指定的，沒指定就是最後使用的）裡沒勾的項目。</summary>
        public static List<string> DisabledTasks(string toolDir, string? arguments, MaaLabels labels)
        {
            var result = new List<string>();
            var file = Path.Combine(toolDir, "config", "mxu-MaaEnd.json");
            if (!File.Exists(file)) return result;
            try
            {
                var wanted = Regex.Match(arguments ?? "", "-i\\s+(?:\"(?<n>[^\"]+)\"|(?<n>\\S+))").Groups["n"].Value;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var lastId = root.TryGetProperty("lastActiveInstanceId", out var l) ? l.GetString() : null;
                foreach (var inst in root.GetProperty("instances").EnumerateArray())
                {
                    var name = inst.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var id = inst.TryGetProperty("id", out var i) ? i.GetString() : null;
                    if (wanted.Length > 0 ? name != wanted : id != lastId) continue;
                    if (!inst.TryGetProperty("tasks", out var tasks)) break;
                    foreach (var t in tasks.EnumerateArray())
                    {
                        var taskName = t.TryGetProperty("taskName", out var tn) ? tn.GetString() ?? "" : "";
                        var enabled = !t.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
                        if (!enabled && !taskName.StartsWith("__")) result.Add(labels.Label(taskName));
                    }
                    break;
                }
            }
            catch
            {
                // 設定檔格式不認得就不顯示
            }
            return result;
        }
    }

    // ───── 共用 ─────

    /// <summary>某一天的記錄檔：{yyyyMMdd}、{yyyy-MM-dd} 換成日期；沒有日期的檔名只在最後修改日是這天時才算。</summary>
    private static List<string> DayFiles(string toolDir, IEnumerable<string> patterns, DateTime day)
    {
        var files = new List<string>();
        foreach (var pattern in patterns)
        {
            var dated = pattern.Contains('{');
            var rel = pattern.Replace("{yyyyMMdd}", day.ToString("yyyyMMdd")).Replace("{yyyy-MM-dd}", day.ToString("yyyy-MM-dd"));
            var full = Path.Combine(toolDir, rel);
            var dir = Path.GetDirectoryName(full)!;
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> found;
            try
            {
                found = Directory.GetFiles(dir, Path.GetFileName(full));
            }
            catch
            {
                continue;
            }
            foreach (var f in found)
            {
                if (!dated && File.GetLastWriteTime(f).Date != day) continue;
                if (!files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
            }
        }
        return files.OrderBy(File.GetLastWriteTime).ToList();
    }

    /// <summary>讀取工具可能正在寫入的記錄檔。</summary>
    private static IEnumerable<string> ReadLines(string path)
    {
        FileStream fs;
        try
        {
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch
        {
            yield break;
        }
        using (fs)
        using (var reader = new StreamReader(fs, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
        {
            while (reader.ReadLine() is { } line)
                yield return line.TrimStart('\uFEFF');
        }
    }

    private static void AddLine(this ToolDay td, string line)
    {
        td.Lines.Add(line);
        if (td.Lines.Count > MaxLines)
        {
            td.Lines.RemoveRange(0, td.Lines.Count - MaxLines);
            td.LinesTruncated = true;
        }
    }

    private static void AddProblem(this ToolDay td, string time, string text)
    {
        if (td.Problems.Count >= 10) return;
        text = text.Trim();
        if (text.Length > 160) text = text[..160] + "…";
        td.Problems.Add($"{time} {text}".Trim());
    }

    /// <summary>依序記下各項目的結果；同一個項目跑了好幾次時取最好的結果。</summary>
    private sealed class StepBook
    {
        private readonly List<string> _order = new();
        private readonly Dictionary<string, StepStatus> _best = new();
        private readonly HashSet<string> _hadTrouble = new();
        private string? _open;
        private StepStatus _openStatus;

        public bool IsOpen => _open != null;

        public List<StepResult> Results => _order
            .Select(n => new StepResult(n, _best[n], _best[n] == StepStatus.Ran && _hadTrouble.Contains(n)))
            .ToList();

        public void Open(string name)
        {
            CloseNormal();
            _open = name;
            _openStatus = StepStatus.Ran;
        }

        public void Mark(FailureRules.Kind kind)
        {
            if (_open == null) return;
            if (kind == FailureRules.Kind.Failure) _openStatus = StepStatus.Failed;
            else if (kind == FailureRules.Kind.Ignored && _openStatus == StepStatus.Ran) _openStatus = StepStatus.Ignored;
        }

        public void CloseNormal()
        {
            if (_open != null) Set(_open, _openStatus);
            _open = null;
        }

        /// <summary>工具重新開啟或被關掉時，正在跑的項目沒有正常結束。</summary>
        public void CloseInterrupted()
        {
            if (_open != null) Set(_open, _openStatus == StepStatus.Ran ? StepStatus.Interrupted : _openStatus);
            _open = null;
        }

        /// <summary>記錄讀完了：今天的可能還在跑，算正常；以前的就是中途被關掉。</summary>
        public void CloseAtEnd(DateTime day)
        {
            if (day >= DateTime.Today) CloseNormal();
            else CloseInterrupted();
        }

        public void Set(string name, StepStatus status)
        {
            if (status is StepStatus.Failed or StepStatus.Interrupted) _hadTrouble.Add(name);
            if (!_best.TryGetValue(name, out var current))
            {
                _order.Add(name);
                _best[name] = status;
            }
            else if (status < current)
            {
                // 列舉順序就是好壞順序：Ran 最好、Failed 最差
                _best[name] = status;
            }
        }
    }
}
