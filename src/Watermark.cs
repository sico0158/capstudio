using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace CapStudio;

/// <summary>GIF 녹화 로고 이미지·글자 워터마크 설정(settings.json gifWatermark)</summary>
class WatermarkSettings
{
    public bool logoEnabled { get; set; }
    public string logoPath { get; set; } = "";
    public int logoScale { get; set; } = 100;
    public int logoAlpha { get; set; } = 255;
    public int logoAnchor { get; set; } = 0;       // 0~8: 좌상(0)·상중(1)·우상(2)·좌중(3)·중앙(4)·우중(5)·좌하(6)·하중(7)·우하(8)
    public int logoMarginX { get; set; } = 10;
    public int logoMarginY { get; set; } = 10;

    public bool textEnabled { get; set; }
    public string text { get; set; } = "";
    public string textColor { get; set; } = "#E53935";
    public string fontFamily { get; set; } = "Pretendard";
    public int fontSize { get; set; } = 14;
    public bool fontBold { get; set; } = true;
    public bool fontItalic { get; set; }
    public string outlineColor { get; set; } = "#4A0E0E";
    public int outlineWidth { get; set; } = 2;
    public int textAlpha { get; set; } = 255;
    public int textAnchor { get; set; } = 0;
    public int textMarginX { get; set; } = 10;
    public int textMarginY { get; set; } = 10;
    public int textAngle { get; set; } = 0;

    public void Normalize()
    {
        logoPath = (logoPath ?? "").Trim();
        logoScale = Math.Clamp(logoScale, 10, 400);
        logoAlpha = Math.Clamp(logoAlpha, 0, 255);
        logoAnchor = Math.Clamp(logoAnchor, 0, 8);
        logoMarginX = Math.Clamp(logoMarginX, 0, 2000);
        logoMarginY = Math.Clamp(logoMarginY, 0, 2000);

        text = text ?? "";
        if (text.Length > 200) text = text[..200];
        textColor = NormalizeHex(textColor, "#E53935");
        fontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Pretendard" : fontFamily.Trim();
        fontSize = Math.Clamp(fontSize, 6, 200);
        outlineColor = NormalizeHex(outlineColor, "#4A0E0E");
        outlineWidth = Math.Clamp(outlineWidth, 0, 20);
        textAlpha = Math.Clamp(textAlpha, 0, 255);
        textAnchor = Math.Clamp(textAnchor, 0, 8);
        textMarginX = Math.Clamp(textMarginX, 0, 2000);
        textMarginY = Math.Clamp(textMarginY, 0, 2000);
        textAngle = Math.Clamp(textAngle, -180, 180);
    }

    public bool HasActiveContent() =>
        (logoEnabled && !string.IsNullOrWhiteSpace(logoPath)) ||
        (textEnabled && !string.IsNullOrWhiteSpace(text));

    public WatermarkSettings Clone() => new()
    {
        logoEnabled = logoEnabled, logoPath = logoPath, logoScale = logoScale, logoAlpha = logoAlpha,
        logoAnchor = logoAnchor, logoMarginX = logoMarginX, logoMarginY = logoMarginY,
        textEnabled = textEnabled, text = text, textColor = textColor, fontFamily = fontFamily,
        fontSize = fontSize, fontBold = fontBold, fontItalic = fontItalic, outlineColor = outlineColor,
        outlineWidth = outlineWidth, textAlpha = textAlpha, textAnchor = textAnchor,
        textMarginX = textMarginX, textMarginY = textMarginY, textAngle = textAngle,
    };

    public JsonObject ToJson() => new()
    {
        ["logoEnabled"] = logoEnabled, ["logoPath"] = logoPath, ["logoScale"] = logoScale, ["logoAlpha"] = logoAlpha,
        ["logoAnchor"] = logoAnchor, ["logoMarginX"] = logoMarginX, ["logoMarginY"] = logoMarginY,
        ["textEnabled"] = textEnabled, ["text"] = text, ["textColor"] = textColor, ["fontFamily"] = fontFamily,
        ["fontSize"] = fontSize, ["fontBold"] = fontBold, ["fontItalic"] = fontItalic, ["outlineColor"] = outlineColor,
        ["outlineWidth"] = outlineWidth, ["textAlpha"] = textAlpha, ["textAnchor"] = textAnchor,
        ["textMarginX"] = textMarginX, ["textMarginY"] = textMarginY, ["textAngle"] = textAngle,
    };

    public static WatermarkSettings FromJson(JsonNode n, WatermarkSettings fallback = null)
    {
        var w = fallback?.Clone() ?? new WatermarkSettings();
        if (n is not JsonObject o) { w.Normalize(); return w; }
        bool B(string k, bool cur) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : cur;
        int I(string k, int cur) => o[k] is JsonValue v && v.TryGetValue<double>(out var d) ? (int)Math.Round(d) : cur;
        string S(string k, string cur) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : cur;

        w.logoEnabled = B("logoEnabled", w.logoEnabled);
        w.logoPath = S("logoPath", w.logoPath);
        w.logoScale = I("logoScale", w.logoScale);
        w.logoAlpha = I("logoAlpha", w.logoAlpha);
        w.logoAnchor = I("logoAnchor", w.logoAnchor);
        w.logoMarginX = I("logoMarginX", w.logoMarginX);
        w.logoMarginY = I("logoMarginY", w.logoMarginY);

        w.textEnabled = B("textEnabled", w.textEnabled);
        w.text = S("text", w.text);
        w.textColor = S("textColor", w.textColor);
        w.fontFamily = S("fontFamily", w.fontFamily);
        w.fontSize = I("fontSize", w.fontSize);
        w.fontBold = B("fontBold", w.fontBold);
        w.fontItalic = B("fontItalic", w.fontItalic);
        w.outlineColor = S("outlineColor", w.outlineColor);
        w.outlineWidth = I("outlineWidth", w.outlineWidth);
        w.textAlpha = I("textAlpha", w.textAlpha);
        w.textAnchor = I("textAnchor", w.textAnchor);
        w.textMarginX = I("textMarginX", w.textMarginX);
        w.textMarginY = I("textMarginY", w.textMarginY);
        w.textAngle = I("textAngle", w.textAngle);
        w.Normalize();
        return w;
    }

    public static string NormalizeHex(string hex, string def)
    {
        if (string.IsNullOrWhiteSpace(hex)) return def;
        var s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length == 4) s = $"#{s[1]}{s[1]}{s[2]}{s[2]}{s[3]}{s[3]}";
        if (s.Length != 7) return def;
        for (int i = 1; i < 7; i++)
        {
            char c = s[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return def;
        }
        return s.ToUpperInvariant();
    }
}

/// <summary>사전 래스터화 워터마크 레이어 캐시. 녹화 프레임마다 GraphicsPath·폰트를 다시 그리지 않고
/// 불투명 픽셀이 있는 최소 사각형만 Win32 AlphaBlend로 합성해 4K 30fps에서도 프레임당 1ms 이내를 유지한다</summary>
sealed class WatermarkLayer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("msimg32.dll", EntryPoint = "AlphaBlend")]
    static extern bool GdiAlphaBlend(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, int sw, int sh, BLENDFUNCTION bf);

    static readonly BLENDFUNCTION BlendOver = new() { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };

    public readonly Rectangle DirtyBounds;
    public bool HasPixels => DirtyBounds.Width > 0 && DirtyBounds.Height > 0;
    IntPtr dc, dib, old;
    bool disposed;

    internal unsafe WatermarkLayer(Bitmap premul)
    {
        var bounds = FindNonEmptyBounds(premul);
        DirtyBounds = bounds;
        if (!HasPixels) return;

        IntPtr screen = W.GetDC(IntPtr.Zero);
        try
        {
            dc = W.CreateCompatibleDC(screen);
            var bi = new W.BITMAPINFOHEADER { biSize = 40, biWidth = bounds.Width, biHeight = -bounds.Height, biPlanes = 1, biBitCount = 32 };
            dib = W.CreateDIBSection(screen, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            old = W.SelectObject(dc, dib);
            var data = premul.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = bounds.Width * 4;
                for (int y = 0; y < bounds.Height; y++)
                    Buffer.MemoryCopy((void*)(data.Scan0 + y * data.Stride), (void*)(bits + y * rowBytes), rowBytes, rowBytes);
            }
            finally { premul.UnlockBits(data); }
        }
        finally { W.ReleaseDC(IntPtr.Zero, screen); }
    }

    static unsafe Rectangle FindNonEmptyBounds(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (int y = 0; y < h; y++)
            {
                uint* row = (uint*)(data.Scan0 + y * data.Stride);
                for (int x = 0; x < w; x++)
                {
                    if ((row[x] & 0xFF000000u) != 0)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
        }
        finally { bmp.UnlockBits(data); }
        return maxX < minX ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    /// <summary>대상 메모리 DC의 녹화 프레임 위에 캐시된 워터마크를 합성한다</summary>
    public void Draw(IntPtr dstDc)
    {
        if (disposed || !HasPixels || dc == IntPtr.Zero) return;
        GdiAlphaBlend(dstDc, DirtyBounds.X, DirtyBounds.Y, DirtyBounds.Width, DirtyBounds.Height,
            dc, 0, 0, DirtyBounds.Width, DirtyBounds.Height, BlendOver);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (dc != IntPtr.Zero)
        {
            if (old != IntPtr.Zero) W.SelectObject(dc, old);
            if (dib != IntPtr.Zero) W.DeleteObject(dib);
            W.DeleteDC(dc);
            dc = dib = old = IntPtr.Zero;
        }
    }
}

/// <summary>GDI+ 공용 워터마크 렌더러. 미리보기 창과 실제 녹화 루프가 완전히 같은 코드로 픽셀 일치 합성한다</summary>
static class WatermarkRenderer
{
    public static (int x, int y) AnchorPos(int anchor, int canvasW, int canvasH, int objW, int objH, int mx, int my)
    {
        anchor = Math.Clamp(anchor, 0, 8);
        int col = anchor % 3, row = anchor / 3;
        int x = col == 0 ? mx : col == 1 ? (canvasW - objW) / 2 : canvasW - objW - mx;
        int y = row == 0 ? my : row == 1 ? (canvasH - objH) / 2 : canvasH - objH - my;
        return (x, y);
    }

    public static Color ParseHex(string hex, Color fallback)
    {
        var norm = WatermarkSettings.NormalizeHex(hex, null);
        if (norm == null) return fallback;
        int r = int.Parse(norm.Substring(1, 2), NumberStyles.HexNumber);
        int g = int.Parse(norm.Substring(3, 2), NumberStyles.HexNumber);
        int b = int.Parse(norm.Substring(5, 2), NumberStyles.HexNumber);
        return Color.FromArgb(255, r, g, b);
    }

    /// <summary>로고 이미지를 파일 잠금 없이 읽는다. WebP 등 GDI+가 못 읽는 형식은 FFmpeg로 1프레임 디코딩 폴백</summary>
    static Bitmap LoadLogo(string path, out bool missing)
    {
        missing = false;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { missing = true; return null; }
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms);
            var copy = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(copy);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(img, 0, 0, img.Width, img.Height);
            return copy;
        }
        catch
        {
            // WebP 등 GDI+ 미지원 형식은 FFmpeg로 PNG 변환 시도
            var ff = FfmpegService.Find();
            if (ff != null)
            {
                try
                {
                    var psi = new ProcessStartInfo(ff) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = false };
                    foreach (var a in new[] { "-hide_banner", "-loglevel", "quiet", "-i", path, "-frames:v", "1", "-f", "image2pipe", "-vcodec", "png", "pipe:1" }) psi.ArgumentList.Add(a);
                    using var p = Process.Start(psi);
                    using var ms = new MemoryStream();
                    var copyTask = p.StandardOutput.BaseStream.CopyToAsync(ms);
                    if (!p.WaitForExit(5000))
                    {
                        try { p.Kill(true); } catch { }
                        missing = true;
                        return null;
                    }
                    copyTask.Wait(1000);
                    if (p.ExitCode == 0 && ms.Length > 8)
                    {
                        ms.Position = 0;
                        using var img = Image.FromStream(ms);
                        var copy = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
                        using var g = Graphics.FromImage(copy);
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImage(img, 0, 0, img.Width, img.Height);
                        return copy;
                    }
                }
                catch { }
            }
            missing = true;
            return null;
        }
    }

    static FontFamily ResolveFamily(string name, out bool ownsFamily)
    {
        ownsFamily = false;
        if (Ui.FindFontFamily(name) is { } embedded) return embedded;
        try { ownsFamily = true; return new FontFamily(name); }
        catch
        {
            ownsFamily = false;
            if (Ui.FindFontFamily(Ui.FontName) is { } def) return def;
            return FontFamily.GenericSansSerif;
        }
    }

    /// <summary>지정 크기 캔버스 위에 로고·글자 워터마크를 32bpp premultiplied ARGB 비트맵으로 렌더링한다</summary>
    public static Bitmap RenderLayer(Size size, WatermarkSettings rawCfg, out bool logoMissing)
    {
        logoMissing = false;
        int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        if (rawCfg == null) return bmp;
        var cfg = rawCfg.Clone();
        cfg.Normalize();

        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        // 1) 로고 이미지
        if (cfg.logoEnabled && !string.IsNullOrWhiteSpace(cfg.logoPath) && cfg.logoAlpha > 0)
        {
            using var logo = LoadLogo(cfg.logoPath, out logoMissing);
            if (logo != null)
            {
                int lw = Math.Max(1, (int)Math.Round(logo.Width * cfg.logoScale / 100.0));
                int lh = Math.Max(1, (int)Math.Round(logo.Height * cfg.logoScale / 100.0));
                var (lx, ly) = AnchorPos(cfg.logoAnchor, w, h, lw, lh, cfg.logoMarginX, cfg.logoMarginY);
                if (cfg.logoAlpha >= 255)
                {
                    g.DrawImage(logo, new Rectangle(lx, ly, lw, lh));
                }
                else
                {
                    using var ia = new ImageAttributes();
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = cfg.logoAlpha / 255f }, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    g.DrawImage(logo, new Rectangle(lx, ly, lw, lh), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        // 2) 글자 워터마크 (외곽선+채움을 불투명 임시 비트맵에 그린 뒤 회전·투명도를 적용해 겹침 경계 흔적을 없앤다)
        if (cfg.textEnabled && !string.IsNullOrWhiteSpace(cfg.text) && cfg.textAlpha > 0)
        {
            var fam = ResolveFamily(cfg.fontFamily, out bool ownsFam);
            try
            {
                var style = (cfg.fontBold ? FontStyle.Bold : FontStyle.Regular) | (cfg.fontItalic ? FontStyle.Italic : FontStyle.Regular);
                if (!fam.IsStyleAvailable(style))
                {
                    if (cfg.fontBold && fam.IsStyleAvailable(FontStyle.Bold)) style = FontStyle.Bold;
                    else if (cfg.fontItalic && fam.IsStyleAvailable(FontStyle.Italic)) style = FontStyle.Italic;
                    else if (fam.IsStyleAvailable(FontStyle.Regular)) style = FontStyle.Regular;
                }
                float emSize = cfg.fontSize * 96f / 72f;
                using var path = new GraphicsPath();
                using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces };
                path.AddString(cfg.text, fam, (int)style, emSize, PointF.Empty, sf);
                var bounds = path.GetBounds();
                if (bounds.Width > 0.1f && bounds.Height > 0.1f)
                {
                    float pad = cfg.outlineWidth + 2f;
                    int bw = Math.Max(1, (int)Math.Ceiling(bounds.Width + pad * 2));
                    int bh = Math.Max(1, (int)Math.Ceiling(bounds.Height + pad * 2));
                    using var tBmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                    using (var tg = Graphics.FromImage(tBmp))
                    {
                        tg.Clear(Color.Transparent);
                        tg.SmoothingMode = SmoothingMode.AntiAlias;
                        tg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        tg.CompositingQuality = CompositingQuality.HighQuality;
                        using var shift = new Matrix();
                        shift.Translate(-bounds.X + pad, -bounds.Y + pad);
                        path.Transform(shift);
                        if (cfg.outlineWidth > 0)
                        {
                            using var pen = new Pen(ParseHex(cfg.outlineColor, Color.FromArgb(0x4A, 0x0E, 0x0E)), cfg.outlineWidth * 2f)
                            {
                                LineJoin = LineJoin.Round,
                                StartCap = LineCap.Round,
                                EndCap = LineCap.Round,
                            };
                            tg.DrawPath(pen, path);
                        }
                        using var brush = new SolidBrush(ParseHex(cfg.textColor, Color.FromArgb(0xE5, 0x39, 0x35)));
                        tg.FillPath(brush, path);
                    }

                    var (tx, ty) = AnchorPos(cfg.textAnchor, w, h, bw, bh, cfg.textMarginX, cfg.textMarginY);
                    var state = g.Save();
                    try
                    {
                        if (cfg.textAngle != 0)
                        {
                            float cx = tx + bw / 2f, cy = ty + bh / 2f;
                            using var rot = new Matrix();
                            rot.RotateAt(cfg.textAngle, new PointF(cx, cy));
                            g.Transform = rot;
                        }
                        if (cfg.textAlpha >= 255)
                        {
                            g.DrawImageUnscaled(tBmp, tx, ty);
                        }
                        else
                        {
                            using var ia = new ImageAttributes();
                            ia.SetColorMatrix(new ColorMatrix { Matrix33 = cfg.textAlpha / 255f }, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(tBmp, new Rectangle(tx, ty, bw, bh), 0, 0, bw, bh, GraphicsUnit.Pixel, ia);
                        }
                    }
                    finally { g.Restore(state); }
                }
            }
            finally { if (ownsFam) fam.Dispose(); }
        }
        return bmp;
    }

    /// <summary>녹화 루프용 캐시 레이어를 생성한다. 표시할 내용이 없으면 null</summary>
    public static WatermarkLayer CreateLayer(Size size, WatermarkSettings cfg, out bool logoMissing)
    {
        logoMissing = false;
        if (cfg == null || !cfg.HasActiveContent()) return null;
        using var bmp = RenderLayer(size, cfg, out logoMissing);
        var layer = new WatermarkLayer(bmp);
        if (!layer.HasPixels) { layer.Dispose(); return null; }
        return layer;
    }

    /// <summary>로고 설정 창 미리보기용 투명 PNG 바이트를 생성한다</summary>
    public static (byte[] png, bool logoMissing, double renderMs) RenderPreviewPng(Size size, WatermarkSettings cfg)
    {
        var sw = Stopwatch.StartNew();
        using var bmp = RenderLayer(size, cfg, out bool missing);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return (ms.ToArray(), missing, Math.Round(sw.Elapsed.TotalMilliseconds, 2));
    }
}
