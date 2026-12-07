using System.Text.Json;
using AutoDaily.Services;

namespace AutoDaily.Models;

public enum RunState
{
    Idle,
    Queued,
    Running,
    Success,
    Warning,
    /// <summary>程式結束了，但記錄檔顯示任務沒有真的完成。</summary>
    Incomplete,
    Failed,
    Timeout,
    Stopped,
}

public enum PostAction
{
    None,
    CloseApp,
    Sleep,
    Shutdown,
}

/// <summary>按「停止」時要關掉哪些程式。</summary>
public enum StopBehavior
{
    /// <summary>關閉自動化程式，遊戲（含啟動器、模擬器）留著，可以直接接手。</summary>
    KeepGame,
    /// <summary>什麼都不關，只停止本程式的排程與監看。</summary>
    KeepAll,
    /// <summary>自動化程式與遊戲都關閉。</summary>
    CloseAll,
}

public sealed class AppSettings
{
    public PostAction PostAction { get; set; } = PostAction.None;

    /// <summary>按「停止」時要關掉哪些程式。</summary>
    public StopBehavior StopBehavior { get; set; } = StopBehavior.KeepGame;

    /// <summary>每個任務之間的等待秒數。</summary>
    public int DelayBetweenSeconds { get; set; } = 10;

    /// <summary>執行期間把電腦靜音，跑完（含中止）再恢復。</summary>
    public bool MuteDuringRun { get; set; } = true;

    /// <summary>不需要等待它結束的背景程式（例如常駐的 adb）。</summary>
    public string IgnoreProcesses { get; set; } =
        "conhost.exe; adb.exe; WerFault.exe; UnityCrashHandler64.exe; CrashReportClient.exe";

    public bool ScheduleEnabled { get; set; }
    public string ScheduleTime { get; set; } = "05:00";
    public bool ScheduleCatchUp { get; set; }
    public bool ScheduleWake { get; set; }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, ConfigService.JsonOptions), ConfigService.JsonOptions)!;
}

public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<GameTask> Tasks { get; set; } = new();
}
