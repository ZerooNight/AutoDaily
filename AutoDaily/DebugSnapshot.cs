#if DEBUG
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AutoDaily.Models;
using AutoDaily.ViewModels;
using AutoDaily.Views;

namespace AutoDaily;

/// <summary>
/// 開發用：把畫面輸出成 PNG 以便檢查版面。
/// AutoDaily.exe --snapshot out.png [--view main|edit|settings|confirm] [--demo]
/// </summary>
internal static class DebugSnapshot
{
    public static bool TryRun(string[] args)
    {
        var t = Array.IndexOf(args, "--test-runner");
        if (t >= 0 && t + 1 < args.Length)
        {
            var report = Task.Run(RunnerSelfTest).GetAwaiter().GetResult();
            File.WriteAllText(args[t + 1], report);
            Environment.Exit(0);
        }

        // 用一份設定檔試跑「舊預設換成新版」，列出每個任務哪些欄位會被換掉
        var cc = Array.IndexOf(args, "--check-config");
        if (cc >= 0 && cc + 2 < args.Length)
        {
            var cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(args[cc + 1]), Services.ConfigService.JsonOptions)!;
            var report = new System.Text.StringBuilder();
            foreach (var task in cfg.Tasks)
            {
                var before = (task.SuccessMarkers, task.FailureMarkers, task.GameProcesses, task.IgnoredFailures);
                Services.Presets.FillMissing(task);
                report.AppendLine($"[{task.Name}] 完成文字{(before.SuccessMarkers == task.SuccessMarkers ? "不變" : "→新版")}、" +
                                  $"未完成文字{(before.FailureMarkers == task.FailureMarkers ? "不變" : "→新版")}、" +
                                  $"遊戲程式{(before.GameProcesses == task.GameProcesses ? "不變" : $"→ {task.GameProcesses}")}、" +
                                  $"忽略清單{(before.IgnoredFailures == null ? $"→ {task.IgnoredFailures}" : "不變")}");
            }
            report.AppendLine($"按停止時={cfg.Settings.StopBehavior}");
            File.WriteAllText(args[cc + 2], report.ToString());
            Environment.Exit(0);
        }

        // 用一份設定檔，逐日列出每日紀錄會提醒的內容（檢查會不會太吵）
        var sr = Array.IndexOf(args, "--scan-report");
        if (sr >= 0 && sr + 3 < args.Length)
        {
            var cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(args[sr + 1]), Services.ConfigService.JsonOptions)!;
            Services.Logger.DirOverride = args[sr + 2];
            var sb = new System.Text.StringBuilder();
            for (var d = DateTime.Today.AddDays(-21); d <= DateTime.Today; d = d.AddDays(1))
            {
                foreach (var r in Services.DailyReport.Build(d, cfg.Tasks).Where(r => r.Tool is { HasLog: true }))
                {
                    var steps = r.Tool!.Steps;
                    sb.AppendLine($"{d:MM-dd} {r.Task.Name,-8} 項目 {steps.Count,2}（✗{steps.Count(s => s.Status == Services.StepStatus.Failed)}）" +
                                  $" 排 {r.Tool.Planned?.ToString() ?? "-",2}  {string.Join(" / ", r.Warnings)}");
                }
            }
            File.WriteAllText(args[sr + 3], sb.ToString());
            Environment.Exit(0);
        }

        var tr = Array.IndexOf(args, "--test-report");
        if (tr >= 0 && tr + 1 < args.Length)
        {
            var sb = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            DailyReportSelfTest(sb);
            sb.AppendLine($"耗時 {sw.Elapsed.TotalSeconds:F1} 秒");
            File.WriteAllText(args[tr + 1], sb.ToString());
            Environment.Exit(0);
        }

        var a = Array.IndexOf(args, "--test-audio");
        if (a >= 0 && a + 1 < args.Length)
        {
            File.WriteAllText(args[a + 1], AudioSelfTest());
            Environment.Exit(0);
        }

        var i = Array.IndexOf(args, "--snapshot");
        if (i < 0 || i + 1 >= args.Length) return false;
        var path = args[i + 1];
        var v = Array.IndexOf(args, "--view");
        var view = v >= 0 && v + 1 < args.Length ? args[v + 1] : "main";

        var vm = new MainViewModel();
        if (args.Contains("--demo")) vm.ApplyDemoState();

        var editTask = vm.Tasks[0].Clone();
        var pr = Array.IndexOf(args, "--preset");
        if (pr >= 0 && pr + 1 < args.Length && Services.Presets.All.FirstOrDefault(p => p.Key == args[pr + 1]) is { } preset)
            Services.Presets.Apply(editTask, preset);
        var ex = Array.IndexOf(args, "--exe");
        if (ex >= 0 && ex + 1 < args.Length) editTask.ExePath = args[ex + 1];

        // 每日紀錄：可用 --tasks-from 指定設定檔（例如實際用的 config.json）、--date 指定日期
        var tf = Array.IndexOf(args, "--tasks-from");
        var reportTasks = tf >= 0 && tf + 1 < args.Length
            ? System.Text.Json.JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(args[tf + 1]), Services.ConfigService.JsonOptions)!.Tasks
            : vm.Tasks.ToList();
        var dt = Array.IndexOf(args, "--date");
        DateTime? reportDay = dt >= 0 && dt + 1 < args.Length ? DateTime.Parse(args[dt + 1]) : null;
        // 只讀不寫：主畫面物件已經建好，之後不會再寫入這個資料夾
        var lf = Array.IndexOf(args, "--logs-from");
        if (lf >= 0 && lf + 1 < args.Length && view == "report") Services.Logger.DirOverride = args[lf + 1];

        Window window = view switch
        {
            "report" => new DailyReportWindow(reportTasks, reportDay),
            "edit" => new TaskEditWindow(editTask, isNew: false),
            "settings" => new SettingsWindow(vm.Settings.Clone()),
            _ => new MainWindow(vm),
        };
        if (args.Contains("--full")) window.MaxHeight = 4000;
        var h = Array.IndexOf(args, "--height");
        if (h >= 0 && h + 1 < args.Length && double.TryParse(args[h + 1], out var height))
        {
            window.MaxHeight = Math.Max(window.MaxHeight, height);
            window.Height = height;
        }
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        window.ShowActivated = false;
        window.Show();
        Pump(TimeSpan.FromMilliseconds(700));
        if (window is DailyReportWindow reportWindow)
        {
            var until = DateTime.Now.AddSeconds(30);
            while (!reportWindow.Ready.IsCompleted && DateTime.Now < until) Pump(TimeSpan.FromMilliseconds(200));
            Pump(TimeSpan.FromMilliseconds(400));
            // --expand：展開第一張卡片的原始記錄
            if (args.Contains("--expand") && FindChild<System.Windows.Controls.Primitives.ToggleButton>(reportWindow) is { } toggle)
            {
                toggle.IsChecked = true;
                Pump(TimeSpan.FromMilliseconds(400));
            }
        }
        var s = Array.IndexOf(args, "--scroll");
        if ((args.Contains("--scroll-end") || s >= 0) && FindChild<System.Windows.Controls.ScrollViewer>(window) is { } scroller)
        {
            var fraction = s >= 0 && s + 1 < args.Length && double.TryParse(args[s + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 1.0;
            scroller.ScrollToVerticalOffset(scroller.ScrollableHeight * fraction);
            Pump(TimeSpan.FromMilliseconds(300));
        }

        var root = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(root);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var fs = File.Create(path)) encoder.Save(fs);

        // 直接結束：示範狀態是「執行中」，正常關閉會跳出確認視窗
        Environment.Exit(0);
        return true;
    }

    /// <summary>用 cmd / powershell / ping 模擬各種工具行為，驗證「何時算完成」的判斷。</summary>
    private static async Task<string> RunnerSelfTest()
    {
        var sb = new System.Text.StringBuilder();
        Services.Logger.Logged += e => { lock (sb) sb.AppendLine($"    log[{e.Level}] {e.Message}"); };
        var settings = new AppSettings();
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        async Task Case(string name, string args, string games, bool killGame, int timeoutMin, Func<RunState, double, bool> expect,
            int cancelAfterMs = 0, int gameStartMin = 0)
        {
            var task = new GameTask
            {
                Name = name, ExePath = cmd, Arguments = args, GameProcesses = games, KillGameAfter = killGame,
                TimeoutMinutes = timeoutMin, GameStartTimeoutMinutes = gameStartMin,
            };
            using var cts = new CancellationTokenSource();
            if (cancelAfterMs > 0) cts.CancelAfter(cancelAfterMs);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (state, msg, _) = await Services.TaskRunner.RunOnceAsync(task, settings, cts.Token);
            var secs = sw.Elapsed.TotalSeconds;
            var pingLeft = System.Diagnostics.Process.GetProcessesByName("PING").Length;
            lock (sb) sb.AppendLine($"{(expect(state, secs) ? "PASS" : "FAIL")} {name}: {state} '{msg}' in {secs:F1}s, PING left={pingLeft}");
            Services.TaskRunner.KillByNames(new[] { "PING.EXE" });
        }

        // 1. 啟動器開完子程式就自己結束 → 必須等子程式（約 6 秒）
        await Case("launcher-exits-early", "/c start \"\" /b powershell -NoProfile -Command Start-Sleep 6", "", false, 5,
            (s, t) => t >= 5.5);
        // 2. 工具開了「遊戲」(ping) 之後自己跑 3 秒結束 → 不等遊戲；完成後關閉遊戲
        await Case("ignore-game-and-kill", "/c start \"\" /min ping -n 120 127.0.0.1 & powershell -NoProfile -Command Start-Sleep 3", "PING.EXE", true, 5,
            (s, t) => t < 20 && System.Diagnostics.Process.GetProcessesByName("PING").Length == 0, gameStartMin: 1);
        // 3. 使用者中止 → 關閉工具，狀態為 Stopped
        await Case("user-stop", "/c powershell -NoProfile -Command Start-Sleep 60", "", false, 5,
            (s, t) => s == RunState.Stopped && t < 15, cancelAfterMs: 3000);
        // 3a. 按停止時的三種處理：「遊戲」(ping) 與「工具」(powershell) 各自有沒有留著
        async Task StopCase(string name, StopBehavior behavior, bool expectGame, bool expectTool)
        {
            Services.TaskRunner.KillByNames(new[] { "PING.EXE" });
            var started = DateTime.Now;
            var task = new GameTask
            {
                Name = name, ExePath = cmd, GameProcesses = "PING.EXE", KillGameAfter = false,
                TimeoutMinutes = 5, GameStartTimeoutMinutes = 0,
                Arguments = "/c start \"\" /min ping -n 120 127.0.0.1 & powershell -NoProfile -Command Start-Sleep 60",
            };
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(4000);
            var (state, msg, _) = await Services.TaskRunner.RunOnceAsync(task, new AppSettings { StopBehavior = behavior }, cts.Token);
            await Task.Delay(1000);

            var game = System.Diagnostics.Process.GetProcessesByName("PING").Length > 0;
            var tools = System.Diagnostics.Process.GetProcessesByName("powershell")
                .Where(p => { try { return p.StartTime >= started; } catch { return false; } }).ToList();
            var tool = tools.Count > 0;
            lock (sb) sb.AppendLine($"{(state == RunState.Stopped && game == expectGame && tool == expectTool ? "PASS" : "FAIL")} {name}: {state} 遊戲還在={game} 工具還在={tool}");

            foreach (var p in tools)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                p.Dispose();
            }
            Services.TaskRunner.KillByNames(new[] { "PING.EXE" });
        }

        await StopCase("stop-keep-game", StopBehavior.KeepGame, expectGame: true, expectTool: false);
        await StopCase("stop-keep-all", StopBehavior.KeepAll, expectGame: true, expectTool: true);
        await StopCase("stop-close-all", StopBehavior.CloseAll, expectGame: false, expectTool: false);

        // 3b. 工具開著但遊戲一直沒出現（MaaEnd 沒設定自動執行）→ 1 分鐘後判定失敗並關閉工具
        await Case("game-never-starts", "/c powershell -NoProfile -Command Start-Sleep 300", "NeverStartedGame.exe", false, 5,
            (s, t) => s == RunState.Failed && t >= 59 && t < 75, gameStartMin: 1);
        // 4. 結束代碼非 0 → Warning
        await Case("exit-code", "/c exit 3", "", false, 5, (s, _) => s == RunState.Warning);
        // 5. 找不到程式 → Failed
        var missing = new GameTask { Name = "missing", ExePath = @"C:\nope\nothing.exe" };
        var (ms, mm, _) = await Services.TaskRunner.RunOnceAsync(missing, settings, CancellationToken.None);
        sb.AppendLine($"{(ms == RunState.Failed ? "PASS" : "FAIL")} missing-exe: {ms} '{mm}'");

        CursorKeeperSelfTest(sb);
        sb.AppendLine(AudioSelfTest());
        await MuMuSelfTest(sb);
        await CloseCopiesSelfTest(sb, settings, cmd);
        await LogCheckSelfTest(sb, settings, cmd);
        ReplayRealLogs(sb);
        DailyReportSelfTest(sb);
        return sb.ToString();
    }

    /// <summary>用各工具的真實記錄檢查每日紀錄的整理結果（找不到工具或記錄就略過）。</summary>
    private static void DailyReportSelfTest(System.Text.StringBuilder sb)
    {
        var tools = Environment.GetEnvironmentVariable("AUTODAILY_TOOLS") is { Length: > 0 } custom ? custom : @"D:\Auto";
        GameTask? Make(string preset, string exe)
        {
            var path = Path.Combine(tools, exe);
            if (!File.Exists(path)) return null;
            var t = Services.Presets.CreateTask(Services.Presets.All.First(p => p.Key == preset));
            t.ExePath = path;
            return t;
        }

        string Steps(Services.TaskDayReport r) =>
            string.Join(" ", r.Tool?.Steps.Select(s => (s.Status == Services.StepStatus.Ran ? "✓" : s.Status == Services.StepStatus.Failed ? "✗" : "·") + s.Name) ?? Array.Empty<string>());

        void Check(string name, GameTask? task, DateTime day, Func<Services.TaskDayReport, bool> expect)
        {
            if (task == null)
            {
                sb.AppendLine($"SKIP {name}: 找不到工具");
                return;
            }
            var r = Services.DailyReport.Build(day, new[] { task })[0];
            if (r.Tool is not { HasLog: true })
            {
                sb.AppendLine($"SKIP {name}: {day:M/d} 的記錄已被工具刪除");
                return;
            }
            sb.AppendLine($"{(expect(r) ? "PASS" : "FAIL")} {name}: 排了={r.Tool.Planned} 項目=[{Steps(r)}] " +
                          $"沒啟用={string.Join("、", r.Tool.Disabled)} 警告={string.Join(" / ", r.Warnings)}");
        }

        var endfield = Make("endfield", @"MaaEnd-win-x86_64-v2.2.0\MaaEnd.exe");
        // 11/26：只跑了 2 項（11/25 單獨測試後忘了打開其他項目）→ 要提醒少跑、列出拜訪好友等
        Check("report-maaend-missing", endfield, new DateTime(2026, 11, 26),
            r => r.Tool!.Planned == 2 && r.RecentMaxPlanned == 10 && r.Missing.Any(m => m.Contains("拜訪好友")) && r.Warnings.Count == 1);
        // 12/04：已經錯了 9 天，前一週也都只有 2 項 → 仍要靠「排了幾個」抓到
        Check("report-maaend-long-broken", endfield, new DateTime(2026, 12, 4),
            r => r.Tool!.Planned == 2 && r.RecentMaxPlanned == 10 && r.Missing.Any(m => m.Contains("基建任務")));
        // 11/24：正常的 10 項 → 不提醒
        Check("report-maaend-normal", endfield, new DateTime(2026, 11, 24),
            r => r.Tool!.Planned == 10 && r.Warnings.Count == 0 && r.Tool.Steps.Any(s => s.Name.Contains("基建任務")));

        // 12/04：第一次「啟動遊戲」失敗、重跑成功；勝者的暴打場 16:54 失敗、18:41 手動再跑成功 → 都算有跑，但標「重跑後成功」
        Check("report-dudul", Make("dudul", @"MaaDuDuL-win-x86_64-v1.4.0\MaaDuDuL.exe"), new DateTime(2026, 12, 4),
            r => r.Tool!.Steps.Count >= 10
                 && r.Tool.Steps.Any(s => s.Name.Contains("啟動遊戲") && s.Status == Services.StepStatus.Ran && s.FailedEarlier)
                 && r.Tool.Steps.Any(s => s.Name.Contains("勝者的暴打場") && s.Status == Services.StepStatus.Ran && s.FailedEarlier));

        // 12/04：BetterGI 一條龍 3 項，名稱從一條龍設定對出來、轉成繁體
        Check("report-genshin", Make("genshin", @"BetterGI\BetterGI.exe"), new DateTime(2026, 12, 4),
            r => r.Tool!.Planned == 3 && r.Tool.NamesComparable
                 && r.Tool.Steps.Select(s => s.Name).SequenceEqual(new[] { "自動地脈花", "領取每日獎勵", "領取塵歌壺獎勵" })
                 && r.Tool.Disabled.Contains("領取郵件"));

        // 12/01：絕區零各應用；麗都城募失敗；沒啟用的應用從記錄讀出來
        Check("report-zzz", Make("zzz", @"ZZZ\OneDragon-Launcher.exe"), new DateTime(2026, 12, 1),
            r => r.Tool!.Steps.Any(s => s.Name == "咖啡店" && s.Status == Services.StepStatus.Ran)
                 && r.Tool.Steps.Any(s => s.Name == "麗都城募" && s.Status == Services.StepStatus.Failed)
                 && !r.Tool.Steps.Any(s => s.Name.Contains("登錄") || s.Name.Contains("登录"))
                 && r.Tool.Disabled.Contains("鋤大地"));
    }

    /// <summary>
    /// 靜音所有播放裝置再恢復（不到一秒），確認：全部變靜音、有留下恢復紀錄、
    /// 恢復後每個裝置都回到原本狀態（原本靜音的維持靜音）。
    /// </summary>
    private static string AudioSelfTest()
    {
        try
        {
            if (Services.SystemAudio.HasPendingRestore) Services.SystemAudio.Restore();
            var before = Services.SystemAudio.Snapshot();
            if (before.Count == 0) return "SKIP audio-mute: 沒有可用的播放裝置";

            var count = Services.SystemAudio.MuteAll();
            var during = Services.SystemAudio.Snapshot();
            var pending = Services.SystemAudio.HasPendingRestore;
            var restoredCount = Services.SystemAudio.Restore();
            var after = Services.SystemAudio.Snapshot();

            var expected = before.Values.Count(m => !m);
            var allMuted = during.Values.All(m => m);
            var backToBefore = before.All(kv => after.TryGetValue(kv.Key, out var m) && m == kv.Value);
            var ok = allMuted && backToBefore && count == expected && restoredCount == expected
                     && pending == (expected > 0) && !Services.SystemAudio.HasPendingRestore;
            return $"{(ok ? "PASS" : "FAIL")} audio-mute: {before.Count} 個播放裝置，原本靜音 {before.Count - expected} 個；" +
                   $"靜音了 {count} 個、全部靜音={allMuted}、有恢復紀錄={pending}、恢復了 {restoredCount} 個、回到原狀={backToBefore}";
        }
        catch (Exception ex)
        {
            if (Services.SystemAudio.HasPendingRestore) Services.SystemAudio.Restore();
            return $"FAIL audio-mute: {ex.GetType().Name} {ex.Message}";
        }
    }

    /// <summary>
    /// 用真的 MuMuManager 查詢模擬器狀態。只做查詢與「已經開著」的判斷，
    /// 不會啟動或關閉使用者的模擬器。
    /// </summary>
    private static async Task MuMuSelfTest(System.Text.StringBuilder sb)
    {
        // 解讀 JSON（不需要 MuMu）
        var single = Services.MuMu.Parse("{\"index\":\"0\",\"name\":\"Android Device\",\"is_process_started\":true,\"is_android_started\":true,\"player_state\":\"start_finished\"}", 0);
        var all = Services.MuMu.Parse("{\"0\":{\"index\":\"0\",\"name\":\"A\",\"is_android_started\":false,\"is_process_started\":true,\"player_state\":\"starting_rom\"},\"2\":{\"index\":\"2\",\"name\":\"B\"}}", 0);
        var error = Services.MuMu.Parse("{\n  \"errcode\": -200,\n  \"errmsg\": \"player index not found\"\n}", 56);
        var garbage = Services.MuMu.Parse("", 1);
        var parseOk = single.Players is [{ Index: 0, Ready: true }]
                      && all.Players is [{ Index: 0, Ready: false, ProcessStarted: true }, { Index: 2, Ready: false, ProcessStarted: false }]
                      && error.Players.Count == 0 && error.Error == "player index not found"
                      && garbage.Error != null;
        sb.AppendLine($"{(parseOk ? "PASS" : "FAIL")} mumu-parse: single={single.Players.Count} all={all.Players.Count} error='{error.Error}' empty='{garbage.Error}'");

        var manager = Services.MuMu.FindManager();
        if (manager == null)
        {
            sb.AppendLine("SKIP mumu-real: 這台電腦找不到 MuMuManager.exe");
            return;
        }

        var (players, queryError) = await Services.MuMu.QueryAllAsync(manager);
        var resolvedFromDir = Services.MuMu.ResolveManager(Path.GetDirectoryName(Path.GetDirectoryName(manager)));
        var resolvedFromOtherExe = Services.MuMu.ResolveManager(Path.Combine(Path.GetDirectoryName(manager)!, "adb.exe"));
        sb.AppendLine($"{(players.Count > 0 && resolvedFromDir == manager && resolvedFromOtherExe == manager ? "PASS" : "FAIL")} mumu-query: {manager} → " +
                      string.Join("、", players.Select(p => $"#{p.Index} {p.Name} {p.StateText}")) + (queryError != null ? $" 錯誤={queryError}" : ""));

        // 不存在的編號 → 直接失敗、不重試
        var missing = new GameTask { Name = "mumu-missing", StartEmulator = true, EmulatorPath = manager, EmulatorIndex = 99 };
        var missingResult = await Services.MuMu.EnsureRunningAsync(missing, null, CancellationToken.None);
        sb.AppendLine($"{(missingResult is { State: RunState.Failed, Retryable: false } ? "PASS" : "FAIL")} mumu-missing-index: {missingResult?.State} '{missingResult?.Message}'");

        // 已經開著的模擬器 → 不重開、馬上通過
        if (players.FirstOrDefault(p => p.Ready) is { } running)
        {
            var task = new GameTask { Name = "mumu-running", StartEmulator = true, EmulatorPath = "", EmulatorIndex = running.Index };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await Services.MuMu.EnsureRunningAsync(task, null, CancellationToken.None);
            sb.AppendLine($"{(result == null && sw.Elapsed < TimeSpan.FromSeconds(5) ? "PASS" : "FAIL")} mumu-already-running: #{running.Index} {(result == null ? "可以直接使用" : result.Message)} in {sw.Elapsed.TotalSeconds:F1}s");
        }
        else
        {
            sb.AppendLine("SKIP mumu-already-running: 目前沒有開著的模擬器（測試不會自己開模擬器）");
        }
    }

    /// <summary>工具已經開著時，要先關掉舊的再啟動新的；用複製出來的 cmd.exe 當作「工具」。</summary>
    private static async Task CloseCopiesSelfTest(System.Text.StringBuilder sb, AppSettings settings, string cmd)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "autodaily-copytest")).FullName;
        var fake = Path.Combine(dir, "fake-tool.exe");
        File.Copy(cmd, fake, overwrite: true);

        var old = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fake, "/c ping -n 120 127.0.0.1 >nul")
        {
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        await Task.Delay(1000);

        var logged = new List<string>();
        void OnLog(Services.LogEntry e)
        {
            lock (logged) logged.Add(e.Message);
        }
        Services.Logger.Logged += OnLog;
        var task = new GameTask
        {
            Name = "close-copies", ExePath = fake, Arguments = "/c ping -n 3 127.0.0.1 >nul",
            KillGameAfter = false, TimeoutMinutes = 2, GameStartTimeoutMinutes = 0,
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (state, msg, _) = await Services.TaskRunner.RunOnceAsync(task, settings, CancellationToken.None);
        Services.Logger.Logged -= OnLog;

        var oldGone = old.WaitForExit(2000);
        var noted = logged.Any(m => m.Contains("已經開著"));
        sb.AppendLine($"{(oldGone && noted ? "PASS" : "FAIL")} close-running-copy: 舊的已關閉={oldGone} 有記錄={noted} 新的={state} '{msg}' in {sw.Elapsed.TotalSeconds:F1}s");
        if (!oldGone)
        {
            try
            {
                old.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }
        old.Dispose();
        Services.TaskRunner.KillByNames(new[] { "PING.EXE" });
    }

    /// <summary>把目前的前景視窗當成「遊戲」，檢查視窗範圍與游標判斷；只檢查不移動游標，以免干擾使用者。</summary>
    private static void CursorKeeperSelfTest(System.Text.StringBuilder sb)
    {
        var name = Services.CursorKeeper.ForegroundProcessName();
        if (name == null)
        {
            sb.AppendLine("SKIP cursor-keeper: 目前沒有前景視窗");
            return;
        }

        var check = new Services.CursorKeeper(new[] { name + ".exe" }).Inspect();
        var notGame = new Services.CursorKeeper(new[] { "SurelyNotARunningGame.exe" }).Inspect();
        var ok = check is { } c && c.Right > c.Left && c.Bottom > c.Top
                 && c.Outside == !(c.CursorX >= c.Left && c.CursorX < c.Right && c.CursorY >= c.Top && c.CursorY < c.Bottom)
                 && notGame == null;
        sb.AppendLine($"{(ok ? "PASS" : "FAIL")} cursor-keeper: 前景={name}.exe 畫面=({check?.Left},{check?.Top})-({check?.Right},{check?.Bottom}) " +
                      $"游標=({check?.CursorX},{check?.CursorY}) 在外面={check?.Outside} 非遊戲時不動作={notGame == null}");
    }

    /// <summary>用 PowerShell 腳本模擬工具寫記錄檔，驗證完成檢查、重試、輪替與卡住偵測。</summary>
    private static async Task LogCheckSelfTest(System.Text.StringBuilder sb, AppSettings settings, string cmd)
    {
        var root = Path.Combine(Path.GetTempPath(), "autodaily-logtest");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        var logDir = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
        var bgi = Services.Presets.All.First(p => p.Key == "genshin");

        async Task Case(string name, string script, Func<RunState, string, double, bool> expect, Action? before = null,
            string? success = null, string? failure = null, string logPattern = "*.log", int retries = 0, int stall = 0,
            string? ignored = null)
        {
            foreach (var f in Directory.GetFiles(logDir)) File.Delete(f);
            before?.Invoke();
            var ps1 = Path.Combine(root, name + ".ps1");
            File.WriteAllText(ps1, "$log = '" + logDir + "'\r\n" + script, new System.Text.UTF8Encoding(true));
            var task = new GameTask
            {
                Name = name, ExePath = cmd,
                Arguments = $"/c powershell -NoProfile -ExecutionPolicy Bypass -File \"{ps1}\"",
                KillGameAfter = false, TimeoutMinutes = 5, GameStartTimeoutMinutes = 0,
                LogPaths = Path.Combine(logDir, logPattern),
                SuccessMarkers = success ?? bgi.SuccessMarkers,
                FailureMarkers = failure ?? bgi.FailureMarkers,
                IgnoredFailures = ignored,
                MaxRetries = retries, LogStallMinutes = stall,
            };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (state, msg, _) = await Services.TaskRunner.RunWithRetriesAsync(task, settings, CancellationToken.None);
            var secs = sw.Elapsed.TotalSeconds;
            lock (sb) sb.AppendLine($"{(expect(state, msg, secs) ? "PASS" : "FAIL")} {name}: {state} '{msg}' in {secs:F1}s");
        }

        const string W = "function W($f, $s) { Add-Content -Path (Join-Path $log $f) -Value $s -Encoding UTF8 }\r\n";

        // 6. 開始前就有的舊失敗訊息不算；這次寫入完成訊息 → 成功（且不會因為跑太快被判異常）
        await Case("log-success-ignores-old",
            W + "W 'bgi.log' '工作中'; Start-Sleep 2; W 'bgi.log' '一条龙和配置组任务结束'",
            (s, m, _) => s == RunState.Success && m.Contains("記錄檔確認"),
            before: () => File.WriteAllText(Path.Combine(logDir, "bgi.log"), "昨天的 前往冒险家协会领取奖励执行异常\r\n", System.Text.Encoding.UTF8));

        // 7. 樹脂用完的「无法领取奖励」與單獨一行的「自动地脉花执行失败」不算失敗
        await Case("log-resin-out-is-ok",
            W + "W 'bgi.log' '自动地脉花执行失败'; W 'bgi.log' '自动地脉花执行失败:无法领取奖励'; W 'bgi.log' '自动地脉花执行失败: 无法领取奖励'; W 'bgi.log' '一条龙和配置组任务结束'",
            (s, _, _) => s == RunState.Success);

        // 8. 第一次出現失敗訊息 → 自動重跑一次 → 第二次成功
        await Case("log-retry-then-success",
            W + "$c = Join-Path $log 'count.txt'; $n = 0; if (Test-Path $c) { $n = [int](Get-Content $c) }; Set-Content $c ($n + 1)\r\n" +
                "if ($n -eq 0) { W 'bgi.log' '任务结束：\"取消自动任务\"'; W 'bgi.log' '一条龙和配置组任务结束' } else { W 'bgi.log' '一条龙和配置组任务结束' }",
            (s, m, _) => s == RunState.Success && m.Contains("重試 1 次後成功"),
            retries: 1);

        // 8b. 忽略清單用繁體寫「地脈花」，記錄是簡體「地脉花」→ 這個失敗不算，判定完成
        await Case("log-ignored-failure",
            W + "W 'bgi.log' '自动地脉花执行失败:当前获取焦点的窗口不是原神'; W 'bgi.log' '一条龙和配置组任务结束'",
            (s, m, _) => s == RunState.Success && m.Contains("忽略"),
            ignored: "# 註解不算\n地脈花");

        // 8c. 忽略清單只管寫到的項目，其他失敗照樣要重跑
        await Case("log-ignored-but-other-fails",
            W + "W 'bgi.log' '自动地脉花执行失败:当前获取焦点的窗口不是原神'; W 'bgi.log' '前往冒险家协会领取奖励执行异常'; W 'bgi.log' '一条龙和配置组任务结束'",
            (s, m, _) => s == RunState.Incomplete && m.Contains("执行异常"),
            ignored: "地脈花");

        // 9. 程式結束但沒有完成訊息 → 未完成
        await Case("log-no-success-marker",
            W + "W 'bgi.log' '做到一半就結束了'",
            (s, _, _) => s == RunState.Incomplete);

        // 10. 記錄檔輪替：失敗訊息寫進舊檔後立刻改名，再開新檔寫完成 → 仍要抓到失敗
        await Case("log-rotation-keeps-failure",
            W + "W 'maafw.log' 'msg=Tasker.Task.Failed entry=VisitFriendsMain'; Rename-Item (Join-Path $log 'maafw.log') 'maafw.bak.1.log'; W 'maafw.log' '新檔'; W 'mxu.log' '自动执行任务完成，关闭自身'",
            (s, m, _) => s == RunState.Incomplete && m.Contains("Tasker.Task.Failed"),
            before: () => File.WriteAllText(Path.Combine(logDir, "maafw.log"), "舊內容 Tasker.Task.Failed（開始前的，不算）\r\n"),
            success: "自动执行任务完成", failure: "Tasker.Task.Failed");

        // 11. 記錄檔設錯 → 不重跑，只提醒無法確認
        await Case("log-path-wrong",
            W + "Start-Sleep 1",
            (s, m, _) => s == RunState.Warning && m.Contains("找不到記錄檔"),
            logPattern: @"nope\*.log", retries: 1);

        // 12. 記錄檔 1 分鐘沒動 → 判定卡住並關閉
        await Case("log-stall",
            W + "W 'bgi.log' '開始'; Start-Sleep 150",
            (s, m, t) => s == RunState.Incomplete && m.Contains("卡住") && t >= 59 && t < 80,
            stall: 1);
    }

    /// <summary>
    /// 把開發者電腦上各工具的真實記錄檔餵給 LogMonitor，確認預設的完成／失敗訊息判斷正確。
    /// 工具都裝在 AUTODAILY_TOOLS 環境變數指定的資料夾（預設 D:\Auto）；找不到的工具會略過。
    /// 「預期失敗」的日期與檔案是人工比對過記錄檔內容後列出的。
    /// </summary>
    private static void ReplayRealLogs(System.Text.StringBuilder sb)
    {
        var tools = Environment.GetEnvironmentVariable("AUTODAILY_TOOLS") is { Length: > 0 } custom ? custom : @"D:\Auto";
        var sandbox = Path.Combine(Path.GetTempPath(), "autodaily-replay");

        (string? Success, string? Failure) Replay(string file, Services.PresetInfo p, string? ignored = null)
        {
            if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
            Directory.CreateDirectory(sandbox);
            var monitor = Services.LogMonitor.Create(Path.Combine(sandbox, "*"), p.SuccessMarkers, p.FailureMarkers, sandbox, ignored);
            monitor.Begin();
            File.Copy(file, Path.Combine(sandbox, "replay.log"));
            monitor.Finish();
            return (monitor.SuccessLine, monitor.FailureLine);
        }

        var bgiDir = Path.Combine(tools, @"BetterGI\log");
        if (Directory.Exists(bgiDir))
        {
            // 依先前人工分析：這些日子的一條龍有真的沒完成的項目
            var badDays = new HashSet<string> { "20261031", "20261102", "20261103", "20261104", "20261106", "20261107",
                "20261108", "20261109", "20261110", "20261111", "20261114", "20261117",
                // 11/20：第一次地脈花 OpenCV 例外、重跑時「当前获取焦点的窗口不是原神」
                "20261120" };
            var preset = Services.Presets.All.First(p => p.Key == "genshin");
            var wrong = new List<string>();
            // 只看人工核對過的日期範圍（之後的日子沒人核對過，不能拿來當標準答案）
            var files = Directory.GetFiles(bgiDir, "better-genshin-impact2026*.log")
                .Where(f => string.CompareOrdinal(Path.GetFileName(f), "better-genshin-impact20261028.log") >= 0
                            && string.CompareOrdinal(Path.GetFileName(f), "better-genshin-impact20261120.log") <= 0)
                // 只看有跑一條龍的日子（手動開 BetterGI 沒跑一條龍的那天本來就不會有完成訊息）
                .Where(f => File.ReadAllText(f).Contains("启用一条龙配置"))
                .OrderBy(f => f).ToList();
            foreach (var f in files)
            {
                var day = Path.GetFileNameWithoutExtension(f)[^8..];
                var (ok, bad) = Replay(f, preset);
                if ((bad != null) != badDays.Contains(day) || ok == null) wrong.Add($"{day}(fail={bad}, ok={ok != null})");
            }
            sb.AppendLine($"{(wrong.Count == 0 ? "PASS" : "FAIL")} replay-bettergi: {files.Count} 天 {string.Join("; ", wrong)}");
        }

        var zzzDir = Path.Combine(tools, @"ZZZ\.log");
        if (Directory.Exists(zzzDir))
        {
            // 11/30 起「丽都城募」（活動結束）每天都失敗：不忽略要抓到，用繁體「麗都城募」忽略後就要算完成
            var preset = Services.Presets.All.First(p => p.Key == "zzz");
            // 只看有跑一條龍的記錄（單純打開一條龍介面沒執行的那天本來就不會有完成訊息）
            var results = Directory.GetFiles(zzzDir, "log.txt*")
                .Where(f => ReadShared(f).Any(l => l.Contains("指令[ 一条龙 ]")))
                .Select(f => (f, raw: Replay(f, preset), ignored: Replay(f, preset, "麗都城募"))).ToList();
            var eventFails = results.Count(x => x.raw.Failure?.Contains("丽都城募") == true);
            var allGood = results.All(x => x.ignored.Success != null && x.ignored.Failure == null);
            sb.AppendLine($"{(allGood ? "PASS" : "FAIL")} replay-zzz: {results.Count} 個檔，其中 {eventFails} 個有「丽都城募」失敗（忽略後都算完成） " +
                          string.Join("; ", results.Where(x => x.ignored.Success == null || x.ignored.Failure != null)
                              .Select(x => $"{Path.GetFileName(x.f)} fail={x.ignored.Failure}")));
        }

        var maaDir = Path.Combine(tools, @"MaaEnd-win-x86_64-v2.2.0\debug");
        if (Directory.Exists(maaDir))
        {
            var preset = Services.Presets.All.First(p => p.Key == "endfield");
            // MaaEnd 只保留約 21 個輪替檔，舊的會被刪掉；這裡列出人工確認過有任務失敗的檔案
            var expectedFail = new[]
            {
                "maafw.bak.2026.11.10-16.24.42.585.log", "maafw.bak.2026.11.11-16.26.28.473.log",
                "maafw.bak.2026.11.11-16.32.00.213.log", "maafw.bak.2026.11.18-16.33.03.461.log",
            };
            var wrong = new List<string>();
            var files = Directory.GetFiles(maaDir, "maafw.bak.2026.11.1*.log");
            foreach (var f in files)
            {
                var (_, bad) = Replay(f, preset);
                if ((bad != null) != expectedFail.Contains(Path.GetFileName(f))) wrong.Add(Path.GetFileName(f));
            }
            var mxuOk = Directory.GetFiles(maaDir, "2026-1*.log").Count(f => Replay(f, preset).Success != null);
            if (files.Length == 0)
            {
                sb.AppendLine("SKIP failure-snippet / replay-maaend: 人工核對過的 11 月 maafw 記錄已被 MaaEnd 刪除");
            }
            else
            {
                // 長行要從符合處附近截取，才看得到是哪個任務失敗
                var sample = files.Where(f => expectedFail.Contains(Path.GetFileName(f))).Select(f => Replay(f, preset).Failure).FirstOrDefault(x => x != null);
                sb.AppendLine($"{(sample != null && sample.Contains("Tasker.Task.Failed") && sample.Contains("entry") ? "PASS" : "FAIL")} failure-snippet: {sample}");
                sb.AppendLine($"{(wrong.Count == 0 ? "PASS" : "FAIL")} replay-maaend: {files.Length} 個 maafw 檔 {string.Join("; ", wrong)}");
            }

            // 目前還留著的記錄：有 Tasker.Task.Failed 的檔案都要被抓到；忽略失敗的那個任務名稱後就不算
            var current = Directory.GetFiles(maaDir, "maafw*.log");
            int withFail = 0, caught = 0, withEntry = 0, ignoredOk = 0;
            foreach (var f in current)
            {
                if (!ReadShared(f).Any(l => l.Contains("Tasker.Task.Failed"))) continue;
                withFail++;
                var raw = Replay(f, preset).Failure;
                if (raw == null) continue;
                caught++;

                var entry = System.Text.RegularExpressions.Regex.Match(raw, "\"entry\":\"([^\"]+)\"").Groups[1].Value;
                if (entry.Length == 0) continue;
                withEntry++;
                // 忽略這個任務後，就算還有其他任務失敗，也不會再是因為它
                var after = Replay(f, preset, entry).Failure;
                if (after == null || !after.Contains($"\"entry\":\"{entry}\"")) ignoredOk++;
            }
            var maaOk = caught == withFail && ignoredOk == withEntry;
            sb.AppendLine($"{(maaOk ? "PASS" : "FAIL")} replay-maaend-current: {current.Length} 個檔，{withFail} 個有任務失敗、抓到 {caught} 個；" +
                          $"忽略該任務後不再因它判失敗 {ignoredOk}/{withEntry} 個；MXU 日誌有完成訊息 {mxuOk} 個");
        }

        var duduDir = Path.Combine(tools, @"MaaDuDuL-win-x86_64-v1.4.0\logs");
        if (Directory.Exists(duduDir))
        {
            var preset = Services.Presets.All.First(p => p.Key == "dudul");
            var segmentFile = Path.Combine(Path.GetTempPath(), "autodaily-dudul-segment.log");

            (string? Success, string? Failure) ReplayLines(IEnumerable<string> lines, string? ignored = null)
            {
                File.WriteAllLines(segmentFile, lines, new System.Text.UTF8Encoding(false));
                return Replay(segmentFile, preset, ignored);
            }

            // 把每天的記錄切成一次一次的執行：從「開始任務：啟動遊戲」到「全部完成／運行失敗／放棄／（-q 模式）程式關閉」
            var runStart = new System.Text.RegularExpressions.Regex("(開始任務|开始任务)：🟢");
            var runEnd = new System.Text.RegularExpressions.Regex("任[务務]已全部完成|任[务務](運行|运行)失[敗败]|已放[棄弃]本次任[务務]|应用已关闭");
            var taskFailed = new System.Text.RegularExpressions.Regex("任[务務]失[敗败]：");
            int runs = 0, okRuns = 0;
            var wrong = new List<string>();
            foreach (var file in Directory.GetFiles(duduDir, "log-*.log").OrderBy(f => f))
            {
                List<string>? current = null;
                foreach (var line in ReadShared(file))
                {
                    if (runStart.IsMatch(line)) current = new List<string>();
                    if (current == null) continue;
                    current.Add(line);
                    if (!runEnd.IsMatch(line)) continue;

                    runs++;
                    // 跑到最後：全部完成、運行失敗（有項目失敗的總結），或 -q 模式結尾的 SUCCEEDED／FAILED
                    var finished = line.Contains("全部完成") || line.Contains("運行失敗") || line.Contains("运行失败")
                                   || current.Any(l => l.Contains("停止前状态：SUCCEEDED") || l.Contains("停止前状态：FAILED"));
                    var expectOk = finished && !current.Any(taskFailed.IsMatch);
                    if (expectOk) okRuns++;
                    var (ok, bad) = ReplayLines(current);
                    if ((ok != null && bad == null) != expectOk)
                        wrong.Add($"{line[1..20]}(預期{(expectOk ? "完成" : "未完成")}, ok={ok != null}, fail={bad})");
                    current = null;
                }
            }

            // 連不上模擬器時它也會顯示「任務已全部完成」，必須判定為沒完成（11/18 17:55 實際發生過）
            var today = Path.Combine(duduDir, "log-20261118.log");
            var connectFail = File.Exists(today)
                ? ReplayLines(ReadShared(today).Where(l => string.CompareOrdinal(l, "[2026-11-18 17:55:41") >= 0
                                                               && string.CompareOrdinal(l, "[2026-11-18 17:55:43") < 0))
                : (null, null);
            var connectOk = connectFail.Success != null && connectFail.Failure?.Contains("初始化控制器失败") == true;
            if (File.Exists(today))
                sb.AppendLine($"{(connectOk ? "PASS" : "FAIL")} dudul-connect-fail: ok={connectFail.Success != null} fail={connectFail.Failure}");
            else
                sb.AppendLine("SKIP dudul-connect-fail: 11/18 的記錄已被 MaaDuDuL 刪除");

            // 用 -q 自動關閉時沒有「任務已全部完成」，結尾只有「停止前状态：SUCCEEDED／FAILED」（MaaDuDuL 只留約兩週記錄，找不到就略過）
            (string? Success, string? Failure)? Between(string day, string from, string to, string? ignored = null)
            {
                var file = Path.Combine(duduDir, $"log-{day}.log");
                if (!File.Exists(file)) return null;
                return ReplayLines(ReadShared(file).Where(l => string.CompareOrdinal(l, from) >= 0 && string.CompareOrdinal(l, to) < 0), ignored);
            }

            // 12/02：全部成功 → 完成
            if (Between("20261202", "[2026-12-02 16:10:33", "[2026-12-02 16:39:56") is { } allOk)
                sb.AppendLine($"{(allOk.Success != null && allOk.Failure == null ? "PASS" : "FAIL")} dudul-quit-success: ok={allOk.Success} fail={allOk.Failure}");
            else
                sb.AppendLine("SKIP dudul-quit-success: 12/02 的記錄已被 MaaDuDuL 刪除");

            // 12/04：勝者的暴打場、教團巡禮失敗，結尾 FAILED → 沒忽略算未完成；把這兩項列進忽略清單就算完成
            const string ignoreTwo = "# 例\n勝者的暴打場\n教团巡礼";
            var twoFailed = Between("20261204", "[2026-12-04 16:46:24", "[2026-12-04 17:01:27");
            var twoIgnored = Between("20261204", "[2026-12-04 16:46:24", "[2026-12-04 17:01:27", ignoreTwo);
            if (twoFailed is { } tf && twoIgnored is { } ti)
                sb.AppendLine($"{(tf.Failure != null && ti.Success != null && ti.Failure == null ? "PASS" : "FAIL")} dudul-ignore-items: " +
                              $"不忽略 fail={tf.Failure}；忽略後 ok={ti.Success} fail={ti.Failure}");
            else
                sb.AppendLine("SKIP dudul-ignore-items: 12/04 的記錄已被 MaaDuDuL 刪除");

            // 11/21：啟動遊戲失敗、後面一路失敗、結尾 NOT_STARTED → 就算忽略那兩項也還是未完成
            if (Between("20261121", "[2026-11-21 22:34:11", "[2026-11-21 22:48:53", ignoreTwo) is { } startFail)
                sb.AppendLine($"{(startFail.Failure != null && startFail.Success == null ? "PASS" : "FAIL")} dudul-start-fail: ok={startFail.Success} fail={startFail.Failure}");
            else
                sb.AppendLine("SKIP dudul-start-fail: 11/21 的記錄已被 MaaDuDuL 刪除");
            sb.AppendLine($"{(wrong.Count == 0 && runs > 0 ? "PASS" : "FAIL")} replay-dudul: {runs} 次執行（完成 {okRuns}） {string.Join("; ", wrong)}");
        }
    }

    /// <summary>讀取工具正在寫入中的記錄檔（不能用 File.ReadLines，會跟寫入端衝突）。</summary>
    private static List<string> ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
#endif
