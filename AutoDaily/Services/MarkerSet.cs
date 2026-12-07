using System.Text.RegularExpressions;

namespace AutoDaily.Services;

/// <summary>
/// 一組「記錄檔裡要找的文字」：每行一個，re: 開頭是正規表示式，# 開頭是註解。
/// 一般文字以簡體比對（繁體、簡體寫法都認得）；正規表示式原文、簡體各試一次。
/// </summary>
public sealed class MarkerSet
{
    private sealed record Marker(string Text, Regex? Pattern);

    private readonly List<Marker> _markers;

    private MarkerSet(List<Marker> markers) => _markers = markers;

    public static readonly MarkerSet Empty = new(new List<Marker>());

    public bool IsEmpty => _markers.Count == 0;
    public int Count => _markers.Count;

    public static MarkerSet Parse(string? text)
    {
        var list = new List<Marker>();
        foreach (var line in SplitLines(text))
        {
            if (line.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    list.Add(new Marker(line, new Regex(line[3..], RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                        TimeSpan.FromMilliseconds(200))));
                }
                catch (ArgumentException ex)
                {
                    Logger.Write($"　正規表示式有誤，已略過：{line}（{ex.Message}）", LogLevel.Warn);
                }
            }
            else
            {
                list.Add(new Marker(ChineseScript.ToSimplified(line), null));
            }
        }
        return new MarkerSet(list);
    }

    /// <summary>第一個符合的位置，沒有就 -1。<paramref name="simplified"/> 是同一行轉成簡體（長度相同）。</summary>
    public int Match(string line, string simplified)
    {
        foreach (var m in _markers)
        {
            if (m.Pattern == null)
            {
                var i = simplified.IndexOf(m.Text, StringComparison.OrdinalIgnoreCase);
                if (i >= 0) return i;
                continue;
            }
            try
            {
                var r = m.Pattern.Match(line);
                if (!r.Success && !ReferenceEquals(line, simplified)) r = m.Pattern.Match(simplified);
                if (r.Success) return r.Index;
            }
            catch (RegexMatchTimeoutException)
            {
                // 很長的一行比對逾時，當作不符合
            }
        }
        return -1;
    }

    public bool IsMatch(string line) => Match(line, ChineseScript.ToSimplified(line)) >= 0;

    private static IEnumerable<string> SplitLines(string? text) =>
        (text ?? "")
        .Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.Length > 0 && !l.StartsWith('#'));
}

/// <summary>某一行記錄算不算失敗：依任務的「代表沒完成的文字」與「可以忽略的失敗」判斷。</summary>
public sealed class FailureRules
{
    private readonly MarkerSet _failure;
    private readonly MarkerSet _ignore;

    public FailureRules(string? failureMarkers, string? ignoredFailures)
    {
        _failure = MarkerSet.Parse(failureMarkers);
        _ignore = MarkerSet.Parse(ignoredFailures);
    }

    public enum Kind { None, Failure, Ignored }

    public Kind Classify(string line)
    {
        if (_failure.IsEmpty) return Kind.None;
        var simplified = ChineseScript.ToSimplified(line);
        if (_failure.Match(line, simplified) < 0) return Kind.None;
        return _ignore.Match(line, simplified) >= 0 ? Kind.Ignored : Kind.Failure;
    }

    /// <summary>這段文字（例如項目名稱）是否在忽略清單裡。</summary>
    public bool IsIgnored(string text) => !_ignore.IsEmpty && _ignore.IsMatch(text);
}
