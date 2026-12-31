using System.Globalization;

namespace CapStudio;

/// <summary>FFmpeg 2-pass GIF 변환 한 건. 원본 영상(Source)이나 프레임 묶음(FramesPattern) 중 하나를 입력으로 쓴다</summary>
class GifJob
{
    public string Source;          // 원본 영상 경로(단순 구간·크롭 변환)
    public string FramesPattern;   // 프레임 PNG 묶음(f_%05d.png). 회전·색보정·글자가 든 씬은 화면에서 그린 프레임을 받는다
    public double Start, End;      // 원본 기준 초
    public double Speed = 1;
    public int[] Crop;             // 원본 픽셀 x,y,w,h (없으면 null)
    public int Width = 640;        // 출력 가로
    public int Height;             // 출력 세로(0이면 비율 유지 -1)
    public int Fps = 15;
    public string Dither = "sierra2_4a";
    public int MaxColors = 256;    // 팔레트 최대 색상 수(2~256)
    public string StatsMode = "diff"; // diff · single · full
    public int BayerScale = -1;    // bayer 디더링 시 0~5 (-1이면 생략)
    public bool Loop = true;
    public double TargetMb;        // 0이면 맞추지 않음
    public string Output;
}

/// <summary>FFmpeg 인자·필터 문자열과 목표 용량 재시도 계산. 프로세스를 띄우지 않는 순수 계산이라 단위 시험이 직접 부른다</summary>
static class GifPlan
{
    static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    public static readonly string[] Dithers = { "sierra2_4a", "floyd_steinberg", "bayer", "none" };
    public static readonly string[] StatsModes = { "diff", "single", "full" };
    public const int MinWidth = 120, MinFps = 4, MaxRetries = 2;

    /// <summary>품질 3단계(high/medium/low)를 팔레트 색상 수·디더링·통계 모드로 매핑한다</summary>
    public static void ApplyQuality(GifJob j, string quality)
    {
        switch (quality)
        {
            case "low":
                j.MaxColors = 64; j.Dither = "bayer"; j.BayerScale = 5; j.StatsMode = "single";
                break;
            case "medium":
                j.MaxColors = 128; j.Dither = "bayer"; j.BayerScale = 3; j.StatsMode = "diff";
                break;
            default:
                j.MaxColors = 256; j.Dither = "sierra2_4a"; j.BayerScale = -1; j.StatsMode = "diff";
                break;
        }
    }

    public static void Validate(GifJob j)
    {
        if (string.IsNullOrEmpty(j.Source) == string.IsNullOrEmpty(j.FramesPattern)) throw new Exception("입력은 원본 영상과 프레임 묶음 중 하나여야 합니다.");
        if (j.Source != null && (!(j.Start >= 0) || !(j.End > j.Start) || j.End - j.Start > 86400)) throw new Exception("영상 구간이 올바르지 않습니다.");
        if (!(j.Speed >= 0.25 && j.Speed <= 4)) throw new Exception("배속은 0.25~4 사이여야 합니다.");
        if (j.Width < 16 || j.Width > 7680) throw new Exception("가로 크기가 올바르지 않습니다.");
        if (j.Height != 0 && (j.Height < 16 || j.Height > 7680)) throw new Exception("세로 크기가 올바르지 않습니다.");
        if (j.Fps < 1 || j.Fps > 60) throw new Exception("FPS는 1~60 사이여야 합니다.");
        if (Array.IndexOf(Dithers, j.Dither) < 0) throw new Exception("디더링 값이 올바르지 않습니다.");
        if (j.MaxColors < 2 || j.MaxColors > 256) throw new Exception("팔레트 색상 수가 올바르지 않습니다.");
        if (Array.IndexOf(StatsModes, j.StatsMode ?? "diff") < 0) throw new Exception("팔레트 통계 모드가 올바르지 않습니다.");
        if (j.BayerScale != -1 && (j.BayerScale < 0 || j.BayerScale > 5)) throw new Exception("Bayer 단계가 올바르지 않습니다.");
        if (j.Crop != null && (j.Crop.Length != 4 || j.Crop[0] < 0 || j.Crop[1] < 0 || j.Crop[2] < 2 || j.Crop[3] < 2)) throw new Exception("자르기 영역이 올바르지 않습니다.");
        if (j.TargetMb < 0 || j.TargetMb > 1000) throw new Exception("목표 용량이 올바르지 않습니다.");
    }

    /// <summary>팔레트 앞까지의 필터 줄. 순서: 배속 → fps → 자르기 → 크기</summary>
    public static string Chain(GifJob j, int width, int fps)
    {
        var f = new List<string>();
        if (j.Source != null)
        {
            if (Math.Abs(j.Speed - 1) > 1e-9) f.Add("setpts=PTS/" + N(j.Speed));
            f.Add("fps=" + fps);
            if (j.Crop != null) f.Add($"crop={j.Crop[2]}:{j.Crop[3]}:{j.Crop[0]}:{j.Crop[1]}");
        }
        else if (fps != j.Fps) f.Add("fps=" + fps);
        int height = j.Height > 0 ? (j.Width > 0 && width != j.Width ? Math.Max(16, (int)Math.Round(j.Height * (width / (double)j.Width) / 2) * 2) : j.Height) : -1;
        f.Add($"scale={width}:{height}:flags=lanczos");
        return string.Join(",", f);
    }

    static List<string> Input(GifJob j)
    {
        var a = new List<string> { "-hide_banner", "-y" };
        if (j.Source != null) a.AddRange(new[] { "-ss", N(j.Start), "-t", N(j.End - j.Start), "-i", j.Source });
        else a.AddRange(new[] { "-framerate", j.Fps.ToString(), "-i", j.FramesPattern });
        return a;
    }
    /// <summary>1차: 팔레트 그림 만들기</summary>
    public static List<string> Pass1(GifJob j, int width, int fps, string palette)
    {
        var a = Input(j);
        string stats = j.StatsMode ?? "diff";
        string gen = j.MaxColors == 256 ? $"palettegen=stats_mode={stats}" : $"palettegen=max_colors={j.MaxColors}:stats_mode={stats}";
        a.AddRange(new[] { "-vf", Chain(j, width, fps) + "," + gen, "-frames:v", "1", "-update", "1", palette });
        return a;
    }
    /// <summary>2차: 팔레트를 써서 GIF 쓰기</summary>
    public static List<string> Pass2(GifJob j, int width, int fps, string palette, string output)
    {
        var a = Input(j);
        string dither = j.Dither == "bayer" && j.BayerScale >= 0 ? $"bayer:bayer_scale={j.BayerScale}" : j.Dither;
        a.AddRange(new[] { "-i", palette, "-lavfi", $"[0:v]{Chain(j, width, fps)}[x];[x][1:v]paletteuse=dither={dither}:diff_mode=rectangle", "-loop", j.Loop ? "0" : "-1", "-f", "gif", output });
        return a;
    }

    /// <summary>목표 용량을 넘었을 때 다음 시도의 가로·fps. 용량은 대략 fps × 가로²에 비례하므로 배율 f는 세제곱근으로 잡되 0.8보다 크게 줄인다(0.5~0.8).
    /// 더 못 줄이면 null</summary>
    public static (int width, int fps)? Shrink(int width, int fps, long actualBytes, double targetMb)
    {
        double target = targetMb * 1024 * 1024;
        if (target <= 0 || actualBytes <= target) return null;
        double f = Math.Cbrt(0.9 * target / actualBytes);
        f = Math.Clamp(f, 0.5, 0.8);
        int w = Math.Max(MinWidth, (int)Math.Round(width * f / 2) * 2);
        int r = Math.Max(MinFps, (int)Math.Round(fps * f));
        if (w == width && r == fps) return null;
        return (w, r);
    }
}

/// <summary>화면에서 받은 경로·파일 이름 검사</summary>
static class PathGuard
{
    /// <summary>파일 이름에서 폴더·금지 글자를 뺀다. 확장자가 다르면 붙인다</summary>
    public static string SafeName(string name, string ext)
    {
        var b = Path.GetFileName((name ?? "").Replace('/', '\\'));
        var sb = new System.Text.StringBuilder();
        foreach (var c in b) sb.Append(c < 0x20 || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
        b = sb.ToString().TrimEnd('.', ' ');
        if (b.Length > 180) b = b[..180];
        if (b.Length == 0 || b.Trim('.', ' ', '_').Length == 0) b = "CapStudio" + ext;
        return b.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? b : b + ext;
    }
    public static bool Same(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); } catch { return false; }
    }
    /// <summary>child가 folder 안(바로 아래 포함)에 있는가. ".."로 빠져나가는 경로는 false</summary>
    public static bool Inside(string folder, string child)
    {
        try
        {
            var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\"; var c = Path.GetFullPath(child);
            return c.StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
    /// <summary>출력 파일이 입력 파일을 덮어쓰면 예외</summary>
    public static void NoOverwrite(string output, params string[] inputs)
    {
        foreach (var i in inputs) if (!string.IsNullOrEmpty(i) && Same(output, i)) throw new Exception("입력 파일을 덮어쓸 수 없습니다.");
    }
    public static bool HasExt(string file, params string[] exts) => exts.Contains(Path.GetExtension(file ?? "").ToLowerInvariant());
}

/// <summary>좌표 계산(물리 픽셀). 캡처 오버레이·녹화 영역이 같이 쓴다</summary>
static class Coords
{
    /// <summary>두 점으로 만든 사각형. 끝점을 포함하지 않는다(누른 픽셀부터 놓은 픽셀 앞까지)</summary>
    public static Rectangle FromPoints(Point a, Point b) => Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    /// <summary>오버레이 창 안 좌표 → 화면 물리 좌표. origin은 오버레이 창의 화면 왼쪽 위(가상 화면 원점)</summary>
    public static Rectangle ToScreen(Rectangle client, Point origin) => new(client.X + origin.X, client.Y + origin.Y, client.Width, client.Height);
    public static Rectangle Clamp(Rectangle r, Rectangle bounds) { r.Intersect(bounds); return r; }
    /// <summary>영상 인코더(yuv420p)는 가로·세로가 짝수여야 한다. 홀수면 1픽셀 줄인다</summary>
    public static Rectangle Even(Rectangle r) => new(r.X, r.Y, r.Width & ~1, r.Height & ~1);
    /// <summary>96 DPI 기준 길이 → 그 모니터 픽셀</summary>
    public static int Scale(int logical, int dpi) => (int)Math.Round(logical * dpi / 96.0);
    /// <summary>고정 크기 틀: 가운데를 마우스에 두고 화면 밖으로 안 나가게</summary>
    public static Rectangle FixedAt(Point center, Size size, Rectangle bounds)
    {
        int w = Math.Min(size.Width, bounds.Width), h = Math.Min(size.Height, bounds.Height);
        int x = Math.Clamp(center.X - w / 2, bounds.Left, bounds.Right - w), y = Math.Clamp(center.Y - h / 2, bounds.Top, bounds.Bottom - h);
        return new Rectangle(x, y, w, h);
    }
}
