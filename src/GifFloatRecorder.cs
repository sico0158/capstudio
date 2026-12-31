using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CapStudio;

/// <summary>GIF 플로팅 녹화 세션. 드래그로 고른 영역에 투명 플로팅 프레임(8핸들·중앙 이동·클릭 통과)과
/// 하단 5구역 컨트롤 바를 띄우고, 열려 있는 동안만 F5(시작/정지)·F6(일시정지)을 임시 등록한다</summary>
class GifFloatSession
{
    public static GifFloatSession Current { get; private set; }
    public static bool Starting { get; private set; }

    public const int HK_REC = 101, HK_PAUSE = 102;
    const uint VK_F5 = 0x74, VK_F6 = 0x75;

    /// <summary>시험용 임시 단축키 등록 훅(숨은 데스크톱은 OS가 RegisterHotKey를 거부하므로 등록·해제 추적용)</summary>
    public static Func<int, uint, uint, bool> TestRegisterHook;
    public static Action<int> TestUnregisterHook;

    public GifFrameForm Frame { get; private set; }
    public GifControlBar Bar { get; private set; }
    public Rectangle Rect => Frame?.Rect ?? Rectangle.Empty;
    public bool Recording => recorder != null;
    public bool TempHotkeysRegistered { get; private set; }
    internal bool IsClosed => closed;

    HotkeyWindow tempHot;
    Recorder recorder;
    bool closed;

    public static GifFloatSession Open(Rectangle rect)
    {
        Current?.Cancel();
        rect = NormalizeRect(rect);
        if (rect.Width < 16 || rect.Height < 16) { Toast.Say("녹화 영역이 너무 작습니다."); return null; }
        var s = new GifFloatSession(rect);
        Current = s;
        s.Show();
        Log.Info($"GIF 플로팅 준비 {s.Rect.Width}x{s.Rect.Height}@{s.Rect.X},{s.Rect.Y}");
        return s;
    }

    public static Rectangle NormalizeRect(Rectangle r)
    {
        var vs = SystemInformation.VirtualScreen;
        int w = Math.Clamp(r.Width, 64, Math.Max(64, vs.Width));
        int h = Math.Clamp(r.Height, 64, Math.Max(64, vs.Height));
        w &= ~1; h &= ~1;
        int x = Math.Clamp(r.X, vs.Left, Math.Max(vs.Left, vs.Right - w));
        int y = Math.Clamp(r.Y, vs.Top, Math.Max(vs.Top, vs.Bottom - h));
        return new Rectangle(x, y, w, h);
    }

    GifFloatSession(Rectangle rect)
    {
        Frame = new GifFrameForm(this, rect);
        Bar = new GifControlBar(this, rect);
        SaveFloatRect(rect);
    }

    void Show()
    {
        RegisterTempHotkeys();
        Frame.Show();
        Bar.Show();
        if (!Program.TestMode) { Bar.Activate(); W.SetForegroundWindow(Bar.Handle); }
    }

    void RegisterTempHotkeys()
    {
        if (Program.NoHotkeys && TestRegisterHook == null) return;
        try
        {
            tempHot = new HotkeyWindow();
            tempHot.Pressed += (id, _) => HandleTempHotkey(id);
            bool ok1 = TestRegisterHook != null
                ? TestRegisterHook(HK_REC, Hotkey.MOD_NOREPEAT, VK_F5)
                : W.RegisterHotKey(tempHot.Handle, HK_REC, Hotkey.MOD_NOREPEAT, VK_F5);
            bool ok2 = TestRegisterHook != null
                ? TestRegisterHook(HK_PAUSE, Hotkey.MOD_NOREPEAT, VK_F6)
                : W.RegisterHotKey(tempHot.Handle, HK_PAUSE, Hotkey.MOD_NOREPEAT, VK_F6);
            TempHotkeysRegistered = ok1 || ok2;
            if (!ok1) Log.Info("임시 단축키 F5 등록 실패");
            if (!ok2) Log.Info("임시 단축키 F6 등록 실패");
        }
        catch (Exception e) { Log.Error("임시 단축키 등록", e); }
    }

    void UnregisterTempHotkeys()
    {
        if (tempHot == null) { TempHotkeysRegistered = false; return; }
        try
        {
            if (TestUnregisterHook != null) { TestUnregisterHook(HK_REC); TestUnregisterHook(HK_PAUSE); }
            else { W.UnregisterHotKey(tempHot.Handle, HK_REC); W.UnregisterHotKey(tempHot.Handle, HK_PAUSE); }
        }
        catch { }
        try { tempHot.Dispose(); } catch { }
        tempHot = null;
        TempHotkeysRegistered = false;
    }

    public void HandleTempHotkey(int id)
    {
        if (closed) return;
        if (id == HK_REC)
        {
            if (recorder != null) StopRecording(false);
            else StartRecording();
        }
        else if (id == HK_PAUSE)
        {
            if (recorder != null) TogglePause();
        }
    }

    internal void OnFrameRectChanged(Rectangle rect)
    {
        if (closed) return;
        SaveFloatRect(rect);
        Bar?.SyncRect(rect);
    }

    public void SetFrameSize(int w, int h)
    {
        if (closed || Recording) return;
        var cur = Rect;
        var next = NormalizeRect(new Rectangle(cur.X, cur.Y, w, h));
        Frame.SetRect(next);
    }

    public void OnWatermarkChanged()
    {
        if (closed) return;
        Bar?.RefreshFromStore();
    }

    public void OpenWatermarkSettings()
    {
        if (closed) return;
        App.OpenWindow("watermark", null);
    }

    static void SaveFloatRect(Rectangle r)
    {
        Store.S.gifFloatRect = new[] { r.X, r.Y, r.Width, r.Height };
        Store.Save();
    }

    public void StartRecording()
    {
        if (closed || Recording || Starting) return;
        if (FfmpegService.Find() == null)
        {
            Toast.Say("녹화에는 FFmpeg가 필요합니다. 앱 설정의 준비 상태에서 설치하세요.");
            if (!Program.TestMode) App.OpenWindow("settings", null);
            return;
        }
        Starting = true;
        Bar.CommitInputs();
        var rect = Coords.Even(Rect);
        SaveFloatRect(rect);
        Frame.SetRecording(true, false);

        WatermarkLayer wmLayer = null;
        if (Store.S.gifWatermarkOn)
        {
            try
            {
                wmLayer = WatermarkRenderer.CreateLayer(rect.Size, Store.S.gifWatermark, out bool missing);
                if (missing)
                {
                    Log.Info("워터마크 로고 파일 없음: " + Store.S.gifWatermark.logoPath);
                    Toast.Say("로고 이미지 파일을 찾을 수 없어 로고를 생략했습니다.");
                }
            }
            catch (Exception e) { Log.Error("워터마크 준비", e); }
        }

        // 핸들과 중앙 칩이 화면에서 사라진 뒤 첫 프레임을 찍는다
        var t = new System.Windows.Forms.Timer { Interval = 50 };
        t.Tick += (s, e) =>
        {
            t.Stop(); t.Dispose();
            if (closed) { wmLayer?.Dispose(); Starting = false; return; }
            try
            {
                recorder = Recorder.BeginFloat(this, rect, wmLayer);
                Bar.SetRecording(recorder);
            }
            catch (Exception ex)
            {
                wmLayer?.Dispose();
                Frame?.SetRecording(false, false);
                Log.Error("GIF 녹화 시작", ex);
                Toast.Say("녹화 시작 실패: " + ex.Message);
            }
            finally { Starting = false; }
        };
        t.Start();
    }

    public void TogglePause()
    {
        if (recorder == null) return;
        recorder.TogglePause();
        Frame?.SetRecording(true, recorder.Paused);
        Bar?.SyncPaused(recorder.Paused);
    }

    public void StopRecording(bool saveNow)
    {
        if (recorder == null) return;
        Bar?.SetClosing();
        recorder.Stop(saveNow);
    }

    public void CancelRecording()
    {
        if (recorder == null) { Cancel(); return; }
        recorder.Cancel();
    }

    /// <summary>영역 다시 잡기: 프레임을 숨기고 영역 선택 오버레이를 연다. 취소(Esc)하면 직전 영역으로 복원</summary>
    public void ReselectRegion()
    {
        if (closed || Recording || Starting) return;
        var prev = Rect;
        CloseUiOnly();
        App.SelectRecordRegion("gif", onCancel: () =>
        {
            if (Current == null && Recorder.Current == null && RecordReady.Current == null)
                Open(prev);
        });
    }

    /// <summary>MP4 단축키 전환: 현재 영역을 유지한 채 MP4 준비 바로 전환</summary>
    public void SwitchToMp4()
    {
        if (closed || Recording || Starting) return;
        var rect = Rect;
        Cancel();
        RecordReady.Open("mp4", rect);
    }

    internal void OnRecorderFinished()
    {
        recorder = null;
        CloseUiOnly();
    }

    internal void OnUiClosed()
    {
        if (!closed) Cancel();
    }

    public void Cancel()
    {
        if (closed) return;
        if (recorder != null) { recorder.Cancel(); return; }
        CloseUiOnly();
        Log.Info("GIF 플로팅 녹화 준비 취소");
    }

    void CloseUiOnly()
    {
        if (closed) return;
        closed = true;
        if (Current == this) Current = null;
        UnregisterTempHotkeys();
        try { Bar?.SetClosing(); Bar?.Close(); } catch { }
        try { Frame?.Close(); } catch { }
        Bar = null; Frame = null;
    }
}

/// <summary>투명 플로팅 녹화 프레임: 8방향 리사이즈 핸들 + 중앙 이동 칩 + OS 네이티브 내부 클릭 통과(Region) + 이중 캡처 제외</summary>
class GifFrameForm : Form
{
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

    const int WM_DPICHANGED = 0x02E0;
    readonly GifFloatSession session;
    public Rectangle Rect { get; private set; }
    int dpi;
    bool recording, paused;
    string dragHit;
    Point dragStartScreen;
    Rectangle dragStartRect;

    int Dp(int v) => Coords.Scale(v, dpi);
    int Pad => Dp(8);
    int HandleSize => Dp(10);
    int ChipSize => Dp(32);

    public GifFrameForm(GifFloatSession session, Rectangle rect)
    {
        this.session = session;
        Rect = GifFloatSession.NormalizeRect(rect);
        dpi = W.DpiAt(new Point(Rect.X + Rect.Width / 2, Rect.Y + Rect.Height / 2));
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Ui.Page;
        Text = "CapStudio GIF 녹화 프레임";
        ApplyBoundsAndRegion();
        FormClosed += (s, e) => session.OnUiClosed();
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE | W.WS_EX_LAYERED;
            if (recording) p.ExStyle |= W.WS_EX_TRANSPARENT;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { SetLayeredWindowAttributes(Handle, 0, 255, 2); } catch { }
        CaptureExclude.Apply(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    public void SetRect(Rectangle rect)
    {
        rect = GifFloatSession.NormalizeRect(rect);
        if (rect == Rect) return;
        Rect = rect;
        dpi = W.DpiAt(new Point(Rect.X + Rect.Width / 2, Rect.Y + Rect.Height / 2));
        ApplyBoundsAndRegion();
        session.OnFrameRectChanged(Rect);
    }

    public void SetRecording(bool on, bool isPaused)
    {
        recording = on;
        paused = isPaused;
        if (IsHandleCreated)
        {
            int ex = W.GetWindowLong(Handle, W.GWL_EXSTYLE);
            int next = on ? (ex | W.WS_EX_TRANSPARENT) : (ex & ~W.WS_EX_TRANSPARENT);
            if (next != ex) W.SetWindowLong(Handle, W.GWL_EXSTYLE, next);
        }
        RebuildRegion();
        Invalidate();
    }

    void ApplyBoundsAndRegion()
    {
        int p = Pad;
        Bounds = new Rectangle(Rect.X - p, Rect.Y - p, Rect.Width + p * 2, Rect.Height + p * 2);
        RebuildRegion();
        Invalidate();
    }

    Rectangle[] HandleRects()
    {
        int p = Pad, w = Rect.Width, h = Rect.Height, hs = HandleSize, half = hs / 2;
        int l = p - 1, t = p - 1, r = p + w + 1, b = p + h + 1;
        int mx = p + w / 2, my = p + h / 2;
        return new[]
        {
            new Rectangle(l - half, t - half, hs, hs),   // nw
            new Rectangle(mx - half, t - half, hs, hs),  // n
            new Rectangle(r - half, t - half, hs, hs),   // ne
            new Rectangle(r - half, my - half, hs, hs),  // e
            new Rectangle(r - half, b - half, hs, hs),   // se
            new Rectangle(mx - half, b - half, hs, hs),  // s
            new Rectangle(l - half, b - half, hs, hs),   // sw
            new Rectangle(l - half, my - half, hs, hs),  // w
        };
    }

    static readonly string[] HandleNames = { "nw", "n", "ne", "e", "se", "s", "sw", "w" };

    Rectangle CenterChipRect()
    {
        int p = Pad, cs = ChipSize;
        return new Rectangle(p + (Rect.Width - cs) / 2, p + (Rect.Height - cs) / 2, cs, cs);
    }

    void RebuildRegion()
    {
        int p = Pad, w = Rect.Width, h = Rect.Height;
        // 바깥 2px 테두리 + 바깥 1px 어두운 외곽선 = Rect 바깥 3px 링 (내부 Rect는 0픽셀 오염)
        var reg = new Region(new Rectangle(p - 3, p - 3, w + 6, h + 6));
        reg.Exclude(new Rectangle(p, p, w, h));
        if (!recording)
        {
            foreach (var hr in HandleRects()) reg.Union(hr);
            reg.Union(CenterChipRect());
        }
        var old = Region;
        Region = reg;
        old?.Dispose();
    }

    /// <summary>시험용: 화면 좌표가 OS Region 기준 클릭 통과(내부 빈 영역)인지 확인한다</summary>
    public bool IsClickThrough(Point screenPt)
    {
        if (Region == null) return false;
        var client = new Point(screenPt.X - Left, screenPt.Y - Top);
        return !Region.IsVisible(client);
    }

    /// <summary>시험용: 핸들 또는 중앙 이동 칩을 코드로 조작한다</summary>
    public void ResizeByHandle(string handle, int dx, int dy)
    {
        if (recording) return;
        SetRect(ComputeDragRect(Rect, handle, dx, dy));
    }

    public void MoveBy(int dx, int dy) => ResizeByHandle("move", dx, dy);

    string HitTest(Point pt)
    {
        if (recording) return null;
        var hrs = HandleRects();
        for (int i = 0; i < hrs.Length; i++)
            if (Rectangle.Inflate(hrs[i], 2, 2).Contains(pt)) return HandleNames[i];
        if (CenterChipRect().Contains(pt)) return "move";
        int p = Pad;
        var outer = new Rectangle(p - 4, p - 4, Rect.Width + 8, Rect.Height + 8);
        var inner = new Rectangle(p + 1, p + 1, Math.Max(0, Rect.Width - 2), Math.Max(0, Rect.Height - 2));
        if (outer.Contains(pt) && !inner.Contains(pt)) return "move";
        return null;
    }

    static Cursor CursorFor(string hit) => hit switch
    {
        "nw" or "se" => Cursors.SizeNWSE,
        "ne" or "sw" => Cursors.SizeNESW,
        "n" or "s" => Cursors.SizeNS,
        "w" or "e" => Cursors.SizeWE,
        "move" => Cursors.SizeAll,
        _ => Cursors.Default,
    };

    public static Rectangle ComputeDragRect(Rectangle start, string hit, int dx, int dy)
    {
        var vs = SystemInformation.VirtualScreen;
        const int min = 64;
        if (hit == "move")
        {
            int x = Math.Clamp(start.X + dx, vs.Left, Math.Max(vs.Left, vs.Right - start.Width));
            int y = Math.Clamp(start.Y + dy, vs.Top, Math.Max(vs.Top, vs.Bottom - start.Height));
            return new Rectangle(x, y, start.Width, start.Height);
        }
        int l = start.Left, t = start.Top, r = start.Right, b = start.Bottom;
        if (hit.Contains('w')) l = Math.Clamp(start.Left + dx, vs.Left, r - min);
        if (hit.Contains('e')) r = Math.Clamp(start.Right + dx, l + min, vs.Right);
        if (hit.Contains('n')) t = Math.Clamp(start.Top + dy, vs.Top, b - min);
        if (hit.Contains('s')) b = Math.Clamp(start.Bottom + dy, t + min, vs.Bottom);
        int w = (r - l) & ~1, h = (b - t) & ~1;
        if (w < min) w = min;
        if (h < min) h = min;
        if (hit.Contains('w')) l = r - w;
        if (hit.Contains('n')) t = b - h;
        return GifFloatSession.NormalizeRect(new Rectangle(l, t, w, h));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (recording || e.Button != MouseButtons.Left) return;
        dragHit = HitTest(e.Location);
        if (dragHit == null) return;
        dragStartScreen = Cursor.Position;
        dragStartRect = Rect;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (recording) return;
        if (dragHit != null)
        {
            var cur = Cursor.Position;
            SetRect(ComputeDragRect(dragStartRect, dragHit, cur.X - dragStartScreen.X, cur.Y - dragStartScreen.Y));
            return;
        }
        Cursor = CursorFor(HitTest(e.Location));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (dragHit != null) { dragHit = null; Capture = false; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int p = Pad, w = Rect.Width, h = Rect.Height;
        Color borderCol = recording ? (paused ? Ui.Fg2 : Ui.Bad) : Ui.Info;

        // 1px 어두운 외곽선(#121212) — 밝은 배경에서도 테두리 시인성 확보
        using (var dark = new Pen(Ui.Page, 1))
            g.DrawRectangle(dark, p - 3, p - 3, w + 5, h + 5);
        // 2px CUI 테두리 (Rect 바깥 p-2 .. p-1)
        using (var pen = new Pen(borderCol, 2))
            g.DrawRectangle(pen, p - 1, p - 1, w + 2, h + 2);

        if (recording) return;

        // 8방향 리사이즈 핸들
        using var fill = new SolidBrush(Ui.Raised);
        using var hPen = new Pen(borderCol, 2);
        foreach (var hr in HandleRects())
        {
            g.FillRectangle(fill, hr);
            g.DrawRectangle(hPen, hr.X + 1, hr.Y + 1, hr.Width - 2, hr.Height - 2);
        }

        // 중앙 4방향 이동 칩
        var chip = CenterChipRect();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillRectangle(fill, chip);
        using (var cPen = new Pen(borderCol, 1))
            g.DrawRectangle(cPen, chip.X, chip.Y, chip.Width - 1, chip.Height - 1);
        int cx = chip.X + chip.Width / 2, cy = chip.Y + chip.Height / 2;
        int arm = Dp(8), arrow = Dp(3);
        using var ic = new Pen(Ui.Fg, Math.Max(1.5f, Dp(2) * 0.9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(ic, cx, cy - arm, cx, cy + arm);
        g.DrawLine(ic, cx - arm, cy, cx + arm, cy);
        g.DrawLines(ic, new[] { new Point(cx - arrow, cy - arm + arrow), new Point(cx, cy - arm), new Point(cx + arrow, cy - arm + arrow) });
        g.DrawLines(ic, new[] { new Point(cx - arrow, cy + arm - arrow), new Point(cx, cy + arm), new Point(cx + arrow, cy + arm - arrow) });
        g.DrawLines(ic, new[] { new Point(cx - arm + arrow, cy - arrow), new Point(cx - arm, cy), new Point(cx - arm + arrow, cy + arrow) });
        g.DrawLines(ic, new[] { new Point(cx + arm - arrow, cy - arrow), new Point(cx + arm, cy), new Point(cx + arm - arrow, cy + arrow) });
    }
}

/// <summary>하단 플로팅 컨트롤 바(대기: 상단 크기·다시 잡기·닫기 + 하단 5구역 / 녹화 중: 경과·일시정지·정지·바로 저장·취소)</summary>
class GifControlBar : Form
{
    const int WM_DPICHANGED = 0x02E0;
    readonly GifFloatSession session;
    Rectangle frameRect;
    int dpi;
    bool recording, closing, updating;
    Recorder recorder;
    readonly System.Windows.Forms.Timer tick = new() { Interval = 100 };
    readonly ToolTip tip = new() { InitialDelay = 250, ReshowDelay = 100, AutoPopDelay = 6000 };
    readonly Font font12, font12Bold, font11, font13Bold;

    // 대기 모드 컨트롤
    readonly Panel waitPanel;
    readonly Panel topStrip;
    readonly Button dimBtn, againBtn, closeBtn, recBtn, logoSetBtn;
    readonly Panel dimEditBox;
    readonly TextBox inFrameW, inFrameH;
    readonly CheckBox chkResize, chkCursor, chkLogo, chkEditAfter;
    readonly TextBox inResizeW, inResizeH, inFps;
    readonly Button btnQuality;
    readonly ContextMenuStrip qualMenu;
    readonly Label stateLbl, infoResize, infoQuality;
    readonly List<int> dividers = new();

    // 녹화 중 모드 컨트롤
    readonly Panel recPanel;
    readonly FlowLayoutPanel recRow;
    readonly Button btnPause, btnStop, btnSaveNow, btnCancel;
    int recLabelW;

    int Dp(int v) => Coords.Scale(v, dpi);
    int waitW, waitH, recW, recH;

    public GifControlBar(GifFloatSession session, Rectangle rect)
    {
        this.session = session;
        frameRect = rect;
        dpi = W.DpiAt(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
        font12 = Ui.Font(Dp(12));
        font12Bold = Ui.Font(Dp(12), true);
        font11 = Ui.Font(Dp(11));
        font13Bold = Ui.Font(Dp(13), true);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = Ui.Raised;
        Text = "CapStudio GIF 녹화 컨트롤 바";

        // ---------- 대기 모드 패널 ----------
        waitPanel = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Raised };
        topStrip = new Panel { Dock = DockStyle.Top, Height = Dp(32), BackColor = Ui.Surface };
        topStrip.Paint += (s, e) => { using var p = new Pen(Ui.Border); e.Graphics.DrawLine(p, 0, topStrip.Height - 1, topStrip.Width, topStrip.Height - 1); };

        dimBtn = MakeMiniBtn($"{rect.Width} × {rect.Height}", () => EnterDimEdit(), bg: Color.FromArgb(0x24, 0x24, 0x24));
        dimBtn.Location = new Point(Dp(10), Dp(5));
        tip.SetToolTip(dimBtn, "클릭하여 녹화 프레임 크기 직접 입력");

        dimEditBox = new Panel { Visible = false, BackColor = Ui.Surface, Height = Dp(24), Location = new Point(Dp(10), Dp(4)) };
        inFrameW = MakeNumInput(Dp(48), 4);
        var xLbl = MakeLbl("×", Ui.Fg2); xLbl.Location = new Point(Dp(51), Dp(4));
        inFrameH = MakeNumInput(Dp(48), 4);
        inFrameW.Parent.Parent.Location = new Point(0, Dp(1));
        inFrameH.Parent.Parent.Location = new Point(Dp(62), Dp(1));
        dimEditBox.Controls.AddRange(new Control[] { inFrameW.Parent.Parent, xLbl, inFrameH.Parent.Parent });
        dimEditBox.Width = Dp(114);
        inFrameW.KeyDown += DimEditKeyDown;
        inFrameH.KeyDown += DimEditKeyDown;
        inFrameW.LostFocus += DimEditLostFocus;
        inFrameH.LostFocus += DimEditLostFocus;

        stateLbl = MakeLbl("GIF 녹화 대기", Ui.Info, strong: true);
        againBtn = MakeGhostBtn("영역 다시 잡기", () => session.ReselectRegion());
        closeBtn = MakeGhostBtn("×", () => session.Cancel(), width: Dp(24));
        topStrip.Controls.AddRange(new Control[] { dimBtn, dimEditBox, stateLbl, againBtn, closeBtn });

        // 하단 5구역 본문
        int bodyTop = Dp(32) + Dp(8);
        int row1Y = bodyTop + Dp(3), row2Y = bodyTop + Dp(30);
        int x = Dp(10);

        // 구역 1: 녹화 (F5) 주요 버튼
        recBtn = new Button
        {
            Text = "", FlatStyle = FlatStyle.Flat, BackColor = Ui.Primary, ForeColor = Ui.PrimaryFg,
            Bounds = new Rectangle(x, bodyTop, Dp(70), Dp(56)), TabStop = false, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        };
        recBtn.FlatAppearance.BorderSize = 1;
        recBtn.FlatAppearance.BorderColor = Ui.Primary;
        recBtn.FlatAppearance.MouseOverBackColor = Ui.PrimaryHover;
        recBtn.FlatAppearance.MouseDownBackColor = Ui.PrimaryPress;
        recBtn.Paint += PaintRecButton;
        recBtn.Click += (s, e) => session.StartRecording();
        waitPanel.Controls.Add(recBtn);
        x += Dp(70) + Dp(10);
        dividers.Add(x);
        x += Dp(10);

        // 구역 2: 출력 GIF 리사이즈
        chkResize = MakeCheck("리사이즈", x, row1Y);
        infoResize = MakeInfo("출력 GIF 해상도 지정", x + chkResize.PreferredSize.Width + Dp(2), row1Y + Dp(1));
        var lblW = MakeLbl("가로", Ui.Fg2); lblW.Location = new Point(x, row2Y + Dp(3));
        inResizeW = MakeNumInput(Dp(48), 4); inResizeW.Parent.Parent.Location = new Point(x + Dp(28), row2Y);
        var lblH = MakeLbl("세로", Ui.Fg2); lblH.Location = new Point(x + Dp(82), row2Y + Dp(3));
        inResizeH = MakeNumInput(Dp(48), 4); inResizeH.Parent.Parent.Location = new Point(x + Dp(110), row2Y);
        waitPanel.Controls.AddRange(new Control[] { chkResize, infoResize, lblW, inResizeW.Parent.Parent, lblH, inResizeH.Parent.Parent });
        x += Dp(164);
        dividers.Add(x);
        x += Dp(10);

        // 구역 3: 커서 포함 + FPS
        chkCursor = MakeCheck("커서 포함", x, row1Y);
        var lblFps = MakeLbl("FPS", Ui.Fg2); lblFps.Location = new Point(x, row2Y + Dp(3));
        inFps = MakeNumInput(Dp(44), 2); inFps.Parent.Parent.Location = new Point(x + Dp(28), row2Y);
        waitPanel.Controls.AddRange(new Control[] { chkCursor, lblFps, inFps.Parent.Parent });
        x += Math.Max(chkCursor.PreferredSize.Width, Dp(76)) + Dp(10);
        dividers.Add(x);
        x += Dp(10);

        // 구역 4: 품질 (고/중/저) — CUI 다크 버튼 + 다크 메뉴(WinForms ComboBox 흰 테두리 방지)
        var lblQual = MakeLbl("품질", Ui.Fg2); lblQual.Location = new Point(x, row1Y + Dp(2));
        infoQuality = MakeInfo("팔레트 색상 수와 디더링 단계 (고 256색 / 중 128색 / 저 64색)", x + lblQual.PreferredSize.Width + Dp(2), row1Y + Dp(1));
        qualMenu = Ui.Menu();
        foreach (var (code, label) in new[] { ("high", "고 (256색)"), ("medium", "중 (128색)"), ("low", "저 (64색)") })
        {
            string c = code;
            var mi = new ToolStripMenuItem(label);
            mi.Click += (s, e) => { Store.S.gifQuality = c; Store.Save(); RefreshFromStore(); };
            qualMenu.Items.Add(mi);
        }
        btnQuality = new Button
        {
            Text = "고 ▾", FlatStyle = FlatStyle.Flat, BackColor = Ui.Page, ForeColor = Ui.Fg,
            Font = font12Bold, Bounds = new Rectangle(x, row2Y, Dp(56), Dp(24)),
            TabStop = false, Cursor = Cursors.Hand, UseVisualStyleBackColor = false, TextAlign = ContentAlignment.MiddleCenter,
        };
        btnQuality.FlatAppearance.BorderSize = 1; btnQuality.FlatAppearance.BorderColor = Ui.Edge;
        btnQuality.FlatAppearance.MouseOverBackColor = Ui.BtnHover; btnQuality.FlatAppearance.MouseDownBackColor = Ui.BtnPress;
        btnQuality.Click += (s, e) => qualMenu.Show(btnQuality, new Point(0, btnQuality.Height));
        waitPanel.Controls.AddRange(new Control[] { lblQual, infoQuality, btnQuality });
        x += Dp(62);
        dividers.Add(x);
        x += Dp(10);

        // 구역 5: 로고 삽입 + 설정 / 편집 후 저장
        chkLogo = MakeCheck("로고 삽입", x, row1Y);
        logoSetBtn = MakeMiniBtn("설정", () => session.OpenWatermarkSettings());
        logoSetBtn.Location = new Point(x + chkLogo.PreferredSize.Width + Dp(4), row1Y - Dp(2));
        chkEditAfter = MakeCheck("편집 후 저장", x, row2Y + Dp(1));
        waitPanel.Controls.AddRange(new Control[] { chkLogo, logoSetBtn, chkEditAfter });
        x += Math.Max(chkLogo.PreferredSize.Width + Dp(4) + logoSetBtn.Width, chkEditAfter.PreferredSize.Width) + Dp(12);

        waitW = x;
        waitH = Dp(32) + Dp(72);
        waitPanel.Controls.Add(topStrip);
        waitPanel.Paint += PaintWaitPanel;

        // 상단 오른쪽 버튼 배치
        LayoutTopStrip();

        // 이벤트 연결 (Store.S 양방향 동기화)
        chkResize.CheckedChanged += (s, e) => { if (updating) return; Store.S.gifResizeOn = chkResize.Checked; Store.Save(); SyncResizeEnabled(); };
        inResizeW.Leave += (s, e) => CommitInputs();
        inResizeH.Leave += (s, e) => CommitInputs();
        inResizeW.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitInputs(); } };
        inResizeH.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitInputs(); } };
        chkCursor.CheckedChanged += (s, e) => { if (updating) return; Store.S.recordCursor = chkCursor.Checked; Store.Save(); };
        inFps.Leave += (s, e) => CommitInputs();
        inFps.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitInputs(); } };
        chkLogo.CheckedChanged += (s, e) =>
        {
            if (updating) return;
            Store.S.gifWatermarkOn = chkLogo.Checked;
            Store.Save();
            if (chkLogo.Checked && !Store.S.gifWatermark.HasActiveContent())
                session.OpenWatermarkSettings();
        };
        chkEditAfter.CheckedChanged += (s, e) =>
        {
            if (updating) return;
            Store.S.afterRecord = chkEditAfter.Checked ? "editor" : "save";
            Store.Save();
        };

        // ---------- 녹화 중 모드 패널 ----------
        recPanel = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Raised, Visible = false };
        recRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Ui.Raised };
        btnPause = Ui.Button("일시정지", dpi, () => session.TogglePause());
        btnStop = Ui.Button("정지 (F5)", dpi, () => session.StopRecording(false), primary: true);
        btnSaveNow = Ui.Button("바로 저장", dpi, () => session.StopRecording(true));
        btnCancel = Ui.Button("취소", dpi, () => session.CancelRecording(), danger: true);
        recRow.Controls.AddRange(new Control[] { btnPause, btnStop, btnSaveNow, btnCancel });
        recPanel.Controls.Add(recRow);
        recPanel.Paint += PaintRecPanel;
        int pad = Dp(8);
        recLabelW = Dp(128);
        recH = Dp(46);
        recRow.PerformLayout();
        recW = pad + recLabelW + recRow.PreferredSize.Width + pad;
        recRow.Location = new Point(pad + recLabelW, (recH - Dp(30)) / 2);

        Controls.Add(waitPanel);
        Controls.Add(recPanel);

        RefreshFromStore();
        Reposition();

        Shown += (s, e) => { ActiveControl = null; };
        FormClosing += (s, e) =>
        {
            if (recording && !closing && !session.IsClosed && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };
        tick.Tick += (s, e) => { if (recording && !IsDisposed) recPanel.Invalidate(new Rectangle(0, 0, pad + recLabelW, recH)); };
        FormClosed += (s, e) =>
        {
            tick.Dispose(); tip.Dispose(); qualMenu.Dispose();
            font12.Dispose(); font12Bold.Dispose(); font11.Dispose(); font13Bold.Dispose();
            session.OnUiClosed();
        };
    }

    protected override bool ShowWithoutActivation => Program.TestMode;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= W.WS_EX_TOOLWINDOW;
            if (Program.TestMode) p.ExStyle |= W.WS_EX_NOACTIVATE;
            return p;
        }
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); CaptureExclude.Apply(Handle); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            if (dimEditBox.Visible) { ExitDimEdit(false); return true; }
            if (!recording) { session.Cancel(); return true; }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>배치 규칙: ① 아래쪽 바깥 → ② 위쪽 바깥 → ③ 프레임 내부 하단(캡처 제외 적용). 수평은 작업 영역 내 클램프</summary>
    public static Rectangle NearBelow(Rectangle rect, int w, int h, int dpi)
    {
        var scr = Screen.FromRectangle(rect);
        var wa = scr.WorkingArea;
        int gap = Coords.Scale(8, dpi);
        int x = Math.Clamp(rect.X + (rect.Width - w) / 2, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - w - 4));
        int y;
        if (rect.Bottom + gap + h <= wa.Bottom) y = rect.Bottom + gap;
        else if (rect.Top - h - gap >= wa.Top) y = rect.Top - h - gap;
        else y = Math.Clamp(rect.Bottom - h - gap, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - h - 4));
        return new Rectangle(x, y, w, h);
    }

    void Reposition()
    {
        int w = recording ? recW : waitW, h = recording ? recH : waitH;
        Bounds = NearBelow(frameRect, w, h, dpi);
    }

    void LayoutTopStrip()
    {
        closeBtn.Location = new Point(waitW - Dp(30), Dp(4));
        againBtn.Location = new Point(closeBtn.Left - againBtn.Width - Dp(4), Dp(4));
        stateLbl.Location = new Point((dimEditBox.Visible ? dimEditBox.Right : dimBtn.Right) + Dp(8), Dp(8));
    }

    public void SyncRect(Rectangle rect)
    {
        frameRect = rect;
        dimBtn.Text = $"{rect.Width} × {rect.Height}";
        LayoutTopStrip();
        Reposition();
    }

    public void RefreshFromStore()
    {
        updating = true;
        try
        {
            var s = Store.S;
            chkResize.Checked = s.gifResizeOn;
            inResizeW.Text = s.gifResizeW.ToString();
            inResizeH.Text = s.gifResizeH.ToString();
            SyncResizeEnabled();
            chkCursor.Checked = s.recordCursor;
            inFps.Text = s.gifFps.ToString();
            btnQuality.Text = s.gifQuality switch { "medium" => "중 ▾", "low" => "저 ▾", _ => "고 ▾" };
            chkLogo.Checked = s.gifWatermarkOn;
            chkEditAfter.Checked = s.afterRecord == "editor";
        }
        finally { updating = false; }
    }

    void SyncResizeEnabled()
    {
        bool on = chkResize.Checked;
        inResizeW.Enabled = on; inResizeH.Enabled = on;
        Color bg = on ? Ui.Page : Ui.DisBg, fg = on ? Ui.Fg : Ui.DisFg, edge = on ? Ui.Edge : Ui.DisBorder;
        inResizeW.BackColor = bg; inResizeW.ForeColor = fg;
        inResizeH.BackColor = bg; inResizeH.ForeColor = fg;
        inResizeW.Parent.BackColor = bg; inResizeH.Parent.BackColor = bg;
        inResizeW.Parent.Parent.BackColor = edge; inResizeH.Parent.Parent.BackColor = edge;
    }

    public void CommitInputs()
    {
        if (updating) return;
        if (dimEditBox.Visible) ExitDimEdit(true);
        bool changed = false;
        if (int.TryParse(inResizeW.Text.Trim(), out int rw)) { Store.S.gifResizeW = Math.Clamp(rw, 16, 3840); changed = true; }
        if (int.TryParse(inResizeH.Text.Trim(), out int rh)) { Store.S.gifResizeH = Math.Clamp(rh, 16, 3840); changed = true; }
        if (int.TryParse(inFps.Text.Trim(), out int fps)) { Store.S.gifFps = Math.Clamp(fps, 5, 30); changed = true; }
        if (changed) Store.Save();
        RefreshFromStore();
    }

    void EnterDimEdit()
    {
        if (recording) return;
        inFrameW.Text = frameRect.Width.ToString();
        inFrameH.Text = frameRect.Height.ToString();
        dimBtn.Visible = false;
        dimEditBox.Visible = true;
        LayoutTopStrip();
        inFrameW.Focus();
        inFrameW.SelectAll();
    }

    void ExitDimEdit(bool apply)
    {
        if (!dimEditBox.Visible) return;
        if (apply && int.TryParse(inFrameW.Text.Trim(), out int w) && int.TryParse(inFrameH.Text.Trim(), out int h))
            session.SetFrameSize(w, h);
        dimEditBox.Visible = false;
        dimBtn.Visible = true;
        LayoutTopStrip();
    }

    void DimEditKeyDown(object s, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ExitDimEdit(true); }
        else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; ExitDimEdit(false); }
    }

    void DimEditLostFocus(object s, EventArgs e)
    {
        if (dimEditBox.Visible && !inFrameW.Focused && !inFrameH.Focused) ExitDimEdit(true);
    }

    public void SetRecording(Recorder rec)
    {
        recorder = rec;
        recording = true;
        closing = false;
        ExitDimEdit(false);
        waitPanel.Visible = false;
        recPanel.Visible = true;
        btnPause.Text = "일시정지";
        foreach (Control c in recRow.Controls) c.Enabled = true;
        Reposition();
        tick.Start();
        recPanel.Invalidate();
    }

    public void SyncPaused(bool isPaused)
    {
        btnPause.Text = isPaused ? "계속" : "일시정지";
        recPanel.Invalidate();
    }

    public void SetClosing()
    {
        if (IsDisposed) return;
        closing = true;
        foreach (Control c in recRow.Controls) c.Enabled = false;
        recPanel.Invalidate();
    }
    public bool IsClosing => closing;

    // ---- 시험용 조작 도우미 ----
    public bool PressWaitButton(string name)
    {
        Button target = name switch
        {
            "녹화" => recBtn,
            "영역 다시 잡기" => againBtn,
            "닫기" => closeBtn,
            "설정" => logoSetBtn,
            "크기" => dimBtn,
            _ => null,
        };
        if (target == null || !target.Enabled) return false;
        target.PerformClick();
        return true;
    }
    public bool PressRecButton(string text)
    {
        var b = recRow.Controls.OfType<Button>().FirstOrDefault(x => x.Text == text && x.Enabled);
        if (b == null) return false;
        b.PerformClick();
        return true;
    }
    public void SetInlineSize(int w, int h) { EnterDimEdit(); inFrameW.Text = w.ToString(); inFrameH.Text = h.ToString(); ExitDimEdit(true); }
    public void SetResize(bool on, int? w = null, int? h = null)
    {
        chkResize.Checked = on;
        if (w.HasValue) inResizeW.Text = w.Value.ToString();
        if (h.HasValue) inResizeH.Text = h.Value.ToString();
        CommitInputs();
    }
    public void SetFps(int fps) { inFps.Text = fps.ToString(); CommitInputs(); }
    public void SetCursor(bool on) { chkCursor.Checked = on; }
    public void SetQuality(string q) { Store.S.gifQuality = q is "medium" or "low" ? q : "high"; Store.Save(); RefreshFromStore(); }
    public void SetLogoToggle(bool on) { chkLogo.Checked = on; }
    public void SetEditAfter(bool on) { chkEditAfter.Checked = on; }
    public string DimText => dimBtn.Text;
    public bool IsRecordingView => recording;

    // ---- 컨트롤 생성 도우미 ----
    Label MakeLbl(string text, Color fg, bool strong = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = fg, BackColor = Color.Transparent, Font = strong ? font12Bold : font12,
    };
    Label MakeInfo(string tooltip, int x, int y)
    {
        var l = new Label
        {
            Text = "ⓘ", AutoSize = true, ForeColor = Ui.Fg2, BackColor = Color.Transparent,
            Font = font12, Location = new Point(x, y), Cursor = Cursors.Help,
        };
        tip.SetToolTip(l, tooltip);
        return l;
    }
    CheckBox MakeCheck(string text, int x, int y) => new()
    {
        Text = text, AutoSize = true, ForeColor = Ui.Fg, BackColor = Color.Transparent,
        Font = font12, Location = new Point(x, y), TabStop = false, Cursor = Cursors.Hand,
    };
    TextBox MakeNumInput(int w, int maxLen)
    {
        var outer = new Panel { Size = new Size(w, Dp(24)), Padding = new Padding(1), BackColor = Ui.Edge };
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Page, Padding = new Padding(Dp(4), Dp(3), Dp(4), Dp(2)) };
        var tb = new TextBox
        {
            BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, BackColor = Ui.Page, ForeColor = Ui.Fg,
            Font = font12, TextAlign = HorizontalAlignment.Right, MaxLength = maxLen, TabStop = true,
        };
        inner.Controls.Add(tb);
        outer.Controls.Add(inner);
        return tb;
    }
    Button MakeMiniBtn(string text, Action click, Color? bg = null)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = bg ?? Ui.Btn, ForeColor = Ui.Fg,
            Font = font12Bold, Height = Dp(22), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(Dp(6), 0, Dp(6), 0), TabStop = false, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderSize = 1; b.FlatAppearance.BorderColor = Ui.BtnBorder;
        b.FlatAppearance.MouseOverBackColor = Ui.BtnHover; b.FlatAppearance.MouseDownBackColor = Ui.BtnPress;
        b.Click += (s, e) => click();
        return b;
    }
    Button MakeGhostBtn(string text, Action click, int width = 0)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = Ui.Surface, ForeColor = Ui.Fg2,
            Font = font12Bold, Height = Dp(24), AutoSize = width == 0, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = width == 0 ? new Padding(Dp(6), 0, Dp(6), 0) : Padding.Empty, TabStop = false, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        };
        if (width > 0) b.Width = width;
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Ui.BtnHover; b.FlatAppearance.MouseDownBackColor = Ui.BtnPress;
        b.Click += (s, e) => click();
        return b;
    }

    // ---- 페인트 ----
    void PaintRecButton(object s, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        int d = Dp(14);
        using (var dot = new SolidBrush(Color.FromArgb(0xD9, 0x38, 0x32)))
            g.FillEllipse(dot, (recBtn.Width - d) / 2, Dp(7), d, d);
        using var fg1 = new SolidBrush(Ui.PrimaryFg);
        using var fg2 = new SolidBrush(Color.FromArgb(0x4A, 0x4A, 0x52));
        using var sf = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString("녹화", font12Bold, fg1, recBtn.Width / 2f, Dp(24), sf);
        g.DrawString("F5", font11, fg2, recBtn.Width / 2f, Dp(40), sf);
    }

    void PaintWaitPanel(object s, PaintEventArgs e)
    {
        var g = e.Graphics;
        using var border = new Pen(Color.FromArgb(0x38, 0x38, 0x38));
        g.DrawRectangle(border, 0, 0, waitPanel.Width - 1, waitPanel.Height - 1);
        using var div = new Pen(Ui.Border);
        int y1 = Dp(32) + Dp(8), y2 = waitPanel.Height - Dp(8);
        foreach (int dx in dividers) g.DrawLine(div, dx, y1, dx, y2);
    }

    void PaintRecPanel(object s, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var edge = new Pen(Ui.Border);
        g.DrawRectangle(edge, 0, 0, recPanel.Width - 1, recPanel.Height - 1);
        var t = recorder?.Elapsed ?? TimeSpan.Zero;
        string time = $"{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}";
        string label = closing ? "저장 중" : (recorder?.Paused == true ? "일시정지" : "GIF 녹화");
        using var c1 = new SolidBrush(recorder?.Paused == true || closing ? Ui.Fg2 : Ui.Bad);
        using var c2 = new SolidBrush(Ui.Fg);
        float y = (recPanel.Height - font13Bold.GetHeight(g)) / 2f;
        g.DrawString(label, font13Bold, c1, Dp(10), y);
        g.DrawString(time, font13Bold, c2, Dp(10) + g.MeasureString(label, font13Bold).Width + Dp(4), y);
    }
}
