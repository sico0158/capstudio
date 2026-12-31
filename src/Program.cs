using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace CapStudio;

static class Program
{
    public static int Monitor;              // --monitor N: N번째 모니터(왼쪽부터)에 창을 띄움(시험용)
    public static bool Dev, TestMode, NoHotkeys, Minimized, TestUpdate;
    public static string TestName, TestOut;
    public static readonly ConcurrentBag<string> TempDirs = new();
    /// <summary>사용자 폴더에 만드는 중인 임시 파일(합성 중 종료하면 여기서 지움)</summary>
    public static readonly ConcurrentDictionary<string, bool> TempFiles = new();
    public static string Version => typeof(Program).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    static string dataArg;
    /// <summary>업데이트 뒤 다시 켤 때 줄 인자: 데이터 폴더와 시험 플래그는 그대로, 한 번짜리(--open·--test)는 뺀다. 끊긴 교체를 되돌릴 때만 --minimized를 지킨다(버튼을 눌러 다시 켤 때는 실행 창을 보인다)</summary>
    public static List<string> RestartArgs()
    {
        var a = new List<string>();
        if (dataArg != null) a.AddRange(new[] { "--data", dataArg });
        if (Monitor != 0) a.AddRange(new[] { "--monitor", Monitor.ToString() });
        if (Dev) a.Add("--dev"); if (TestUpdate) a.Add("--test-update"); else if (NoHotkeys) a.Add("--no-hotkeys");
        if (Minimized && App.Tray == null) a.Add("--minimized");
        return a;
    }

    [STAThread]
    static int Main(string[] args)
    {
        // 업데이트 도우미로 켜졌을 때: 창 없이 파일만 바꾸고 끝낸다
        if (args.Length == 2 && args[0] == ToolUpdate.Swapper.Arg) return ToolUpdate.Swapper.Run(args[1]);
        string data = null, open = null, openFile = null; bool quit = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--quit": quit = true; break;
                case "--pattern": return TestRunner.PatternProcess(args, i + 1);
                case "--data": data = args[++i]; break;
                case "--monitor": Monitor = int.Parse(args[++i]); break;
                case "--dev": Dev = true; break;
                case "--minimized": Minimized = true; break;
                case "--no-hotkeys": NoHotkeys = true; break;
                case "--test-update": TestUpdate = true; NoHotkeys = true; break; // 시험용: 모의 릴리스 서버(CAPSTUDIO_UPDATE_*)를 씀
                case "--open": open = args[++i]; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) openFile = args[++i]; break;
                case "--test": TestMode = true; NoHotkeys = true; TestName = args[++i]; TestOut = args[++i]; break;
                case "--selftest": return SelfTest(data ?? (args.Length > i + 1 ? args[++i] : null));
                case "--hold-busy": return HoldBusy(args.Length > i + 1 ? int.Parse(args[++i]) : 5);
            }
        }
        dataArg = data == null ? null : Path.GetFullPath(data);
        data ??= Store.DefaultData;
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(data).ToLowerInvariant())))[..12];
        using var mutex = new Mutex(true, "CapStudio-" + key, out bool first);
        if (quit)
        {
            // 켜져 있는 CapStudio를 끈다(설치 전). 0 = 꺼졌거나 원래 안 켜져 있음, 3 = 변환·녹화 중이라 안 끔, 4 = 시간 안에 안 꺼짐, 5 = 업데이트가 파일을 바꾸는 중
            if (UpdateRunning()) return 5;
            if (first) return 0;
            if (Busy.OtherBusy()) return 3;
            try { if (EventWaitHandle.TryOpenExisting("CapStudio.Quit." + key, out var ev)) { ev.Set(); ev.Dispose(); } } catch { }
            bool gone; try { gone = mutex.WaitOne(15000); } catch (AbandonedMutexException) { gone = true; }
            return UpdateRunning() ? 5 : gone ? 0 : 4; // 업데이트를 시작하던 앱이면 꺼진 뒤 파일 교체가 이어진다
        }
        if (!first)
        {
            // 이미 켜져 있으면 그쪽에 런처를 열라고 알리고 끝낸다
            try { if (EventWaitHandle.TryOpenExisting("CapStudio.Show." + key, out var ev)) { ev.Set(); ev.Dispose(); } } catch { }
            return 0;
        }
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Log.Error("처리 안 된 오류", e.Exception);
        AppDomain.CurrentDomain.ProcessExit += (s, e) => { FfmpegService.KillAll(); CleanTemp(); };
        Store.Init(data);
        // 끊긴 업데이트가 있으면 도우미가 되돌린 뒤 다시 켠다. 교체 중이면 끝날 때 도우미가 켠다
        if (!TestMode && Updates.Resume()) return 0;
        Store.CleanWork();
        bool firstRun = Store.FirstRun;
        if (firstRun) Store.Save();
        var tray = new TrayHost(key); App.Tray = tray;
        Log.Info($"시작 {Version} data={Store.DataDir} 처음={firstRun}");
        ShowOldUpdateResult(); Updates.CleanOld(); Updates.Start();
        if (TestMode) TestRunner.Start(TestName, TestOut);
        else if (open != null) tray.Ui.BeginInvoke(() => App.OpenWindow(open, openFile));
        else if (firstRun || !Store.S.readinessDone) tray.Ui.BeginInvoke(() => App.OpenFirstRun()); // 처음 켠 PC: 준비 상태 점검부터, 닫으면 실행 창
        else if (!Minimized) tray.Ui.BeginInvoke(() => App.OpenWindow("launcher", null));
        else tray.IdleSoon();
        Application.Run(tray);
        return TestMode ? TestRunner.ExitCode : 0;
    }

    static bool UpdateRunning() { try { return ToolUpdate.Swapper.Held(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)); } catch { return false; } }

    /// <summary>0.1.0의 업데이트 폴더 방식으로 이 버전이 깔린 첫 실행에서만 결과 파일이 있다</summary>
    static void ShowOldUpdateResult()
    {
        try
        {
            var f = Updates.OldResultFile; if (!File.Exists(f)) return;
            var t = File.ReadAllText(f).Trim(); File.Delete(f);
            Log.Info("업데이트 결과: " + t);
            App.Tray.Ui.BeginInvoke(() => Toast.Say(t.StartsWith("ok ") ? "업데이트됨 " + t[3..] : "업데이트 실패: " + t));
        }
        catch { }
    }

    public static void CleanTemp()
    {
        // 방금 끈 FFmpeg가 파일을 놓을 때까지 잠깐 다시 시도
        int left = 40; // 다 합쳐 2초까지만
        void Del(Func<bool> there, Action del) { while (there()) { try { del(); } catch { if (left-- <= 0) return; Thread.Sleep(50); } } }
        foreach (var f in TempFiles.Keys) Del(() => File.Exists(f), () => File.Delete(f));
        while (TempDirs.TryTake(out var d)) Del(() => Directory.Exists(d), () => Directory.Delete(d, true));
    }

    /// <summary>시험용: 작업 중 표시(CapStudio.Busy)를 N초 잡고 있다가 스스로 끝난다(설치 프로그램이 막는지 확인)</summary>
    static int HoldBusy(int seconds)
    {
        using var b = Busy.Enter("시험");
        Thread.Sleep(seconds * 1000);
        return 0;
    }

    /// <summary>창 없이 도는 첫 실행 점검(배포 꾸러미 시험용). 표준 출력 마지막 줄이 SELFTEST OK면 통과</summary>
    static int SelfTest(string data)
    {
        var o = new List<string>(); bool ok = true;
        void Chk(string name, bool pass, string v) { o.Add($"{(pass ? "ok  " : "FAIL")} {name}: {v}"); ok &= pass; }
        try
        {
            data ??= Path.Combine(Path.GetTempPath(), "capstudio-selftest");
            Store.Init(data);
            Chk("데이터 폴더", Directory.Exists(Store.DataDir), Store.DataDir);
            if (Store.FirstRun) Store.Save();
            Chk("설정 파일", File.Exists(Path.Combine(Store.DataDir, "settings.json")), "settings.json");
            Log.Info("selftest"); Chk("기록 쓰기", Directory.GetFiles(Log.Dir, "capstudio-*.log").Length > 0, Log.Dir);
            var need = new[] { "editor.html", "mux.html", "mux.js", "bridge-adapter.js", "capstudio-ext.js", "editor-layout.js", "editor-cui.css", "fonts/pretendard.css", "fonts/Pretendard-Regular.ttf", "fonts/Pretendard-Medium.ttf", "annotate.html", "launcher.html", "settings.html", "watermark.html", "cui.css", "common.js", "update.js", "update.css" };
            var missing = need.Where(f => !File.Exists(Path.Combine(Store.UiDir, f))).ToArray();
            Chk("화면 파일", missing.Length == 0, missing.Length == 0 ? $"{need.Length}개" : "없음: " + string.Join(",", missing));
            var probe = Path.Combine(Store.WorkDir, "selftest-" + Guid.NewGuid().ToString("N")[..6] + ".tmp");
            bool wrote = false; try { File.WriteAllText(probe, "x"); wrote = File.Exists(probe); File.Delete(probe); } catch { }
            Chk("임시 폴더 쓰기", wrote, Store.WorkDir);
            string wv = null; try { wv = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { }
            Chk("WebView2 런타임", wv != null, wv ?? "없음");
            foreach (var (id, name, _) in Settings.HotkeyDefs) { var t = Store.S.Hotkey(id); if (t.Length > 0) Chk("단축키 " + name, Hotkey.TryParse(t, out _, out _), t); }
            var ff = FfmpegService.Find();
            o.Add($"info FFmpeg: {(ff == null ? "없음(설정 화면에서 설치)" : FfmpegService.Where())}");
        }
        catch (Exception e) { Chk("예외", false, e.Message); }
        o.Add(ok ? $"SELFTEST OK {Version}" : "SELFTEST FAIL");
        try { using var so = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }; foreach (var l in o) so.WriteLine(l); } catch { }
        try { File.WriteAllLines(Path.Combine(Store.DataDir ?? Path.GetTempPath(), "selftest.txt"), o); } catch { }
        return ok ? 0 : 1;
    }
}
