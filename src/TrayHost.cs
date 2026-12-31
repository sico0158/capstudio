using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace CapStudio;

/// <summary>전역 단축키 글("Ctrl+Shift+1") ↔ RegisterHotKey 값</summary>
static class Hotkey
{
    public const uint MOD_ALT = 1, MOD_CTRL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    public static bool TryParse(string text, out uint mod, out uint vk)
    {
        mod = 0; vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = raw.ToLowerInvariant();
            if (p is "ctrl" or "control") mod |= MOD_CTRL;
            else if (p == "alt") mod |= MOD_ALT;
            else if (p == "shift") mod |= MOD_SHIFT;
            else if (p is "win" or "windows") mod |= MOD_WIN;
            else if (vk != 0) return false;
            else if (p.Length == 1 && p[0] >= 'a' && p[0] <= 'z') vk = (uint)char.ToUpperInvariant(p[0]);
            else if (p.Length == 1 && p[0] >= '0' && p[0] <= '9') vk = p[0];
            else if (p.Length >= 2 && p[0] == 'f' && int.TryParse(p[1..], out int f) && f >= 1 && f <= 24) vk = (uint)(0x70 + f - 1);
            else
            {
                vk = p switch { "printscreen" => 0x2C, "space" => 0x20, "home" => 0x24, "end" => 0x23, "pageup" => 0x21, "pagedown" => 0x22, "insert" => 0x2D, "delete" => 0x2E, _ => 0u };
                if (vk == 0) return false;
            }
        }
        return vk != 0 && mod != 0;
    }
    public static string ModText(uint mod)
    {
        var l = new List<string>(); if ((mod & MOD_CTRL) != 0) l.Add("Ctrl"); if ((mod & MOD_ALT) != 0) l.Add("Alt"); if ((mod & MOD_SHIFT) != 0) l.Add("Shift"); if ((mod & MOD_WIN) != 0) l.Add("Win");
        return l.Count == 0 ? "보조 키 없음" : string.Join("+", l);
    }
}

/// <summary>WM_HOTKEY를 받는 숨은 창</summary>
class HotkeyWindow : NativeWindow, IDisposable
{
    public const int FROM_HOOK = 0x8001; // PrintKeyHook이 보내는 눌림(WM_APP+1)
    public event Action<int, bool> Pressed; // (번호, 키 입력에서 직접 받았는지)
    public HotkeyWindow() { CreateHandle(new CreateParams()); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x0312 or FROM_HOOK) { try { Pressed?.Invoke(m.WParam.ToInt32(), m.Msg == FROM_HOOK); } catch (Exception e) { Log.Error("단축키", e); } }
        base.WndProc(ref m);
    }
    public void Dispose() => DestroyHandle();
}

/// <summary>트레이 상주. 대기 중에는 WebView2를 만들지 않는다</summary>
class TrayHost : ApplicationContext
{
    public readonly NotifyIcon Icon = new();
    public readonly Control Ui = new();           // UI 스레드로 넘기는 용도
    readonly HotkeyWindow hot = new();
    PrintKeyHook printKey;
    public bool PrintKeyOn => printKey is { Alive: true };
    public static Func<bool> TestRegister; // 시험용: 숨은 데스크톱은 단축키 등록을 거부해 결과만 정해 준다
    readonly Dictionary<string, (bool ok, string error)> hotState = new();
    readonly System.Windows.Forms.Timer idle = new() { Interval = 4000 };
    EventWaitHandle showSignal, quitSignal; Thread showThread; volatile bool quitting;
    public EditorForm Launcher;

    public TrayHost(string instanceKey)
    {
        Ui.CreateControl(); _ = Ui.Handle;
        try { Icon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { Icon.Icon = SystemIcons.Application; }
        Icon.Text = "CapStudio " + Program.Version;
        Icon.ContextMenuStrip = BuildMenu();
        Icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) App.ToggleLauncher(); };
        Icon.Visible = !Program.TestMode;
        hot.Pressed += OnHotkey;
        RegisterHotkeys();
        idle.Tick += (s, e) => { idle.Stop(); if (EditorForm.Open.Count == 0 && !Busy.IsBusy) W.TrimMemory(); };
        // 두 번째로 켜면 새로 뜨지 않고 이미 켜진 쪽이 런처를 연다
        try
        {
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "CapStudio.Show." + instanceKey);
            showThread = new Thread(() =>
            {
                while (!quitting) { try { if (showSignal.WaitOne(1000) && !quitting) Ui.BeginInvoke(() => App.OpenWindow("launcher", null)); } catch { break; } }
            }) { IsBackground = true, Name = "show-signal" };
            showThread.Start();
        }
        catch (Exception e) { Log.Error("다시 켜기 신호", e); }
        // CapStudio.exe --quit: 설치 프로그램이 켜져 있는 프로그램을 끌 때 보내는 신호. 업데이트 적용 중이면 곧 스스로 꺼지므로 따로 끄지 않는다
        try
        {
            quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "CapStudio.Quit." + instanceKey);
            new Thread(() =>
            {
                while (!quitting) { try { if (quitSignal.WaitOne(1000) && !quitting) { Log.Info("끄기 신호 받음"); Ui.BeginInvoke(() => { if (!Updates.Applying) App.Quit(true); }); } } catch { break; } }
            }) { IsBackground = true, Name = "quit-signal" }.Start();
        }
        catch (Exception e) { Log.Error("끄기 신호", e); }
        Application.ApplicationExit += (s, e) => Shutdown();
    }

    ContextMenuStrip BuildMenu()
    {
        var m = CapStudio.Ui.Menu();
        void Add(string text, Action a) { var it = new ToolStripMenuItem(text); it.Click += (s, e) => a(); m.Items.Add(it); }
        Add("영역 캡처", () => App.StartCapture("region", 0));
        Add("창 캡처", () => App.StartCapture("window", 0));
        Add("전체 화면 캡처", () => App.StartCapture("full", 0));
        Add("직전 영역 캡처", () => App.StartCapture("last", 0));
        Add("고정 크기 캡처", () => App.StartCapture("fixed", 0));
        m.Items.Add(new ToolStripSeparator());
        Add("GIF 녹화", () => App.StartRecord("gif"));
        Add("MP4 녹화", () => App.StartRecord("mp4"));
        m.Items.Add(new ToolStripSeparator());
        Add("영상·GIF 편집기", () => App.OpenWindow("editor", null));
        Add("실행 창", () => App.OpenWindow("launcher", null));
        Add("앱 설정", () => App.OpenWindow("settings", null));
        m.Items.Add(new ToolStripSeparator());
        // 버전 줄: 알릴 업데이트가 있을 때만 눌리고 설정을 연다
        var ver = new ToolStripMenuItem("버전 " + Program.Version) { Enabled = false }; ver.Click += (s, e) => App.OpenWindow("settings", null); m.Items.Add(ver);
        m.Opening += (s, e) => { Updates.Auto(); var t = Updates.MenuText(); ver.Text = "버전 " + Program.Version + (t == null ? "" : " · " + t); ver.Enabled = t != null; };
        Add("종료", () => App.Quit());
        return m;
    }

    /// <summary>설정에서 단축키를 입력받는 동안 전역 단축키를 잠시 푼다(이미 등록된 조합을 눌러도 캡처가 시작되지 않게)</summary>
    public bool HotkeysSuspended;
    public void SuspendHotkeys(bool on)
    {
        if (on == HotkeysSuspended) return;
        HotkeysSuspended = on;
        if (on) { StopPrintKey(); for (int i = 0; i < Settings.HotkeyDefs.Length; i++) W.UnregisterHotKey(hot.Handle, i + 1); }
        else RegisterHotkeys();
    }
    public void RegisterHotkeys()
    {
        HotkeysSuspended = false; StopPrintKey();
        for (int i = 0; i < Settings.HotkeyDefs.Length; i++) W.UnregisterHotKey(hot.Handle, i + 1);
        hotState.Clear();
        var used = new Dictionary<string, string>(); var print = new Dictionary<uint, int>();
        for (int i = 0; i < Settings.HotkeyDefs.Length; i++)
        {
            var (id, name, _) = Settings.HotkeyDefs[i]; var text = Store.S.Hotkey(id);
            if (string.IsNullOrWhiteSpace(text)) { hotState[id] = (true, ""); continue; }
            if (!Hotkey.TryParse(text, out uint mod, out uint vk)) { hotState[id] = (false, "잘못된 단축키"); continue; }
            var norm = mod + ":" + vk;
            if (used.TryGetValue(norm, out var other)) { hotState[id] = (false, $"'{other}'과 같은 단축키"); continue; }
            used[norm] = name;
            if (Program.NoHotkeys) { hotState[id] = (true, ""); continue; }
            bool ok = TestRegister?.Invoke() ?? W.RegisterHotKey(hot.Handle, i + 1, mod | Hotkey.MOD_NOREPEAT, vk);
            hotState[id] = (ok, ok ? "" : "다른 프로그램이 사용 중");
            if (!ok) Log.Info($"단축키 등록 실패 {name} {text}");
            else if (vk == PrintKeyHook.VK_SNAPSHOT) print[mod] = i + 1;
        }
        if (print.Count > 0) StartPrintKey(print);
    }
    /// <summary>PrintScreen 조합은 키 입력에서도 직접 받는다(이유는 PrintKeyHook 머리 주석). 걸지 못하면 RegisterHotKey만으로 동작한다</summary>
    void StartPrintKey(Dictionary<uint, int> print)
    {
        var h = hot.Handle;
        printKey = new PrintKeyHook(print, n => W.PostMessage(h, HotkeyWindow.FROM_HOOK, new IntPtr(n), IntPtr.Zero),
            mods => ThreadPool.QueueUserWorkItem(_ => Log.Info("PrintScreen 눌림, 맞는 단축키 없음: " + Hotkey.ModText(mods))));
        if (printKey.Start()) Log.Info("PrintScreen 직접 받기 켬"); else { Log.Info("PrintScreen 직접 받기 실패"); printKey = null; }
    }
    void StopPrintKey() { printKey?.Stop(); printKey = null; }
    public IntPtr HotkeyHandle => hot.Handle;
    public (bool ok, string error) HotkeyState(string id) => hotState.TryGetValue(id, out var v) ? v : (true, "");

    void OnHotkey(int n, bool direct)
    {
        if (n < 1 || n > Settings.HotkeyDefs.Length || HotkeysSuspended) return;
        Log.Info($"단축키 눌림 {Settings.HotkeyDefs[n - 1].name}{(direct ? " (직접 받음)" : "")}");
        App.HotkeyAt = Stopwatch.GetTimestamp();
        if (direct) W.AllowForeground(); // 없으면 오버레이가 Esc를 못 받고 편집 창이 뒤에 뜬다
        switch (Settings.HotkeyDefs[n - 1].id)
        {
            case "region": App.StartCapture("region", 0); break;
            case "window": App.StartCapture("window", 0); break;
            case "full": App.StartCapture("full", 0); break;
            case "last": App.StartCapture("last", 0); break;
            case "gif": App.StartRecord("gif"); break;
            case "mp4": App.StartRecord("mp4"); break;
        }
    }

    public void IdleSoon() { idle.Stop(); idle.Start(); }

    public void Shutdown()
    {
        if (quitting) return; quitting = true;
        try { StopPrintKey(); } catch { }
        try { for (int i = 0; i < Settings.HotkeyDefs.Length; i++) W.UnregisterHotKey(hot.Handle, i + 1); } catch { }
        try { GifFloatSession.Current?.Cancel(); } catch { }
        try { RecordReady.Current?.Cancel(); } catch { }
        try { Recorder.Current?.Cancel(); } catch { }
        FfmpegService.KillAll();
        Program.CleanTemp();
        try { Icon.Visible = false; Icon.Dispose(); } catch { }
        try { showSignal?.Set(); showSignal?.Dispose(); } catch { }
        try { quitSignal?.Set(); quitSignal?.Dispose(); } catch { }
        Log.Info("끝");
    }
}

/// <summary>프로그램 전체 동작(캡처·녹화·창 열기·설정). 화면(Bridge)·트레이·단축키가 같이 부른다</summary>
static class App
{
    public static TrayHost Tray;
    public static long HotkeyAt;             // 단축키가 눌린 시각(오버레이 표시까지 걸린 시간 측정용)
    public static double LastOverlayMs = -1; // 마지막 오버레이 표시 소요
    public static event Action<string, string> Finished; // 시험용: (종류, 경로)
    static bool capturing;
    public static bool Capturing => capturing;
    static bool Updating() { if (Updates.Applying) Toast.Say("업데이트 적용 중"); return Updates.Applying; }

    public static Screen TargetScreen()
    {
        if (Program.Monitor > 0) return Screen.AllScreens.OrderBy(x => x.Bounds.X).ElementAtOrDefault(Program.Monitor - 1) ?? Screen.PrimaryScreen;
        return Screen.FromPoint(Cursor.Position);
    }
    public static void IdleSoon() => Tray?.IdleSoon();
    public static bool Quitting;
    public static void Quit(bool silent = false)
    {
        if (Busy.IsBusy && !Program.TestMode && !silent && MessageBox.Show("변환·녹화 작업이 진행 중입니다. 종료할까요?", "CapStudio", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        if (Quitting) return;
        Quitting = true; // 창마다 다시 묻지 않는다
        // 편집 창이 있으면 마지막 편집을 클립보드에 넣은 뒤 끈다
        var edit = EditorForm.Open.Where(f => f.Page == "annotate" && f.Ready).ToArray();
        if (edit.Length > 0) FlushAndQuit(edit); else QuitNow();
    }
    static async void FlushAndQuit(EditorForm[] edit) { try { await Task.WhenAll(edit.Select(f => f.FlushClip(EditorForm.FlushWait))); } catch (Exception e) { Log.Error("끄기 전 자동 복사", e); } QuitNow(); }
    static void QuitNow()
    {
        foreach (var f in EditorForm.Open.ToArray()) { try { f.Close(); } catch { } }
        foreach (var p in PinForm.Open.ToArray()) { try { p.Close(); } catch { } }
        Tray?.Shutdown();
        Application.Exit();
    }

    // ---------- 창 ----------
    public static void ToggleLauncher()
    {
        if (Tray.Launcher is { IsDisposed: false }) { Tray.Launcher.Close(); return; }
        OpenWindow("launcher", null);
    }
    /// <summary>런처에서 누른 동작은 런처를 먼저 닫고(화면에 찍히지 않게) 실행한다</summary>
    public static void FromPage(EditorForm form, Action a)
    {
        if (form.Page != "launcher") { form.BeginInvoke(a); return; }
        form.BeginInvoke(() =>
        {
            form.Close();
            var t = new System.Windows.Forms.Timer { Interval = 180 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); try { a(); } catch (Exception ex) { Log.Error("런처 동작", ex); } };
            t.Start();
        });
    }
    public static EditorForm Find(string page) => EditorForm.Open.FirstOrDefault(f => f.Page == page && !f.IsDisposed);
    public static EditorForm OpenWindow(string name, string file)
    {
        if (name is ("editor" or "mux" or "annotate" or "watermark") && Updating()) throw new BridgeError("업데이트 적용 중입니다.");
        if (name == "launcher") Updates.Auto(); // 앱 설정은 그 화면이 보일 때(EditorForm.OnTab)
        switch (name)
        {
            case "launcher":
                {
                    if (Tray.Launcher is { IsDisposed: false }) { Tray.Launcher.Activate(); return Tray.Launcher; }
                    var f = new EditorForm("launcher") { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, Text = "CapStudio" };
                    var scr = TargetScreen(); var wa = scr.WorkingArea; int dpi = W.DpiAt(new Point(wa.X + wa.Width / 2, wa.Y + wa.Height / 2));
                    var size = EditorForm.Dp(new Size(360, 540), dpi); int gap = Coords.Scale(12, dpi);
                    f.Bounds = new Rectangle(wa.Right - size.Width - gap, wa.Bottom - size.Height - gap, size.Width, size.Height);
                    // 내용 높이에 창을 맞춘다(아래쪽 맞춤)
                    // body 높이로 잰다(문서 높이는 창이 내용보다 크면 창 높이를 돌려준다). 최근 항목이 늦게 그려지면 화면이 다시 알린다
                    async void Fit()
                    {
                        try
                        {
                            if (f.IsDisposed) return;
                            var h = await f.Eval("Math.ceil(document.body.offsetHeight)");
                            int px = Math.Min(Coords.Scale((int)h.GetValue<double>(), f.DeviceDpi), wa.Height - 2 * gap);
                            if (px > 100 && Math.Abs(px - f.Height) > 1) f.Bounds = new Rectangle(f.Left, wa.Bottom - px - gap, f.Width, px);
                        }
                        catch { }
                    }
                    f.PageReady += Fit;
                    f.OnPageEvent = name => { if (name == "launcherRendered") Fit(); };
                    if (!Program.TestMode && !Program.TestUpdate) f.Deactivate += (s, e) => { if (!f.IsDisposed) f.BeginInvoke(() => { if (!f.IsDisposed && Form.ActiveForm != f) f.Close(); }); };
                    f.FormClosed += (s, e) => { if (Tray.Launcher == f) Tray.Launcher = null; };
                    Tray.Launcher = f; f.Show(); if (!Program.TestMode) f.Activate();
                    return f;
                }
            // 통합 창 하나: 이미 열려 있으면 새 창 없이 그 창의 화면만 바꾼다(편집하던 내용은 그대로)
            case "editor":
            case "mux":
            case "settings":
                {
                    var f = Find("editor");
                    if (f == null) { f = new EditorForm("editor") { Text = EditorForm.TitleOf(name), Tab = name, MinimumSize = new Size(960, 650) }; f.PlaceCenter(new Size(1420, 900)); f.Show(); }
                    else
                    {
                        f.ShowTab(name);
                        if (!Program.TestMode) { if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Normal; f.Activate(); }
                    }
                    return f;
                }
            case "annotate":
                {
                    if (string.IsNullOrEmpty(file) || !File.Exists(file)) throw new BridgeError("그림 파일을 찾을 수 없습니다.");
                    var f = new EditorForm("annotate") { Text = "CapStudio · 편집 - " + Path.GetFileName(file), MinimumSize = new Size(720, 480) };
                    var stem = Path.GetFileNameWithoutExtension(file);
                    f.InitData = new JsonObject { ["image"] = f.MediaUrl(file), ["path"] = file, ["name"] = stem.StartsWith("cap-") ? "캡처_" + Store.Stamp() : stem };
                    Size img; try { using var i = Image.FromFile(file); img = i.Size; } catch { img = new Size(1200, 700); }
                    var scr = TargetScreen(); int dpi = W.DpiAt(scr.Bounds.Location + new Size(10, 10));
                    // 그림이 다 보이게 창을 잡되(도구 줄 여유 포함) 화면 90%를 넘지 않게
                    int w = Math.Clamp(img.Width + Coords.Scale(80, dpi), Coords.Scale(980, dpi), scr.WorkingArea.Width * 9 / 10);
                    int h = Math.Clamp(img.Height + Coords.Scale(170, dpi), Coords.Scale(620, dpi), scr.WorkingArea.Height * 9 / 10);
                    f.Bounds = new Rectangle(scr.WorkingArea.X + (scr.WorkingArea.Width - w) / 2, scr.WorkingArea.Y + (scr.WorkingArea.Height - h) / 2, w, h);
                    f.Show(); if (!Program.TestMode) f.Activate();
                    return f;
                }
            case "watermark":
                {
                    var existing = Find("watermark");
                    if (existing != null)
                    {
                        if (!Program.TestMode) { if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal; existing.Activate(); }
                        return existing;
                    }
                    var f = new EditorForm("watermark") { Text = "CapStudio · 로고 설정", MinimumSize = new Size(680, 440) };
                    Rectangle rect;
                    if (GifFloatSession.Current is { } gs) rect = gs.Rect;
                    else if (Store.S.gifFloatRect is { Length: 4 } fr) rect = GifFloatSession.NormalizeRect(new Rectangle(fr[0], fr[1], fr[2], fr[3]));
                    else { var wa = TargetScreen().WorkingArea; rect = new Rectangle(wa.X + (wa.Width - 640) / 2, wa.Y + (wa.Height - 480) / 2, 640, 480); }
                    string snapDataUrl = "";
                    try
                    {
                        using var snap = ScreenGrab.Grab(rect);
                        snapDataUrl = "data:image/png;base64," + Convert.ToBase64String(Imaging.ToPng(snap));
                    }
                    catch (Exception ex) { Log.Error("워터마크 미리보기 스냅샷", ex); }
                    f.InitData = new JsonObject
                    {
                        ["width"] = rect.Width,
                        ["height"] = rect.Height,
                        ["snapshot"] = snapDataUrl,
                    };
                    f.PlaceCenter(new Size(780, 596));
                    f.Show(); if (!Program.TestMode) f.Activate();
                    return f;
                }
        }
        throw new BridgeError("알 수 없는 창: " + name);
    }

    /// <summary>처음 켠 PC: 준비 상태 점검(앱 설정 화면)부터 보이고, 그 창을 닫으면 실행 창(런처)을 연다</summary>
    public static EditorForm OpenFirstRun()
    {
        var f = OpenWindow("settings", null);
        // 앱 설정 말고 다른 화면도 봤으면 실행 창은 안 띄움
        f.FormClosed += (s, e) => { if (!Quitting && Tray != null && !f.LeftSettings) Tray.Ui.BeginInvoke(() => { if (!Quitting && Find("editor") == null) OpenWindow("launcher", null); }); };
        return f;
    }

    // ---------- 캡처 ----------
    public static void StartCapture(string mode, int delaySeconds)
    {
        if (Updating()) return;
        if (RecordReady.Current != null || GifFloatSession.Current != null) { Toast.Say("녹화 준비 중에는 캡처하지 않습니다. 녹화 시작이나 취소를 먼저 누르세요."); return; }
        if (capturing || Recorder.Current != null || RecordReady.Starting || GifFloatSession.Starting) return;
        if (delaySeconds > 0)
        {
            capturing = true;
            Countdown.Run(delaySeconds, () => { capturing = false; StartCapture(mode, 0); }, () => capturing = false);
            return;
        }
        try
        {
            capturing = true;
            switch (mode)
            {
                case "full":
                    {
                        var r = TargetScreen().Bounds;
                        AfterCapture(ScreenGrab.Grab(r), r); break;
                    }
                case "last":
                    {
                        var l = Store.S.lastRegion;
                        if (l == null) { Toast.Say("직전 영역 없음"); break; }
                        var r = Coords.Clamp(new Rectangle(l[0], l[1], l[2], l[3]), SystemInformation.VirtualScreen);
                        if (r.Width < 2 || r.Height < 2) { Toast.Say("직전 영역 없음"); break; }
                        AfterCapture(ScreenGrab.Grab(r), r); break;
                    }
                default:
                    {
                        var ov = new CaptureOverlay(mode is "window" or "fixed" ? mode : "region");
                        ov.Done += (bmp, rect) => { capturing = false; if (bmp != null) AfterCapture(bmp, rect); };
                        ov.Start();
                        return; // 오버레이가 끝날 때 capturing을 푼다
                    }
            }
        }
        catch (Exception e) { Log.Error("캡처", e); Toast.Say("캡처 실패: " + e.Message); }
        capturing = false;
    }

    /// <summary>편집 창의 [새 캡처]: 열려 있는 편집 창을 모두 숨기고 영역 캡처를 연다. 취소하면 그대로 다시 보인다.
    /// 캡처하면 누른 창(f)은 저장하지 않은 편집(unsaved)이 있으면 새 창 뒤에 남기고, 없으면 닫는다</summary>
    public static async Task Recapture(EditorForm f, bool unsaved)
    {
        if (Recorder.Current != null) throw new BridgeError("녹화 중에는 캡처할 수 없습니다.");
        if (RecordReady.Current != null || RecordReady.Starting || GifFloatSession.Current != null || GifFloatSession.Starting) throw new BridgeError("녹화 준비 중에는 캡처할 수 없습니다.");
        if (capturing || Updating()) return;
        capturing = true; // 숨기는 동안 단축키로 캡처가 또 열리지 않게
        var all = EditorForm.Open.Where(x => x.Page == "annotate" && x != f && x.Visible && x.WindowState != FormWindowState.Minimized).Append(f).ToArray();
        void Motion(int off) { foreach (var x in all) if (!x.IsDisposed) W.DwmSetWindowAttribute(x.Handle, 3, ref off, 4); } // 사라지는 애니메이션(DWMWA_TRANSITIONS_FORCEDISABLED)이 화면에 찍히지 않게 끈다
        void Back(bool self) { if (Quitting) return; foreach (var x in all) if (!x.IsDisposed && !x.Visible && (self || x != f)) x.Show(); if (self && !f.IsDisposed && !Program.TestMode) f.Activate(); }
        try
        {
            Motion(1); foreach (var x in all) x.Hide();
            await Task.Delay(180); Motion(0);
            if (Quitting) return;
            var ov = new CaptureOverlay("region");
            ov.Done += (bmp, rect) =>
            {
                capturing = false;
                Back(bmp == null || unsaved);
                if (bmp == null) return;
                try { AfterCapture(bmp, rect); } catch { Back(true); throw; }
                if (!unsaved && !f.IsDisposed) f.Close(); // 새 창을 연 뒤에 닫는다: 창이 하나도 없으면 화면 부품이 내려가 새 창이 늦게 뜬다
            };
            if (!Program.TestMode) W.AllowForeground(); // 창을 숨기면 앞 창 권한을 잃는다. 없으면 오버레이가 Esc를 못 받을 수 있다
            ov.Start();
        }
        catch (Exception e) { capturing = false; Log.Error("새 캡처", e); Back(true); Toast.Say("캡처 실패: " + e.Message); }
    }

    static void AfterCapture(Bitmap bmp, Rectangle rect)
    {
        Store.S.lastRegion = new[] { rect.X, rect.Y, rect.Width, rect.Height }; Store.Save();
        var hist = Store.AddHistory(bmp);
        Log.Info($"캡처 {rect.Width}x{rect.Height} @{rect.X},{rect.Y} 뒤 동작 {Store.S.afterCapture}");
        switch (Store.S.afterCapture)
        {
            case "annotate":
                Clip.SetImage(bmp);
                OpenWindow("annotate", hist); bmp.Dispose(); break;
            case "save":
                {
                    var output = Store.UniquePath(Store.CaptureFolder(), $"캡처_{Store.Stamp()}.png");
                    Imaging.SavePng(bmp, output); Store.AddRecent("capture", output);
                    Clip.SetImage(bmp);
                    Toast.ForCapture(bmp, rect, hist, output); break;
                }
            default:
                Clip.SetImage(bmp);
                Store.AddRecent("capture", hist);
                Toast.ForCapture(bmp, rect, hist, null); break;
        }
        Finished?.Invoke("capture", hist);
    }

    public static void Pin(Bitmap bmp, Rectangle? at)
    {
        if (Updating()) { bmp.Dispose(); return; }
        var p = new PinForm(bmp, at);
        p.Show();
    }

    // ---------- 녹화 ----------
    public static void StartRecord(string kind)
    {
        if (capturing || RecordReady.Starting || GifFloatSession.Starting || Updating()) return;
        if (Recorder.Current != null) { Recorder.Current.Stop(false); return; } // 녹화 중 같은 단축키 = 중지
        if (GifFloatSession.Current is { } gf)
        {
            if (kind == "gif") gf.StartRecording();
            else gf.SwitchToMp4();
            return;
        }
        if (RecordReady.Current is { } ready)
        {
            if (ready.Kind == kind) ready.Start();
            else if (kind == "gif") { var r = ready.Rect; ready.Cancel(); GifFloatSession.Open(r); }
            else ready.SetKind(kind);
            return;
        }
        if (FfmpegService.Find() == null)
        {
            Toast.Say("녹화에는 FFmpeg가 필요합니다. 앱 설정의 준비 상태에서 설치하세요.");
            if (!Program.TestMode) OpenWindow("settings", null);
            return;
        }
        SelectRecordRegion(kind);
    }

    /// <summary>녹화 영역 고르기 → GIF는 투명 플로팅 프레임(GifFloatSession), MP4는 녹화 준비 바(RecordReady)로 전환한다</summary>
    public static void SelectRecordRegion(string kind, Action onCancel = null)
    {
        if (capturing || Recorder.Current != null || RecordReady.Current != null || RecordReady.Starting || GifFloatSession.Current != null || GifFloatSession.Starting || Updating()) return;
        capturing = true;
        var ov = new CaptureOverlay("record");
        ov.Done += (bmp, rect) =>
        {
            capturing = false; bmp?.Dispose();
            if (bmp == null) { onCancel?.Invoke(); return; }
            try
            {
                if (kind == "gif") GifFloatSession.Open(rect);
                else RecordReady.Open(kind, rect);
            }
            catch (Exception e) { Log.Error("녹화 준비", e); Toast.Say("녹화 준비 실패: " + e.Message); }
        };
        try { ov.Start(); }
        catch (Exception e) { capturing = false; Log.Error("녹화 영역 선택", e); try { ov.Dispose(); } catch { } Toast.Say("녹화 영역 선택 실패: " + e.Message); }
    }

    /// <summary>녹화가 끝났을 때. saveNow면 편집기를 거치지 않고 바로 저장한다</summary>
    public static async void AfterRecord(string kind, string tempMp4, bool saveNow, Size size)
    {
        try
        {
            if (!saveNow && Store.S.afterRecord == "editor")
            {
                var f = OpenWindow("editor", null);
                f.Work = EditorForm.EditWork; // 화면이 다 불러와 스스로 알리기 전에 업데이트가 창을 닫지 않게
                var name = (kind == "gif" ? "GIF녹화_" : "녹화_") + Store.Stamp() + ".mp4";
                var msg = new JsonObject { ["t"] = "loadVideo", ["url"] = f.MediaUrl(tempMp4), ["name"] = name, ["path"] = tempMp4, ["kind"] = kind };
                if (kind == "gif" && Store.S.gifResizeOn)
                {
                    msg["resizeWidth"] = Store.S.gifResizeW;
                    msg["resizeHeight"] = Store.S.gifResizeH;
                }
                f.Post(msg);
                Finished?.Invoke("record-editor", tempMp4);
                return;
            }
            if (kind == "mp4")
            {
                var output = Store.UniquePath(Store.VideoFolder(), $"녹화_{Store.Stamp()}.mp4");
                File.Move(tempMp4, output);
                Store.AddRecent("video", output);
                Toast.Saved("저장됨", output);
                Finished?.Invoke("record-saved", output);
            }
            else
            {
                string gif;
                using (Busy.Enter("GIF 바로 저장")) // 길이를 재는 동안에도 작업 중이어야 그 사이 업데이트가 시작되지 않는다
                {
                    Toast.Say("GIF 변환 중");
                    var job = new GifJob
                    {
                        Source = tempMp4, Start = 0, End = Math.Max(0.1, await Recorder.DurationOf(tempMp4)),
                        Width = Store.S.gifResizeOn ? Store.S.gifResizeW : Math.Clamp(size.Width, 16, 3840),
                        Height = Store.S.gifResizeOn ? Store.S.gifResizeH : 0,
                        Fps = Store.S.gifFps,
                        Output = Store.UniquePath(Store.GifFolder(), $"GIF녹화_{Store.Stamp()}.gif"),
                    };
                    GifPlan.ApplyQuality(job, Store.S.gifQuality);
                    gif = (await FfmpegService.ExportGifAsync(job, null, CancellationToken.None)).Output;
                    try { File.Delete(tempMp4); } catch { }
                }
                Store.AddRecent("gif", gif);
                Toast.Saved("저장됨", gif);
                Finished?.Invoke("record-saved", gif);
            }
        }
        catch (Exception e)
        {
            Log.Error("녹화 뒤 처리", e);
            // 변환·이동이 실패해도 녹화한 영상은 잃지 않게 저장 폴더(안 되면 앱 폴더)로 옮겨 알린다
            string kept = null;
            try
            {
                if (File.Exists(tempMp4)) kept = Store.KeepRecording(tempMp4) ?? tempMp4;
            }
            catch { }
            if (kept != null) { Store.AddRecent("video", kept); Toast.Saved((kind == "gif" ? "GIF 변환 실패" : "저장 실패") + " · 녹화 영상 남김", kept); }
            else Toast.Say("녹화 저장 실패: " + e.Message);
            Finished?.Invoke("record-fail", kept ?? e.Message);
        }
    }

    public static void AfterRecordFailed() => Finished?.Invoke("record-fail", "");

    // ---------- 설정 ----------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string RunKeyPath => Program.TestMode ? @"Software\CapStudio-Test\Run" : RunKey;
    public static bool AutoStart()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKeyPath); return k?.GetValue("CapStudio") is string s && s.Contains(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase); } catch { return false; }
    }
    public static void SetAutoStart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (on) k.SetValue("CapStudio", $"\"{Environment.ProcessPath}\" --minimized"); else k.DeleteValue("CapStudio", false);
    }

    public static JsonObject SettingsJson()
    {
        var s = Store.S;
        var hk = new JsonArray();
        foreach (var (id, name, _) in Settings.HotkeyDefs)
        {
            var st = Tray?.HotkeyState(id) ?? (true, "");
            hk.Add(new JsonObject { ["id"] = id, ["name"] = name, ["value"] = s.Hotkey(id), ["ok"] = st.Item1, ["error"] = st.Item2 });
        }
        var raw = Store.Folders();
        var folders = new JsonObject();
        foreach (var kind in Store.FolderKinds)
        {
            var eff = Store.FolderFor(kind, out var fb);
            folders[kind] = new JsonObject { ["path"] = raw[kind], ["effective"] = eff, ["blocked"] = fb, ["wanted"] = Store.WantedFolder(kind) };
        }
        return new JsonObject
        {
            ["version"] = Program.Version,
            ["settings"] = new JsonObject
            {
                ["afterCapture"] = s.afterCapture, ["afterRecord"] = s.afterRecord, ["gifFps"] = s.gifFps, ["mp4Fps"] = s.mp4Fps, ["recordAudio"] = s.recordAudio,
                ["recordCursor"] = s.recordCursor, ["fixedW"] = s.fixedW, ["fixedH"] = s.fixedH, ["ffmpegPath"] = s.ffmpegPath,
            },
            ["hotkeys"] = hk, ["folders"] = folders, ["autoStart"] = AutoStart(), ["dataDir"] = Store.DataDir, ["busy"] = Busy.IsBusy,
        };
    }

    public static void ApplySettings(JsonObject o)
    {
        if (o == null) return;
        var s = Store.S;
        if (o["settings"] is JsonObject p)
        {
            string Str(string k, string cur) => p[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : cur;
            int Int(string k, int cur) => p[k] is JsonValue v && v.TryGetValue<double>(out var x) ? (int)Math.Round(x) : cur;
            bool Bool(string k, bool cur) => p[k] is JsonValue v && v.TryGetValue<bool>(out var x) ? x : cur;
            s.afterCapture = Str("afterCapture", s.afterCapture); s.afterRecord = Str("afterRecord", s.afterRecord);
            s.gifFps = Int("gifFps", s.gifFps); s.mp4Fps = Int("mp4Fps", s.mp4Fps);
            s.recordAudio = Bool("recordAudio", s.recordAudio); s.recordCursor = Bool("recordCursor", s.recordCursor);
            s.fixedW = Int("fixedW", s.fixedW); s.fixedH = Int("fixedH", s.fixedH);
            if (Str("ffmpegPath", s.ffmpegPath) == "") s.ffmpegPath = "";
        }
        bool rehook = false;
        if (o["hotkeys"] is JsonObject h)
            foreach (var (id, _, _) in Settings.HotkeyDefs)
                if (h[id] is JsonValue v && v.TryGetValue<string>(out var text))
                {
                    text = (text ?? "").Trim();
                    if (text.Length > 0 && !Hotkey.TryParse(text, out _, out _)) throw new BridgeError("단축키 형식이 올바르지 않습니다: " + text);
                    s.hotkeys[id] = text; rehook = true;
                }
        Store.Save();
        GifFloatSession.Current?.Bar?.RefreshFromStore();
        if (rehook) Tray?.RegisterHotkeys();
    }

    public static async Task<JsonNode> Readiness()
    {
        var items = new JsonArray();
        string wv = null; try { wv = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { }
        items.Add(new JsonObject { ["id"] = "webview2", ["name"] = "WebView2", ["state"] = wv ?? "없음", ["ok"] = wv != null, ["action"] = null });

        var (ok, detail, location) = await FfmpegService.ProbeAsync();
        var ver = ok ? FfmpegService.VersionOf(detail) : "";
        items.Add(new JsonObject { ["id"] = "ffmpeg", ["name"] = "FFmpeg", ["state"] = ok ? $"{ver} · {FfmpegService.Where()}" : "없음", ["ok"] = ok, ["action"] = ok ? null : "install" });

        var bad = new List<string>(); Store.ForgetWritable();
        foreach (var (label, kind) in new[] { ("캡처", "capture"), ("GIF", "gif"), ("영상", "video") }) { Store.FolderFor(kind, out var fb); if (fb) bad.Add(label); }
        items.Add(new JsonObject { ["id"] = "folders", ["name"] = "저장 폴더", ["state"] = bad.Count == 0 ? "쓰기 가능" : string.Join("·", bad) + " 폴더 쓰기 불가 · 앱 폴더에 저장", ["ok"] = bad.Count == 0, ["action"] = bad.Count == 0 ? null : "folders" });

        int set = 0, fail = 0;
        foreach (var (id, _, _) in Settings.HotkeyDefs) { if (string.IsNullOrEmpty(Store.S.Hotkey(id))) continue; set++; if (!(Tray?.HotkeyState(id).ok ?? true)) fail++; }
        items.Add(new JsonObject { ["id"] = "hotkeys", ["name"] = "전역 단축키", ["state"] = fail == 0 ? $"{set}개 등록" : $"{fail}개 충돌", ["ok"] = fail == 0, ["action"] = fail == 0 ? null : "hotkeys" });

        if (!Store.S.readinessDone) { Store.S.readinessDone = true; Store.Save(); }
        return new JsonObject
        {
            ["items"] = items,
            ["ffmpeg"] = new JsonObject { ["version"] = ver, ["where"] = FfmpegService.Where(), ["path"] = location ?? "", ["downloadVersion"] = FfmpegService.DownloadVersion, ["downloadMb"] = (int)Math.Round(FfmpegService.DownloadBytes / 1048576.0) },
        };
    }
}

/// <summary>화면 그림 잡기(물리 픽셀)</summary>
static class ScreenGrab
{
    public static Bitmap Grab(Rectangle r)
    {
        var bmp = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        // Graphics.CopyFromScreen은 SourceCopy|CaptureBlt 조합을 거절하므로 BitBlt를 직접 부른다(겹친 창까지 찍음)
        using var g = Graphics.FromImage(bmp);
        IntPtr dst = g.GetHdc();
        try { GrabTo(dst, r); } finally { g.ReleaseHdc(dst); }
        return bmp;
    }
    /// <summary>화면 영역을 메모리 DC의 (0,0)에 바로 복사한다</summary>
    public static void GrabTo(IntPtr dst, Rectangle r)
    {
        if (CaptureOverlay.TestGrab is { } test) { using var g = Graphics.FromHdc(dst); g.DrawImageUnscaled(test(r), 0, 0); return; }
        IntPtr screen = W.GetDC(IntPtr.Zero);
        try { W.BitBlt(dst, 0, 0, r.Width, r.Height, screen, r.X, r.Y, W.SRCCOPY | W.CAPTUREBLT); }
        finally { W.ReleaseDC(IntPtr.Zero, screen); }
    }
}
