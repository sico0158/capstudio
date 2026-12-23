using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace CapStudio;

/// <summary>캡처 오버레이. 단축키를 누른 순간의 화면을 통째로 찍어 멈춘 그림 위에서 영역을 고른다.
/// 창 하나가 모든 모니터(가상 화면)를 덮고, 그리기·좌표는 전부 물리 픽셀이라 모니터마다 배율이 달라도 고른 영역과 저장된 그림이 1픽셀도 어긋나지 않는다.
/// 그리기: 밝은 화면·어두운 화면을 열 때 한 번만 만들어 두고, 마우스가 움직이면 바뀐 자리(영역 띠·테두리·십자선·확대경·글자)만 버퍼에 다시 그려 그 자리만 창에 복사한다(항목 635, 전체 다시 그리기는 5120×1440에서 한 장 47ms).
/// 모드: region(끌어서 영역) · window(마우스 아래 창 하이라이트 후 클릭) · fixed(고정 크기 틀) · record(끌면 영역, 클릭하면 그 창)</summary>
class CaptureOverlay : Form
{
    public event Action<Bitmap, Rectangle> Done;   // 취소면 (null, 빈 사각형)
    public readonly string Mode;
    public Rectangle Area;                          // 오버레이가 덮는 화면 영역(물리 픽셀)
    Surface shot, dark, back;                       // 멈춘 화면 · 그것을 어둡게 한 화면 · 창에 보일 그림
    Rectangle[] update = Array.Empty<Rectangle>();  // 이번 WM_PAINT가 그려야 하는 조각들
    Scene shown, last;                              // back에 그려진 상태 · 마지막으로 창에 알린 상태
    List<(IntPtr h, Rectangle r, string title)> windows = new();
    Point? down; Point cur; bool dragging, finished;
    public double ShownMs = -1;
    readonly long startedAt;
    static readonly Color Accent = Color.FromArgb(0x7c, 0xc4, 0xf0);
    /// <summary>시험용: 덮을 영역과 화면 그림을 바꿔 끼운다(숨은 데스크톱에서는 화면 복사가 안 됨). 모든 캡처·녹화(ScreenGrab.GrabTo)가 이 그림을 쓴다. 그림은 시험 쪽이 치운다</summary>
    public static Rectangle? TestArea; public static Func<Rectangle, Bitmap> TestGrab;

    public CaptureOverlay(string mode)
    {
        Mode = mode;
        startedAt = App.HotkeyAt != 0 ? App.HotkeyAt : Stopwatch.GetTimestamp(); App.HotkeyAt = 0;
        // 시험(--monitor)에서는 그 모니터만 덮어 사용자 화면을 가리지 않는다
        Area = TestArea ?? (Program.Monitor > 0 ? App.TargetScreen().Bounds : SystemInformation.VirtualScreen);
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true;
        AutoScaleMode = AutoScaleMode.None; KeyPreview = true; Cursor = Cursors.Cross; BackColor = Color.Black;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
    }
    protected override bool ShowWithoutActivation => Program.TestMode;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW; if (Program.TestMode) p.ExStyle |= W.WS_EX_NOACTIVATE; return p; } }

    /// <summary>화면을 찍고 창을 띄운다. 중간에 실패하면 버퍼(화면 3장)와 창을 치우고 예외를 그대로 넘긴다</summary>
    public void Start() { try { Begin(); } catch { finished = true; Dispose(); throw; } }
    void Begin()
    {
        if (Mode is "window" or "record") windows = W.TopWindows();
        shot = new Surface(Area.Size); dark = new Surface(Area.Size); back = new Surface(Area.Size);
        ScreenGrab.GrabTo(shot.Dc, Area);
        Surface.Dim(shot, dark);
        W.GetCursorPos(out var p); cur = new Point(p.X - Area.X, p.Y - Area.Y);
        shown = last = MakeScene(); Compose(back, IntPtr.Zero, last);
        Bounds = Area;
        Show();
        // 창이 뜬 뒤 실제 자리를 물리 픽셀로 다시 맞춘다(배율이 다른 모니터에 걸칠 때 WinForms가 크기를 바꾸지 못하게)
        W.SetWindowPos(Handle, W.TOPMOST, Area.X, Area.Y, Area.Width, Area.Height, Program.TestMode ? W.NOACTIVATE : 0);
        if (!Program.TestMode) { Activate(); W.SetForegroundWindow(Handle); }
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x02E0) return; // WM_DPICHANGED: 배율이 바뀌어도 창 크기를 건드리지 않는다
        if (m.Msg == 0x000F) update = W.UpdateRects(Handle); // WM_PAINT
        base.WndProc(ref m);
    }

    /// <summary>오버레이 창의 실제 화면 원점(물리 픽셀). 창 좌표 → 화면 좌표 변환의 기준</summary>
    public Point Origin() { W.GetWindowRect(Handle, out var r); return new Point(r.L, r.T); }

    Rectangle WindowAt(Point client)
    {
        var screen = new Point(client.X + Area.X, client.Y + Area.Y);
        foreach (var w in windows) if (w.r.Contains(screen)) { var r = Coords.Clamp(w.r, Area); return new Rectangle(r.X - Area.X, r.Y - Area.Y, r.Width, r.Height); }
        return Rectangle.Empty;
    }
    Rectangle FixedRect(Point client) => Coords.FixedAt(client, new Size(Store.S.fixedW, Store.S.fixedH), new Rectangle(Point.Empty, Area.Size));

    Rectangle Current()
    {
        if (dragging && down is { } d) return Coords.Clamp(Coords.FromPoints(d, cur), new Rectangle(Point.Empty, Area.Size));
        if (Mode == "fixed") return FixedRect(cur);
        if (Mode is "window" or "record") return WindowAt(cur);
        return Rectangle.Empty;
    }

    // ---- 입력: 시험이 같은 함수를 직접 부른다 ----
    public void PointerDown(Point client) { cur = client; down = client; dragging = false; Changed(); }
    public void PointerMove(Point client)
    {
        cur = client;
        if (down is { } d && Mode is "region" or "record" && (Math.Abs(client.X - d.X) > 2 || Math.Abs(client.Y - d.Y) > 2)) dragging = true;
        Changed();
    }
    public void PointerUp(Point client)
    {
        cur = client;
        var r = Current();
        bool wasDrag = dragging; down = null; dragging = false;
        if (Mode == "region" && !wasDrag) { Changed(); return; }
        if (r.Width < 2 || r.Height < 2) { Changed(); return; }
        Finish(r);
    }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) PointerDown(e.Location); else if (e.Button == MouseButtons.Right) Cancel(); }
    protected override void OnMouseMove(MouseEventArgs e) => PointerMove(e.Location);
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left) PointerUp(e.Location); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Cancel(); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (!Program.TestMode && !finished) BeginInvoke(Cancel); }

    bool doneSent;
    void Send(Bitmap bmp, Rectangle screen)
    {
        if (doneSent) { bmp?.Dispose(); return; }
        doneSent = true;
        try { Done?.Invoke(bmp, screen); } catch (Exception e) { Log.Error("캡처 뒤 처리", e); }
    }
    public void Cancel()
    {
        if (finished) return; finished = true;
        Hide(); Send(null, Rectangle.Empty); Close();
    }
    void Finish(Rectangle client)
    {
        if (finished) return; finished = true;
        var origin = Origin();
        var screen = Coords.ToScreen(client, origin);
        if (Mode == "record") screen = Coords.Even(screen);
        // 멈춘 그림에서 잘라 낸다: 오버레이 선·확대경이 섞이지 않고, 누른 순간의 화면 그대로다
        Bitmap bmp = null;
        try
        {
            // 창 원점이 덮은 영역과 어긋나도(배율이 다른 모니터) 멈춘 그림 밖을 자르지 않게 맞춘다
            var src = Coords.Clamp(new Rectangle(screen.X - Area.X, screen.Y - Area.Y, screen.Width, screen.Height), new Rectangle(Point.Empty, Area.Size));
            if (Mode == "record") src = Coords.Even(src);
            if (src.Width >= 2 && src.Height >= 2) { screen = new Rectangle(src.X + Area.X, src.Y + Area.Y, src.Width, src.Height); bmp = shot.Cut(src); }
        }
        catch (Exception e) { Log.Error("캡처 자르기", e); bmp = null; }
        Hide();
        Send(bmp, bmp == null ? Rectangle.Empty : screen);
        Close();
    }
    // Alt+F4 등 다른 길로 닫혀도 기다리는 쪽(캡처 중 표시)을 풀어 준다
    protected override void OnFormClosed(FormClosedEventArgs e) { base.OnFormClosed(e); finished = true; Send(null, Rectangle.Empty); Free(); }
    protected override void Dispose(bool disposing) { if (disposing) Free(); base.Dispose(disposing); }
    void Free() { shot?.Dispose(); dark?.Dispose(); back?.Dispose(); shot = dark = back = null; font?.Dispose(); font = null; }

    // ---- 그리기 ----
    /// <summary>한 순간에 보일 것과 그 자리. 자리를 여기서 한 번만 정해 그리기와 '바뀐 자리' 계산이 같은 값을 쓴다</summary>
    record struct Scene(Rectangle Sel, float S, string SizeText, Rectangle SizeBox, bool Cross, Point Cur, Rectangle Loupe, string PosText, Rectangle PosBox);
    const int LoupeN = 15;
    static int LoupeCell(float s) => Math.Max(4, (int)Math.Round(8 * s));
    static float PenWidth(float s) => Math.Max(1f, (float)Math.Round(1.5f * s));
    Font font; float fontS;
    Font FontFor(float s) { if (font == null || fontS != s) { font?.Dispose(); font = Ui.Font(12f * s); fontS = s; } return font; }

    Scene MakeScene()
    {
        var sc = new Scene { Sel = Current(), Cur = cur, S = W.DpiAt(new Point(cur.X + Area.X, cur.Y + Area.Y)) / 96f, Cross = Mode is "region" or "record" || dragging };
        float s = sc.S; using var g = Graphics.FromHdc(back.Dc);
        if (!sc.Sel.IsEmpty)
        {
            var r = sc.Sel; sc.SizeText = $"{r.Width} × {r.Height}";
            sc.SizeBox = LabelBox(g, sc.SizeText, new Point(r.X, r.Y - (int)(26 * s) < 0 ? r.Y + (int)(6 * s) : r.Y - (int)(26 * s)), s);
        }
        if (sc.Cross)
        {
            // 확대경: 마우스가 놓인 모니터 안에 가둔다. 화면 끝에서는 반대쪽으로 옮긴다
            int size = LoupeN * LoupeCell(s), gap = (int)(18 * s), labelH = (int)(22 * s), x = cur.X + gap, y = cur.Y + gap;
            var mon = Screen.FromPoint(new Point(cur.X + Area.X, cur.Y + Area.Y)).Bounds; mon.Offset(-Area.X, -Area.Y); mon.Intersect(new Rectangle(Point.Empty, Area.Size));
            if (x + size > mon.Right) x = cur.X - gap - size;
            if (y + size + labelH > mon.Bottom) y = cur.Y - gap - size - labelH;
            sc.Loupe = new Rectangle(x, y, size, size);
            sc.PosText = $"{cur.X + Area.X}, {cur.Y + Area.Y}"; sc.PosBox = LabelBox(g, sc.PosText, new Point(x - 1, y + size + 2), s);
        }
        return sc;
    }
    /// <summary>글자 칸의 자리(그려지는 소수 폭을 올림한 사각형)</summary>
    Rectangle LabelBox(Graphics g, string text, Point at, float s) { var m = g.MeasureString(text, FontFor(s)); return new Rectangle(at.X, at.Y, (int)Math.Ceiling(m.Width + 10 * s), (int)Math.Ceiling(m.Height + 4 * s)); }

    /// <summary>두 상태 사이에 달라질 수 있는 자리. 빠뜨리면 화면에 잔상이 남으므로 선 둘레는 넉넉히 잡는다</summary>
    List<Rectangle> Diff(in Scene a, in Scene b)
    {
        var l = new List<Rectangle>(24); var all = new Rectangle(Point.Empty, Area.Size);
        void Add(Rectangle r) { r.Intersect(all); if (r.Width > 0 && r.Height > 0) l.Add(r); }
        void Edge(in Scene s)
        {
            if (s.Sel.IsEmpty) return; var r = s.Sel; int p = (int)PenWidth(s.S) + 1;
            Add(Rectangle.FromLTRB(r.Left - p, r.Top - p, r.Right + p, r.Top + p)); Add(Rectangle.FromLTRB(r.Left - p, r.Bottom - 1 - p, r.Right + p, r.Bottom + p));
            Add(Rectangle.FromLTRB(r.Left - p, r.Top - p, r.Left + p, r.Bottom + p)); Add(Rectangle.FromLTRB(r.Right - 1 - p, r.Top - p, r.Right + p, r.Bottom + p));
        }
        void Mark(in Scene s)
        {
            if (!s.Cross) return;
            Add(new Rectangle(0, s.Cur.Y - 2, all.Width, 5)); Add(new Rectangle(s.Cur.X - 2, 0, 5, all.Height));
            Add(Rectangle.Inflate(s.Loupe, 3, 3)); Add(Rectangle.Inflate(s.PosBox, 2, 2));
        }
        if (a.Sel != b.Sel || a.S != b.S)
        {
            Edge(a); Edge(b); Minus(a.Sel, b.Sel, Add); Minus(b.Sel, a.Sel, Add);
            if (!a.Sel.IsEmpty) Add(Rectangle.Inflate(a.SizeBox, 2, 2)); if (!b.Sel.IsEmpty) Add(Rectangle.Inflate(b.SizeBox, 2, 2));
        }
        if (a.Cur != b.Cur || a.Cross != b.Cross || a.S != b.S) { Mark(a); Mark(b); }
        return Merge(l);
    }
    /// <summary>가까이 겹치는 조각을 합친다(창 복사는 넓이보다 조각 수가 비싸다). 합쳐서 더 그리는 넓이가 6만 픽셀을 넘으면 따로 둔다</summary>
    static List<Rectangle> Merge(List<Rectangle> l)
    {
        static long Size(Rectangle r) => (long)r.Width * r.Height;
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < l.Count; i++) for (int j = l.Count - 1; j > i; j--)
                {
                    var u = Rectangle.Union(l[i], l[j]);
                    if (Size(u) - Size(l[i]) - Size(l[j]) + Size(Rectangle.Intersect(l[i], l[j])) > 60000) continue;
                    l[i] = u; l.RemoveAt(j); again = true;
                }
        }
        return l;
    }
    /// <summary>a에서 b를 뺀 나머지(최대 네 조각)</summary>
    static void Minus(Rectangle a, Rectangle b, Action<Rectangle> add)
    {
        if (a.IsEmpty) return; var c = Rectangle.Intersect(a, b); if (c.Width <= 0 || c.Height <= 0) { add(a); return; }
        add(Rectangle.FromLTRB(a.Left, a.Top, a.Right, c.Top)); add(Rectangle.FromLTRB(a.Left, c.Bottom, a.Right, a.Bottom));
        add(Rectangle.FromLTRB(a.Left, c.Top, c.Left, c.Bottom)); add(Rectangle.FromLTRB(c.Right, c.Top, a.Right, c.Bottom));
    }
    static IntPtr RegionOf(List<Rectangle> l)
    {
        var all = W.CreateRectRgn(0, 0, 0, 0);
        foreach (var r in l) { var one = W.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom); W.CombineRgn(all, all, one, 2 /* RGN_OR */); W.DeleteObject(one); }
        return all;
    }

    /// <summary>시험용: 창에 '다시 그려라'라고 알린 자리(시험이 읽고 비운다)</summary>
    public readonly List<Rectangle> TestDirty = new();
    /// <summary>마우스·영역이 바뀜: 달라진 자리만 다시 그리게 한다</summary>
    void Changed()
    {
        if (back == null) return;
        var now = MakeScene(); var l = Diff(last, now); last = now;
        if (l.Count == 0) return;
        if (Program.TestMode) TestDirty.AddRange(l);
        var rgn = RegionOf(l); W.InvalidateRgn(Handle, rgn, false); W.DeleteObject(rgn);
    }

    /// <summary>rgn(0이면 전체) 안을 처음부터 다시 그린다. 어느 자리든 이 순서 하나로만 그려서 부분 그리기와 전체 그리기가 같다</summary>
    void Compose(Surface to, IntPtr rgn, in Scene sc)
    {
        W.SelectClipRgn(to.Dc, rgn);
        try
        {
            W.BitBlt(to.Dc, 0, 0, Area.Width, Area.Height, dark.Dc, 0, 0, W.SRCCOPY);
            var r = sc.Sel; if (!r.IsEmpty) W.BitBlt(to.Dc, r.X, r.Y, r.Width, r.Height, shot.Dc, r.X, r.Y, W.SRCCOPY);
            using var g = Graphics.FromHdc(to.Dc);
            if (rgn != IntPtr.Zero) using (var clip = Region.FromHrgn(rgn)) g.Clip = clip;
            g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; g.CompositingQuality = CompositingQuality.HighSpeed;
            float s = sc.S;
            if (!r.IsEmpty)
            {
                using var pen = new Pen(Accent, PenWidth(s));
                g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                Label(g, sc.SizeText, sc.SizeBox, s);
            }
            if (sc.Cross)
            {
                using var cross = new Pen(Color.FromArgb(150, 255, 255, 255), 1f);
                g.DrawLine(cross, 0, sc.Cur.Y, Area.Width, sc.Cur.Y); g.DrawLine(cross, sc.Cur.X, 0, sc.Cur.X, Area.Height);
                Loupe(g, sc);
            }
        }
        finally { W.SelectClipRgn(to.Dc, IntPtr.Zero); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (back == null) return;
        var l = Diff(shown, last);
        if (l.Count > 0) { var rgn = RegionOf(l); try { Compose(back, rgn, last); } finally { W.DeleteObject(rgn); } }
        shown = last;
        // 조각마다 따로 복사한다: 십자선처럼 길게 엇갈린 자리를 큰 사각형 하나로 복사하면 창 전체를 복사하는 만큼 느리다(실측 6.6ms → 1.5ms)
        var parts = update.Length > 0 ? update : new[] { e.ClipRectangle }; update = Array.Empty<Rectangle>(); var dc = e.Graphics.GetHdc();
        try { foreach (var c in parts) W.BitBlt(dc, c.X, c.Y, c.Width, c.Height, back.Dc, c.X, c.Y, W.SRCCOPY); } finally { e.Graphics.ReleaseHdc(dc); }
        if (ShownMs < 0)
        {
            ShownMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds; App.LastOverlayMs = ShownMs;
            Log.Info($"오버레이 표시 {ShownMs:F0}ms ({Area.Width}x{Area.Height}, {Mode})");
        }
    }
    /// <summary>시험용: 지금 상태를 처음부터 전부 그린 그림(부분 그리기와 견줄 기준)</summary>
    public Bitmap TestFull() { using var full = new Surface(Area.Size); Compose(full, IntPtr.Zero, last); return full.Cut(new Rectangle(Point.Empty, Area.Size)); }

    void Label(Graphics g, string text, Rectangle box, float s)
    {
        using var bg = new SolidBrush(Color.FromArgb(235, 0x1f, 0x1f, 0x1f));
        using var fg = new SolidBrush(Color.FromArgb(0xf2, 0xf2, 0xf2));
        g.FillRectangle(bg, box);
        g.DrawString(text, FontFor(s), fg, box.X + 5 * s, box.Y + 2 * s);
    }

    /// <summary>확대경: 마우스 둘레 15×15 픽셀을 8배로 보이고 좌표를 적는다</summary>
    void Loupe(Graphics g, in Scene sc)
    {
        int cell = LoupeCell(sc.S); var box = sc.Loupe;
        var src = new Rectangle(sc.Cur.X - LoupeN / 2, sc.Cur.Y - LoupeN / 2, LoupeN, LoupeN);
        using (var black = new SolidBrush(Color.Black)) g.FillRectangle(black, box);
        g.DrawImage(shot.Image, box, src, GraphicsUnit.Pixel);
        using var edge = new Pen(Color.FromArgb(0x67, 0x67, 0x67), 1f); g.DrawRectangle(edge, box.X - 1, box.Y - 1, box.Width + 1, box.Height + 1);
        using var mid = new Pen(Accent, 1f);
        int c = LoupeN / 2 * cell; g.DrawRectangle(mid, box.X + c, box.Y + c, cell - 1, cell - 1);
        Label(g, sc.PosText, sc.PosBox, sc.S);
    }
}

/// <summary>화면 한 장 크기의 32비트 그림 버퍼. GDI(빠른 복사)와 GDI+(선·글자)가 같은 메모리를 쓴다</summary>
sealed unsafe class Surface : IDisposable
{
    public IntPtr Dc { get; private set; }
    public Bitmap Image { get; private set; }
    public readonly Size Size; readonly IntPtr bits; IntPtr bmp, old;
    public Surface(Size size)
    {
        Size = size;
        var h = new W.BITMAPINFOHEADER { biSize = 40, biWidth = size.Width, biHeight = -size.Height, biPlanes = 1, biBitCount = 32 };
        Dc = W.CreateCompatibleDC(IntPtr.Zero);
        bmp = Dc == IntPtr.Zero ? IntPtr.Zero : W.CreateDIBSection(Dc, ref h, 0, out bits, IntPtr.Zero, 0);
        if (bmp == IntPtr.Zero) { Dispose(); throw new OutOfMemoryException($"화면 버퍼 {size.Width}×{size.Height}를 만들지 못함"); }
        old = W.SelectObject(Dc, bmp);
        Image = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppRgb, bits);
    }
    /// <summary>from을 검정 110/255로 덮은 밝기로 to에 쓴다</summary>
    public static void Dim(Surface from, Surface to)
    {
        W.GdiFlush();
        var lut = new byte[256]; for (int i = 0; i < 256; i++) lut[i] = (byte)((i * (255 - 110) + 127) / 255);
        int w = from.Size.Width; IntPtr a = from.bits, b = to.bits;
        Parallel.For(0, from.Size.Height, y =>
        {
            byte* s = (byte*)a + (long)y * w * 4, d = (byte*)b + (long)y * w * 4;
            fixed (byte* t = lut) for (int x = 0; x < w; x++, s += 4, d += 4) { d[0] = t[s[0]]; d[1] = t[s[1]]; d[2] = t[s[2]]; d[3] = 255; }
        });
    }
    /// <summary>r 자리를 새 그림으로 복사한다(버퍼를 치워도 남는 그림)</summary>
    public Bitmap Cut(Rectangle r)
    {
        W.GdiFlush();
        var o = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb); var d = o.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        for (int y = 0; y < r.Height; y++) Buffer.MemoryCopy((byte*)bits + ((long)(r.Y + y) * Size.Width + r.X) * 4, (byte*)d.Scan0 + (long)y * d.Stride, r.Width * 4L, r.Width * 4L);
        o.UnlockBits(d); return o;
    }
    public void Dispose()
    {
        Image?.Dispose(); Image = null;
        if (old != IntPtr.Zero) { W.SelectObject(Dc, old); old = IntPtr.Zero; }
        if (bmp != IntPtr.Zero) { W.DeleteObject(bmp); bmp = IntPtr.Zero; }
        if (Dc != IntPtr.Zero) { W.DeleteDC(Dc); Dc = IntPtr.Zero; }
    }
}

/// <summary>지연 캡처용 초읽기(작은 떠 있는 칸). 끝나면 계속, Esc·클릭으로 취소</summary>
class Countdown : Form
{
    int left; readonly Action done, cancel; readonly System.Windows.Forms.Timer t = new() { Interval = 1000 }; bool finished;
    public static void Run(int seconds, Action done, Action cancel) { var c = new Countdown(seconds, done, cancel); c.Show(); }
    Countdown(int seconds, Action done, Action cancel)
    {
        left = seconds; this.done = done; this.cancel = cancel;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(0x1f, 0x1f, 0x1f); DoubleBuffered = true;
        var wa = App.TargetScreen().WorkingArea; int dpi = W.DpiAt(wa.Location + new Size(10, 10)); int sz = Coords.Scale(72, dpi);
        Bounds = new Rectangle(wa.Right - sz - Coords.Scale(16, dpi), wa.Bottom - sz - Coords.Scale(16, dpi), sz, sz);
        t.Tick += (s, e) => { if (--left <= 0) End(true); else Invalidate(); };
        Shown += (s, e) => t.Start();
        Click += (s, e) => End(false);
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE; return p; } }
    void End(bool ok)
    {
        if (finished) return; finished = true; t.Stop(); Hide();
        // 초읽기 칸이 화면에서 사라진 뒤에 찍는다
        var after = new System.Windows.Forms.Timer { Interval = 120 };
        after.Tick += (s, e) => { after.Stop(); after.Dispose(); Close(); if (ok) done(); else cancel(); };
        after.Start();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var f = Ui.Font(Height * 0.42f);
        using var b = new SolidBrush(Color.FromArgb(0xf2, 0xf2, 0xf2));
        using var edge = new Pen(Color.FromArgb(0x2b, 0x2b, 0x2b));
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        e.Graphics.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        e.Graphics.DrawString(left.ToString(), f, b, ClientRectangle, sf);
    }
}
