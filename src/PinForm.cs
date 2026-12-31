using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace CapStudio;

/// <summary>CUI 다크 색(트레이 쪽 작은 창은 WebView2 없이 직접 그린다)</summary>
static class Ui
{
    public static readonly Color Page = Color.FromArgb(0x12, 0x12, 0x12), Surface = Color.FromArgb(0x18, 0x18, 0x18), Raised = Color.FromArgb(0x1f, 0x1f, 0x1f);
    public static readonly Color Fg = Color.FromArgb(0xf2, 0xf2, 0xf2), Fg2 = Color.FromArgb(0xb4, 0xb4, 0xb4), Border = Color.FromArgb(0x2b, 0x2b, 0x2b), Edge = Color.FromArgb(0x67, 0x67, 0x67);
    // 단추 위계(2026-12-21 항목 466): 보조는 옅은 바탕 + 얇은 선, 주요는 흰 바탕·진한 글자, 위험은 붉은 글자·옅은 붉은 선(화면 editor-cui.css·cui.css와 같은 값을 Raised 위에 미리 섞음)
    public static readonly Color Btn = Color.FromArgb(0x28, 0x28, 0x28), BtnHover = Color.FromArgb(0x31, 0x31, 0x31), BtnPress = Color.FromArgb(0x38, 0x38, 0x38), BtnBorder = Color.FromArgb(0x3a, 0x3a, 0x3a);
    public static readonly Color DisBg = Color.FromArgb(0x23, 0x23, 0x23), DisFg = Color.FromArgb(0x5c, 0x5c, 0x5c), DisBorder = Color.FromArgb(0x2a, 0x2a, 0x2a);
    public static readonly Color DangerFg = Color.FromArgb(0xf4, 0xa2, 0x9e), DangerBorder = Color.FromArgb(0x6b, 0x3d, 0x3b), DangerHover = Color.FromArgb(0x38, 0x29, 0x28), DangerPress = Color.FromArgb(0x48, 0x2e, 0x2d);
    public static readonly Color Bad = Color.FromArgb(0xf2, 0x71, 0x6c), Info = Color.FromArgb(0x7c, 0xc4, 0xf0);
    public static readonly Color Primary = Color.FromArgb(0xf4, 0xf4, 0xf5), PrimaryFg = Color.FromArgb(0x09, 0x09, 0x0b), PrimaryHover = Color.FromArgb(0xff, 0xff, 0xff), PrimaryPress = Color.FromArgb(0xd4, 0xd4, 0xd8);
    /// <summary>화면(WebView2)과 같은 글꼴: 앱에 실은 ui/fonts의 Pretendard(이 프로세스에만 등록). 파일이 없으면 Windows 기본(Segoe UI + 맑은 고딕 연결)</summary>
    static readonly System.Drawing.Text.PrivateFontCollection fonts = new();
    static readonly FontFamily regular, medium;
    public static readonly string FontName;
    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int AddFontResourceEx(string name, uint fl, IntPtr res);
    static Ui()
    {
        try
        {
            var dir = Path.Combine(Store.UiDir ?? Path.Combine(AppContext.BaseDirectory, "ui"), "fonts");
            foreach (var w in new[] { "Regular", "Medium" })
            {
                var f = Path.Combine(dir, $"Pretendard-{w}.ttf"); if (!File.Exists(f)) continue;
                fonts.AddFontFile(f);           // GDI+ (FontFamily 얻기)
                AddFontResourceEx(f, 0x10, IntPtr.Zero); // GDI (버튼·메뉴 글자는 GDI로 그림), FR_PRIVATE = 이 프로세스에만
            }
            regular = fonts.Families.FirstOrDefault(f => f.Name == "Pretendard");
            medium = fonts.Families.FirstOrDefault(f => f.Name == "Pretendard Medium") ?? regular;
        }
        catch (Exception ex) { Log.Error("글꼴 불러오기", ex); }
        FontName = regular?.Name ?? "Segoe UI";
    }
    public static Font Font(float px, bool strong = false) => (strong ? medium : regular) is { } fam ? new(fam, px, FontStyle.Regular, GraphicsUnit.Pixel) : new(FontName, px, FontStyle.Regular, GraphicsUnit.Pixel);
    /// <summary>앱 내장 폰트(Pretendard)에서 이름으로 FontFamily를 찾는다. 없으면 null</summary>
    public static FontFamily FindFontFamily(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return regular;
        foreach (var f in fonts.Families) if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
        return null;
    }
    public static Button Button(string text, int dpi, Action click, bool primary = false, bool danger = false)
    {
        int padX = Coords.Scale(primary ? 12 : 6, dpi);
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = primary ? Primary : danger ? Raised : Btn, ForeColor = primary ? PrimaryFg : danger ? DangerFg : Fg, Font = Font(Coords.Scale(13, dpi), strong: true), Height = Coords.Scale(30, dpi), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(padX, 0, padX, 0), Margin = new Padding(0, 0, Coords.Scale(6, dpi), 0), TabStop = false, UseVisualStyleBackColor = false, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 1; b.FlatAppearance.BorderColor = primary ? Primary : danger ? DangerBorder : BtnBorder;
        b.FlatAppearance.MouseOverBackColor = primary ? PrimaryHover : danger ? DangerHover : BtnHover; b.FlatAppearance.MouseDownBackColor = primary ? PrimaryPress : danger ? DangerPress : BtnPress;
        // 꺼짐: Flat 단추는 꺼져도 BackColor를 그대로 칠하므로 바탕·선·글자를 꺼짐 색으로 바꾸고 켜지면 되돌린다
        Color bg = b.BackColor, fg = b.ForeColor, line = b.FlatAppearance.BorderColor;
        b.EnabledChanged += (s, e) => { b.BackColor = b.Enabled ? bg : DisBg; b.ForeColor = b.Enabled ? fg : DisFg; b.FlatAppearance.BorderColor = b.Enabled ? line : DisBorder; };
        b.Click += (s, e) => { try { click(); } catch (Exception ex) { Log.Error("버튼 " + text, ex); Toast.Say(ex.Message); } };
        return b;
    }
    /// <summary>오른쪽 클릭 메뉴(트레이·핀)를 CUI 다크로</summary>
    public static ContextMenuStrip Menu()
    {
        var m = new ContextMenuStrip { Renderer = new MenuRenderer(), BackColor = Raised, ForeColor = Fg, ShowImageMargin = false, Font = regular != null ? new Font(regular, 9f) : new Font(FontName, 9f) };
        m.ItemAdded += (s, e) => e.Item.ForeColor = Fg;
        return m;
    }
    sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Raised;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => BtnHover;
        public override Color MenuItemSelectedGradientBegin => BtnHover;
        public override Color MenuItemSelectedGradientEnd => BtnHover;
        public override Color MenuItemPressedGradientBegin => BtnPress;
        public override Color MenuItemPressedGradientEnd => BtnPress;
        public override Color ImageMarginGradientBegin => Raised;
        public override Color ImageMarginGradientMiddle => Raised;
        public override Color ImageMarginGradientEnd => Raised;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
    }
    sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Fg : Color.FromArgb(0x8c, 0x8c, 0x8c); base.OnRenderItemText(e); }
    }
}

/// <summary>항상 위 핀 고정 창. 휠 = 확대·축소, Ctrl+휠 = 투명도, 끌기 = 이동, 더블클릭 = 편집 창, Ctrl+C = 복사, Esc = 닫기</summary>
class PinForm : Form
{
    public static readonly List<PinForm> Open = new();
    readonly Bitmap image; public double Zoom = 1; Point grab; bool moving;
    public PinForm(Bitmap bmp, Rectangle? at)
    {
        image = bmp;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = Ui.Page; DoubleBuffered = true; KeyPreview = true; Cursor = Cursors.SizeAll;
        var scr = App.TargetScreen().WorkingArea;
        var size = new Size(image.Width + 2, image.Height + 2);
        // 화면보다 크면 처음부터 줄여 보인다
        if (size.Width > scr.Width * 0.9 || size.Height > scr.Height * 0.9) { Zoom = Math.Min(scr.Width * 0.9 / image.Width, scr.Height * 0.9 / image.Height); size = Sized(); }
        var loc = at is { } r && Program.Monitor == 0 ? new Point(r.X - 1, r.Y - 1) : new Point(scr.X + (scr.Width - size.Width) / 2, scr.Y + (scr.Height - size.Height) / 2);
        Bounds = new Rectangle(loc, size);
        var menu = Ui.Menu();
        void Add(string t, Action a) { var it = new ToolStripMenuItem(t); it.Click += (s, e) => a(); menu.Items.Add(it); }
        Add("복사", Copy); Add("저장", Save); Add("편집", Annotate); Add("원래 크기", () => SetZoom(1, Center())); Add("닫기", Close);
        ContextMenuStrip = menu;
        Open.Add(this);
        FormClosed += (s, e) => { Open.Remove(this); image.Dispose(); };
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW; return p; } }
    Size Sized() => new(Math.Max(24, (int)Math.Round(image.Width * Zoom)) + 2, Math.Max(24, (int)Math.Round(image.Height * Zoom)) + 2);
    Point Center() => new(Width / 2, Height / 2);

    public void SetZoom(double z, Point anchor)
    {
        z = Math.Clamp(z, 0.2, 5);
        if ((Math.Abs(z - 1) < Math.Abs(Zoom - 1) || (Zoom - 1) * (z - 1) < 0) && Math.Abs(z - 1) <= 0.025) z = 1;
        double fx = anchor.X / (double)Width, fy = anchor.Y / (double)Height;
        var screenAnchor = new Point(Left + anchor.X, Top + anchor.Y);
        Zoom = z; var s = Sized();
        Bounds = new Rectangle(screenAnchor.X - (int)(s.Width * fx), screenAnchor.Y - (int)(s.Height * fy), s.Width, s.Height);
        Invalidate();
    }
    public void SetOpacity(double o) => Opacity = Math.Clamp(o, 0.2, 1);
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int step = Math.Sign(e.Delta);
        if ((ModifierKeys & Keys.Control) != 0) SetOpacity(Opacity + step * 0.1);
        else SetZoom(Zoom * (step > 0 ? 1.1 : 1 / 1.1), e.Location);
    }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { moving = true; grab = e.Location; Activate(); } }
    protected override void OnMouseMove(MouseEventArgs e) { if (moving) Location = new Point(Left + e.X - grab.X, Top + e.Y - grab.Y); }
    protected override void OnMouseUp(MouseEventArgs e) { moving = false; }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Annotate(); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        else if (e.Control && e.KeyCode == Keys.C) Copy();
        else if (e.Control && e.KeyCode == Keys.S) Save();
    }
    public void Copy() { Clip.SetImage(image, Imaging.ToPng(image)); Toast.Say("복사됨"); } // 편집에서 비운 투명한 자리가 핀을 거쳐도 남게 PNG도 넣는다
    public void Save()
    {
        var output = Store.UniquePath(Store.CaptureFolder(), $"캡처_{Store.Stamp()}.png");
        Imaging.SavePng(image, output); Store.AddRecent("capture", output); Toast.Saved("저장됨", output);
    }
    public void Annotate() { var p = Store.AddHistory(image); App.OpenWindow("annotate", p); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.InterpolationMode = Math.Abs(Zoom - 1) < 1e-6 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, new Rectangle(1, 1, Width - 2, Height - 2));
        using var pen = new Pen(Ui.Edge); g.PixelOffsetMode = PixelOffsetMode.Default; g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>오른쪽 아래 미니 팝업. 포커스를 가져가지 않고 몇 초 뒤 사라진다(마우스를 올리면 머문다)</summary>
class Toast : Form
{
    static Toast current;
    public static string LastTitle = "";      // 시험용
    public static int ShownCount;                  // 시험용: 띄운 횟수
    readonly System.Windows.Forms.Timer life = new();
    readonly Bitmap thumb; readonly string title, sub; readonly int dpi;
    readonly FlowLayoutPanel buttons;
    int Dp(int v) => Coords.Scale(v, dpi);

    Toast(string title, string sub, Bitmap thumb, int ms)
    {
        this.title = title; this.sub = sub; this.thumb = thumb;
        var wa = App.TargetScreen().WorkingArea; dpi = W.DpiAt(new Point(wa.X + wa.Width / 2, wa.Y + wa.Height / 2));
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = Ui.Raised; DoubleBuffered = true;
        buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Ui.Raised, Margin = Padding.Empty, Padding = Padding.Empty };
        Controls.Add(buttons);
        life.Interval = ms; life.Tick += (s, e) => { if (Bounds.Contains(Cursor.Position)) return; Close(); };
        FormClosed += (s, e) => { life.Dispose(); thumb?.Dispose(); if (current == this) current = null; };
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE; return p; } }

    // 알림이 떠 있는 동안(6초) 다시 캡처·녹화하면 알림이 그림에 찍히므로 녹화 바처럼 화면 캡처에서 뺀다
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); CaptureExclude.Apply(Handle); }
    /// <summary>시험용: 지금 떠 있는 알림 창</summary>
    public static Form Current => current;

    void Add(string text, Action click, bool primary = false) => buttons.Controls.Add(Ui.Button(text, dpi, click, primary));
    void Place()
    {
        var wa = App.TargetScreen().WorkingArea;
        int pad = Dp(12), thumbW = thumb != null ? Dp(112) : 0, thumbH = Dp(70);
        using var f = Ui.Font(Dp(13));
        int textW; using (var g = CreateGraphics()) textW = (int)Math.Ceiling(Math.Max(g.MeasureString(title, f).Width, sub == null ? 0 : g.MeasureString(sub, f).Width));
        buttons.PerformLayout();
        int contentW = Math.Max(Math.Min(textW, Dp(300)), buttons.PreferredSize.Width);
        int w = pad + (thumb != null ? thumbW + pad : 0) + contentW + pad;
        int textH = Dp(sub == null ? 22 : 42);
        int h = pad + Math.Max(thumb != null ? thumbH : 0, textH + (buttons.Controls.Count > 0 ? Dp(8) + Dp(30) : 0)) + pad;
        Bounds = new Rectangle(wa.Right - w - Dp(16), wa.Bottom - h - Dp(16), w, h);
        buttons.Location = new Point(pad + (thumb != null ? thumbW + pad : 0), h - pad - Dp(30));
    }
    void Go()
    {
        current?.Close(); current = this;
        Place(); LastTitle = title; ShownCount++;
        Show(); life.Start();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; int pad = Dp(12), thumbW = Dp(112), thumbH = Dp(70);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var edge = new Pen(Ui.Border); g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        int x = pad;
        if (thumb != null)
        {
            var box = new Rectangle(pad, pad, thumbW, thumbH);
            using (var b = new SolidBrush(Ui.Page)) g.FillRectangle(b, box);
            double k = Math.Min(box.Width / (double)thumb.Width, box.Height / (double)thumb.Height);
            int tw = Math.Max(1, (int)(thumb.Width * k)), th = Math.Max(1, (int)(thumb.Height * k));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(thumb, new Rectangle(box.X + (box.Width - tw) / 2, box.Y + (box.Height - th) / 2, tw, th));
            g.DrawRectangle(edge, box);
            x = pad + thumbW + pad;
        }
        using var f = Ui.Font(Dp(13)); using var fg = new SolidBrush(Ui.Fg); using var fg2 = new SolidBrush(Ui.Fg2);
        var fmt = new StringFormat { Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(title, f, fg, new RectangleF(x, pad, Width - x - pad, Dp(20)), fmt);
        if (sub != null) g.DrawString(sub, f, fg2, new RectangleF(x, pad + Dp(20), Width - x - pad, Dp(20)), fmt);
    }

    /// <summary>캡처 직후 팝업: 편집(강조) · 핀 고정 · 저장 · 폴더. bmp는 팝업이 맡아 닫힐 때 치운다</summary>
    public static void ForCapture(Bitmap bmp, Rectangle rect, string historyFile, string savedFile)
    {
        var t = new Toast(savedFile == null ? "복사됨" : "저장·복사됨", savedFile == null ? $"{bmp.Width} × {bmp.Height}" : Path.GetFileName(savedFile), bmp, 6000);
        string saved = savedFile;
        t.Add("편집", () => { App.OpenWindow("annotate", saved ?? historyFile); t.Close(); }, primary: true);
        t.Add("핀 고정", () => { App.Pin(new Bitmap(bmp), rect); t.Close(); });
        if (savedFile == null) t.Add("저장", () =>
        {
            saved = Store.UniquePath(Store.CaptureFolder(), $"캡처_{Store.Stamp()}.png");
            Imaging.SavePng(bmp, saved); Store.AddRecent("capture", saved);
            Saved("저장됨", saved);
        });
        t.Add("폴더", () => { OpenFolder(saved ?? Store.CaptureFolder()); t.Close(); });
        t.Go();
    }
    /// <summary>파일 저장 알림: 열기 · 파일 복사 · 폴더</summary>
    public static void Saved(string savedTitle, string path)
    {
        var t = new Toast(savedTitle, Path.GetFileName(path), null, 6000);
        t.Add("열기", () => { if (!Program.TestMode) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); t.Close(); });
        t.Add("파일 복사", () => { Clip.SetFile(path); Say("파일 복사됨"); });
        t.Add("폴더", () => { OpenFolder(path); t.Close(); });
        t.Go();
    }
    public static void Say(string message)
    {
        if (App.Tray == null) return;
        if (App.Tray.Ui.InvokeRequired) { App.Tray.Ui.BeginInvoke(() => Say(message)); return; }
        new Toast(message, null, null, 3200).Go();
    }
    static void OpenFolder(string path)
    {
        if (System.IO.File.Exists(path) || Directory.Exists(path)) Explorer.Show(path);
    }
    /// <summary>시험용: 지금 떠 있는 팝업의 버튼을 이름으로 누른다</summary>
    public static bool ClickButton(string text)
    {
        var b = current?.buttons.Controls.OfType<Button>().FirstOrDefault(x => x.Text == text);
        if (b == null) return false; b.PerformClick(); return true;
    }
    /// <summary>시험용: 강조(흰 바탕) 버튼 이름</summary>
    public static string[] PrimaryNames() => current?.buttons.Controls.OfType<Button>().Where(b => b.BackColor == Ui.Primary && b.ForeColor == Ui.PrimaryFg).Select(b => b.Text).ToArray() ?? Array.Empty<string>();
    public static string[] ButtonNames() => current?.buttons.Controls.OfType<Button>().Select(b => b.Text).ToArray() ?? Array.Empty<string>();
    public static void CloseCurrent() => current?.Close();
}
