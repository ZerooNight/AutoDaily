using System.Runtime.InteropServices;

namespace AutoDaily.Services;

/// <summary>
/// 繁簡轉換（用 Windows 內建的 LCMapStringEx）。各工具的記錄檔多半是簡體，
/// 使用者習慣打繁體，比對前兩邊都轉成簡體，「地脈花」也能對到「地脉花」。
/// </summary>
public static class ChineseScript
{
    private const uint LcmapSimplifiedChinese = 0x02000000;
    private const uint LcmapTraditionalChinese = 0x04000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(string lpLocaleName, uint dwMapFlags, string lpSrcStr, int cchSrc,
        [Out] char[]? lpDestStr, int cchDest, IntPtr lpVersionInformation, IntPtr lpReserved, IntPtr sortHandle);

    /// <summary>轉成簡體；沒有中日韓文字或轉換後長度不同（位置會對不上）時傳回原字串。</summary>
    public static string ToSimplified(string text)
    {
        if (!HasCjk(text)) return text;
        var buffer = new char[text.Length];
        var written = LCMapStringEx("zh-CN", LcmapSimplifiedChinese, text, text.Length, buffer, buffer.Length,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return written == text.Length ? new string(buffer) : text;
    }

    /// <summary>轉成繁體（只用來顯示，例如把 BetterGI 的「领取尘歌壶奖励」顯示成「領取塵歌壺獎勵」）。</summary>
    public static string ToTraditional(string text)
    {
        if (!HasCjk(text)) return text;
        var buffer = new char[text.Length];
        var written = LCMapStringEx("zh-TW", LcmapTraditionalChinese, text, text.Length, buffer, buffer.Length,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return written == text.Length ? new string(buffer) : text;
    }

    private static bool HasCjk(string text)
    {
        foreach (var c in text)
            if (c >= '⺀' && c < '\uD800') return true;
        return false;
    }
}
