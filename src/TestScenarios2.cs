using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace CapStudio;

// 시험 시나리오 2: 캡처 좌표 · 녹화 싱크 · 화면(UI) 점검 · 트레이 흐름 · 단축키 · 대기 메모리 · 업데이트
static partial class TestRunner
{
    static void UseTestFolders()
    {
        foreach (var k in Store.FolderKinds) { var d = Path.Combine(Store.DataDir, "out", k); Directory.CreateDirectory(d); Store.SetFolder(k, d); }
    }
    static CaptureOverlay Overlay() => Application.OpenForms.OfType<CaptureOverlay>().FirstOrDefault(o => o.Visible);
    static async Task<CaptureOverlay> WaitOverlay(int ms = 4000) { CaptureOverlay ov = null; await Until(() => (ov = Overlay()) != null && (ov.ShownMs >= 0 || FakeScreen), ms); return ov; }
    /// <summary>숨은 데스크톱: 화면 복사와 창 그리기 메시지가 안 되므로 시험 그림을 화면 대신 쓰는 중</summary>
    static bool FakeScreen => CaptureOverlay.TestGrab != null;
    /// <summary>화면 복사가 실제로 되는지 무늬 창으로 확인하고, 안 되면(숨은 데스크톱) 켜 둔 창 그림을 자리대로 놓은 시험 화면으로 바꾼다</summary>
    static void UseScreen(Rectangle at, Func<IEnumerable<(Rectangle r, Bitmap b)>> layers)
    {
        bool real; using (var b = ScreenGrab.Grab(at)) using (var w = layers().First().b.Clone(new Rectangle(Point.Empty, at.Size), System.Drawing.Imaging.PixelFormat.Format32bppRgb)) real = Differ(b, w) == 0;
        Note("screen", real ? "실제 화면 복사" : "시험 그림(이 데스크톱은 화면 복사가 안 됨)"); if (real) return;
        CaptureOverlay.TestGrab = r =>
        {
            var b = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb); using var g = Graphics.FromImage(b); g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            foreach (var (at, img) in layers()) g.DrawImageUnscaled(img, at.X - r.X, at.Y - r.Y); return b;
        };
    }
    static void Drag(CaptureOverlay ov, Rectangle screen)
    {
        Point C(int x, int y) => new(x - ov.Area.X, y - ov.Area.Y);
        ov.PointerDown(C(screen.X, screen.Y)); ov.PointerMove(C(screen.X + screen.Width / 2, screen.Y + screen.Height / 3)); ov.PointerMove(C(screen.Right, screen.Bottom)); ov.PointerUp(C(screen.Right, screen.Bottom));
    }
    static void ClickAt(CaptureOverlay ov, Point screen) { var c = new Point(screen.X - ov.Area.X, screen.Y - ov.Area.Y); ov.PointerMove(c); ov.PointerDown(c); ov.PointerUp(c); }

    /// <summary>캡처 좌표: 고른 영역과 저장된 그림이 1픽셀도 어긋나지 않는가(영역 · 직전 영역 · 고정 크기 · 창 · 전체 · 지연), 캡처 뒤 팝업·핀·편집 창, 오버레이 표시 시간</summary>
    static async Task CaptureCoords()
    {
        UseTestFolders(); Store.S.afterCapture = "popup"; Store.Save();
        var scr = App.TargetScreen().Bounds;
        var mons = new JsonArray(); foreach (var s in Screen.AllScreens.OrderBy(x => x.Bounds.X)) mons.Add($"{s.Bounds.Width}x{s.Bounds.Height}@{s.Bounds.X},{s.Bounds.Y} dpi{W.DpiAt(new Point(s.Bounds.X + 10, s.Bounds.Y + 10))}");
        Note("monitors", mons);
        var pr = new Rectangle(scr.X + 200, scr.Y + 150, 800, 500);
        var pat = new PatternForm(pr); pat.Show(); await Wait(600);
        var wr = new Rectangle(scr.X + 1100, scr.Y + 150, 640, 400); using var patBmp = PatternForm.Make(pr.Width, pr.Height); using var winBmp = PatternForm.Make(wr.Width, wr.Height);
        UseScreen(pr, () => new[] { (pr, patBmp), (wr, winBmp) });
        string kind = null, path = null; int events = 0; App.Finished += (k, p) => { kind = k; path = p; events++; };
        async Task<(Size size, int bad)> Result(Point origin) { await Until(() => kind == "capture", 4000); if (path == null) return (Size.Empty, -1); using var b = new Bitmap(path); return (b.Size, PatternForm.Mismatch(b, origin.X - pr.X, origin.Y - pr.Y)); }
        void Reset() { kind = null; path = null; }

        // ---- 영역 ----
        var region = new Rectangle(pr.X + 37, pr.Y + 41, 301, 207);
        App.StartCapture("region", 0); var ov = await WaitOverlay();
        Check("오버레이 표시(영역 모드)", ov != null && ov.Mode == "region" && ov.Bounds == scr, ov == null ? "없음" : $"{ov.Bounds} {ov.ShownMs:F0}ms");
        Drag(ov, region); var r1 = await Result(region.Location);
        Check("영역 캡처: 크기 301×207, 어긋난 픽셀 0", r1.size == region.Size && r1.bad == 0, $"{r1.size.Width}×{r1.size.Height}, 다른 픽셀 {r1.bad}");
        Check("캡처 뒤: 클립보드 복사 + 미니 팝업(편집 강조·핀 고정·저장·폴더)", Clip.Last == "image:301x207" && Toast.LastTitle == "복사됨" && string.Join(",", Toast.ButtonNames()) == "편집,핀 고정,저장,폴더" && string.Join(",", Toast.PrimaryNames()) == "편집", $"{Clip.Last} · {Toast.LastTitle} · {string.Join(",", Toast.ButtonNames())}");
        Check("직전 영역 기억 · 최근 항목 기록", Store.S.lastRegion != null && Store.S.lastRegion.SequenceEqual(new[] { region.X, region.Y, region.Width, region.Height }) && Store.Recent().FirstOrDefault()?.path == path, string.Join(",", Store.S.lastRegion ?? Array.Empty<int>()));
        var histPath = path;

        // ---- 팝업 버튼: 저장 → 파일 복사 ----
        Toast.ClickButton("저장"); await Wait(300);
        var saved = Newest(Store.CaptureFolder(), "*.png");
        Check("팝업 저장: PNG 파일 저장", saved != null && Toast.LastTitle == "저장됨" && string.Join(",", Toast.ButtonNames()) == "열기,파일 복사,폴더", $"{saved} · {Toast.LastTitle}");
        if (saved != null) { using var sb = new Bitmap(saved); Check("저장된 PNG도 어긋난 픽셀 0", sb.Size == region.Size && PatternForm.Mismatch(sb, region.X - pr.X, region.Y - pr.Y) == 0, $"{sb.Width}×{sb.Height}"); }
        Toast.ClickButton("파일 복사"); await Wait(200);
        Check("팝업 파일 복사", Clip.Last == "file:" + saved, Clip.Last);
        Toast.CloseCurrent();

        // ---- 직전 영역 ----
        Reset(); App.StartCapture("last", 0); var r2 = await Result(region.Location);
        Check("직전 영역 캡처: 같은 영역, 어긋난 픽셀 0", r2.size == region.Size && r2.bad == 0, $"{r2.size.Width}×{r2.size.Height}, 다른 픽셀 {r2.bad}");

        // ---- 팝업 버튼: 핀 고정 ----
        Toast.ClickButton("핀 고정"); await Wait(300);
        var pin = PinForm.Open.FirstOrDefault();
        Check("핀 고정 창(항상 위, 그림 크기 + 테두리)", pin != null && pin.TopMost && pin.ClientSize == new Size(303, 209), pin == null ? "없음" : $"{pin.Bounds}");
        if (pin != null)
        {
            pin.SetZoom(2, new Point(pin.Width / 2, pin.Height / 2)); var zoomed = pin.Size; pin.SetOpacity(0.5);
            pin.Copy(); await Wait(100);
            Check("핀: 확대 2배 · 투명도 · 복사", zoomed == new Size(604, 416) && Math.Abs(pin.Opacity - 0.5) < 0.01 && Clip.Last == "image:301x207", $"{zoomed} {pin.Opacity} {Clip.Last}");
            pin.Close(); await Wait(100);
        }
        Check("핀 닫기", PinForm.Open.Count == 0);
        Toast.CloseCurrent();

        // ---- 고정 크기 ----
        Reset(); Store.S.fixedW = 320; Store.S.fixedH = 240;
        App.StartCapture("fixed", 0); ov = await WaitOverlay();
        var center = new Point(pr.X + 400, pr.Y + 250); ClickAt(ov, center);
        var fixedRect = new Rectangle(center.X - 160, center.Y - 120, 320, 240); var r3 = await Result(fixedRect.Location);
        Check("고정 크기 캡처 320×240: 어긋난 픽셀 0", r3.size == fixedRect.Size && r3.bad == 0, $"{r3.size.Width}×{r3.size.Height}, 다른 픽셀 {r3.bad}");
        Toast.CloseCurrent();

        // ---- 창 캡처: 다른 프로세스의 창을 마우스 아래에서 잡는다 ----
        using (var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath, $"--pattern {wr.X} {wr.Y} {wr.Width} {wr.Height} 40") { UseShellExecute = false }))
        {
            try
            {
                await Wait(2500); Reset();
                App.StartCapture("window", 0); ov = await WaitOverlay();
                helper.Refresh(); var hw = helper.MainWindowHandle;
                Note("topWindows", string.Join(" | ", W.TopWindows().Select(x => $"{x.title} {x.r}")));
                Note("helperWindow", $"{hw} 보임 {W.IsWindowVisible(hw)} 최소화 {W.IsIconic(hw)} 가려짐 {W.Cloaked(hw)} 자리 {W.Frame(hw).ToRect()} 제목 {W.Title(hw)}");
                ClickAt(ov, new Point(wr.X + 320, wr.Y + 200));
                await Until(() => kind == "capture", 4000); Overlay()?.Cancel();
                Size ws = Size.Empty; int wbad = -1;
                if (path != null) { using var b = new Bitmap(path); ws = b.Size; wbad = PatternForm.Mismatch(b, 0, 0); }
                Check("창 캡처: 마우스 아래 창 영역 640×400 그대로, 어긋난 픽셀 0", ws == wr.Size && wbad == 0 && Store.S.lastRegion.SequenceEqual(new[] { wr.X, wr.Y, wr.Width, wr.Height }), $"{ws.Width}×{ws.Height}, 다른 픽셀 {wbad}, 영역 {string.Join(",", Store.S.lastRegion)}");
            }
            finally { try { helper.Kill(); } catch { } } // 띄울 때 받은 프로세스만 끈다
        }
        Toast.CloseCurrent(); await Wait(300);

        // ---- 전체 화면(현재 모니터) ----
        Reset(); App.StartCapture("full", 0); await Until(() => kind == "capture", 4000);
        if (path != null)
        {
            using var b = new Bitmap(path); using var part = b.Clone(new Rectangle(pr.X - scr.X, pr.Y - scr.Y, pr.Width, pr.Height), System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            Check("전체 화면 캡처: 모니터 크기 그대로, 무늬 자리 어긋난 픽셀 0", b.Size == scr.Size && PatternForm.Mismatch(part, 0, 0) == 0, $"{b.Width}×{b.Height}");
        }
        else Check("전체 화면 캡처", false, "결과 없음");
        Toast.CloseCurrent();

        // ---- 취소 · 지연 ----
        int before = events; App.StartCapture("region", 0); ov = await WaitOverlay(); ov.Cancel(); await Wait(200);
        Check("Esc 취소: 캡처 안 됨, 다음 캡처 가능", events == before && Overlay() == null);
        App.StartCapture("region", 0); ov = await WaitOverlay(); ov.Close(); await Wait(200);
        App.StartCapture("region", 0); var ovAgain = await WaitOverlay(3000);
        Check("오버레이가 다른 길로 닫혀도(Alt+F4) 다음 캡처가 됨", events == before && ovAgain != null, ovAgain == null ? "오버레이 안 뜸" : "");
        ovAgain?.Cancel(); await Wait(200);
        var sw = Stopwatch.StartNew(); App.StartCapture("region", 3);
        await Wait(500); bool counting = Application.OpenForms.OfType<Countdown>().Any(); bool early = Overlay() != null;
        ov = await WaitOverlay(6000); double delayMs = sw.Elapsed.TotalMilliseconds; ov?.Cancel(); await Wait(200);
        Check("3초 지연 캡처: 초읽기 뒤 오버레이", counting && !early && ov != null && delayMs is > 2900 and < 4600, $"{delayMs:F0}ms");

        // ---- 캡처 뒤 동작: 편집 창 · 바로 저장 ----
        Reset(); Store.S.afterCapture = "save"; int pngs = Directory.GetFiles(Store.CaptureFolder(), "*.png").Length;
        App.StartCapture("last", 0); await Until(() => kind == "capture", 4000);
        Check("캡처 뒤 동작 '바로 저장'", Directory.GetFiles(Store.CaptureFolder(), "*.png").Length == pngs + 1 && Toast.LastTitle == "저장·복사됨", Toast.LastTitle);
        Toast.CloseCurrent();
        Reset(); Store.S.afterCapture = "annotate"; App.StartCapture("last", 0); await Until(() => kind == "capture", 4000);
        var an = App.Find("annotate"); bool anReady = an != null && await Until(() => an.Ready, 20000);
        JsonNode anState = null; if (anReady) { await Js(an, Prep); anState = await Js(an, "(async () => { await annotateTest.ready; return annotateTest.state(); })()"); }
        var lr = Store.S.lastRegion; Check("캡처 뒤 동작 '편집 창 열기': 캡처한 그림이 열림", anReady && lr != null && Dn(anState?["width"]) == lr[2] && Dn(anState?["height"]) == lr[3], anState);
        an?.Close(); Store.S.afterCapture = "popup";

        // ---- 오버레이 표시 시간(단축키 눌림 → 첫 화면) ----
        var ms = new List<double>();
        for (int i = 0; i < 7; i++)
        {
            App.HotkeyAt = Stopwatch.GetTimestamp(); App.StartCapture("region", 0);
            ov = await WaitOverlay(); if (ov != null) { ms.Add(ov.ShownMs); ov.Cancel(); }
            await Wait(250);
        }
        ms.Sort(); double med = ms.Count > 0 ? ms[ms.Count / 2] : -1, max = ms.Count > 0 ? ms[^1] : -1;
        double Grab(Rectangle r) { var t = Stopwatch.StartNew(); for (int i = 0; i < 5; i++) ScreenGrab.Grab(r).Dispose(); return t.Elapsed.TotalMilliseconds / 5; }
        double gMon = Grab(scr), gAll = Grab(SystemInformation.VirtualScreen);
        Note("overlayMs", new JsonObject { ["runs"] = string.Join(", ", ms.Select(x => x.ToString("F0"))), ["median"] = Math.Round(med), ["max"] = Math.Round(max), ["area"] = $"{scr.Width}x{scr.Height}",
            ["grabMonitorMs"] = Math.Round(gMon, 1), ["grabAllMonitorsMs"] = Math.Round(gAll, 1), ["allMonitors"] = $"{SystemInformation.VirtualScreen.Width}x{SystemInformation.VirtualScreen.Height}", ["estimateAllMonitorsMaxMs"] = Math.Round(max * SystemInformation.VirtualScreen.Width * SystemInformation.VirtualScreen.Height / (double)(scr.Width * scr.Height)) });
        if (FakeScreen) Note("overlayShown", "그리기 메시지가 오지 않는 데스크톱이라 표시 시간은 overlay 시험의 '첫 표시'로 본다");
        else Check("목표: 오버레이 표시 150ms 이내(모니터 1대 영역, 7회 최댓값)", ms.Count == 7 && max <= 150, $"중앙값 {med:F0}ms, 최댓값 {max:F0}ms");
        pat.Close(); CaptureOverlay.TestGrab = null;
    }

    /// <summary>녹화: MP4(화면+시스템 소리) 싱크 · 길이 · 프레임, GIF 녹화(무음) 바로 저장, 일시정지, 취소, 편집기 자동 진입</summary>
    static async Task RecordAv()
    {
        UseTestFolders(); Store.S.mp4Fps = 30; Store.S.gifFps = 15; Store.S.recordAudio = true; Store.S.afterRecord = "editor"; Store.Save();
        Check("시험 조건: FFmpeg 있음", FfmpegService.Find() != null, FfmpegService.Where());
        Note("ffmpegVersion", FfmpegService.VersionOf((await FfmpegService.ProbeAsync()).detail)); // 앞부분 멈춤은 7.1에서만 나고 9.0.2로는 못 잡는다
        var scr = App.TargetScreen().Bounds; var rect = new Rectangle(scr.X + 300, scr.Y + 220, 640, 360);
        var flash = new FlashForm(rect); flash.Show(); await Wait(500);
        Bitmap Solid(Color c) { var b = new Bitmap(rect.Width, rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb); using var g = Graphics.FromImage(b); g.Clear(c); return b; }
        using var black = Solid(Color.Black); using var white = Solid(Color.White); flash.Set(true); await Wait(200);
        UseScreen(rect, () => new[] { (rect, white) }); if (FakeScreen) CaptureOverlay.TestGrab = r => flash.BackColor == Color.White ? white : black;
        flash.Set(false); await Wait(200);
        string kind = null, path = null; App.Finished += (k, p) => { kind = k; path = p; };
        RecordBar Bar() => Application.OpenForms.OfType<RecordBar>().FirstOrDefault();

        // ---- 1) MP4: 정한 순간에 화면을 희게 + 소리를 냄 → 녹화본에서 둘이 같은 때 나오는가 ----
        using (var tone = new TestTone())
        {
            await Wait(600);
            Recorder.Begin("mp4", rect); var rec = Recorder.Current;
            Check("녹화 시작: 미니 바(일시정지·중지·바로 저장·취소) · 작업 중 표시", rec != null && Bar() != null && Busy.IsBusy && Application.OpenForms.OfType<RegionFrame>().Any());
            var marks = new List<double>();
            for (int k = 1; k <= 4; k++)
            {
                while (rec.Elapsed.TotalSeconds < k) await Task.Yield();
                tone.On = true; flash.Set(true); marks.Add(rec.Elapsed.TotalSeconds);
                while (rec.Elapsed.TotalSeconds < k + 0.25) await Task.Yield();
                tone.On = false; flash.Set(false);
            }
            while (rec.Elapsed.TotalSeconds < 5.2) await Task.Delay(10);
            double clock = rec.Elapsed.TotalSeconds;
            Bar().Press("바로 저장");
            await Until(() => kind != null, 30000);
            var st = Recorder.LastStats;
            Check("MP4 바로 저장: 영상 폴더에 파일", kind == "record-saved" && path != null && File.Exists(path) && PathGuard.Inside(Store.VideoFolder(), path) && Toast.LastTitle == "저장됨", $"{kind} {path}");
            if (kind == "record-saved" && path != null)
            {
                var streams = await StreamsOf(path);
                Check("MP4: 화면 640×360 30fps + 소리 트랙", streams.Contains("640x360") && streams.Contains("Audio: aac") && streams.Contains("30 fps"), streams);
                string gray = Path.Combine(Store.WorkDir, "t-gray.bin"), pcm = Path.Combine(Store.WorkDir, "t-pcm.bin");
                await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", path, "-an", "-vf", "scale=16:16,format=gray", "-f", "rawvideo", gray });
                await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", path, "-vn", "-ac", "1", "-ar", "8000", "-f", "s16le", pcm });
                var g = File.ReadAllBytes(gray); var a = File.ReadAllBytes(pcm);
                int nf = g.Length / 256; var von = new List<double>(); bool prev = false;
                for (int i = 0; i < nf; i++) { double m = 0; for (int j = 0; j < 256; j++) m += g[i * 256 + j]; bool on = m / 256 > 128; if (on && !prev) von.Add(i / 30.0); prev = on; }
                int ns = a.Length / 2, win = 40; var env = new double[ns / win];
                // PC에서 다른 소리가 나도 시험음만 보게 TestTone.Hz 성분만 잰다(5ms마다, 앞뒤 20ms 창)
                double all = 0; for (int i = 0; i < ns; i++) { double v = BitConverter.ToInt16(a, i * 2); all += v * v; } all = ns > 0 ? Math.Sqrt(all / ns) : 0;
                for (int i = 0; i < env.Length; i++)
                {
                    if (i * win < 160 || i * win + 160 > ns) continue; // 앞뒤 끝은 창이 잘려 다른 소리가 섞인다
                    double re = 0, im = 0, w = 0;
                    for (int j = -160; j < 160; j++) { int k = i * win + j; double h = 0.5 + 0.5 * Math.Cos(Math.PI * j / 160), v = BitConverter.ToInt16(a, k * 2) * h, ph = 2 * Math.PI * TestTone.Hz * k / 8000; re += v * Math.Cos(ph); im += v * Math.Sin(ph); w += h; }
                    env[i] = w > 0 ? Math.Sqrt(2) * Math.Sqrt(re * re + im * im) / w : 0;
                }
                double peak = env.Length > 0 ? env.Max() : 0, thr = peak * 0.35; var aon = new List<double>(); int quiet = 100;
                for (int i = 0; i < env.Length; i++) { if (env[i] > thr) { if (quiet >= 20) aon.Add(i * win / 8000.0); quiet = 0; } else quiet++; }
                double vdur = nf / 30.0, adur = ns / 8000.0;
                var av = von.Count == 4 && aon.Count == 4 ? Enumerable.Range(0, 4).Select(i => (aon[i] - von[i]) * 1000).ToArray() : Array.Empty<double>();
                Note("recordSync", new JsonObject { ["marks"] = string.Join(", ", marks.Select(x => x.ToString("F3"))), ["videoOn"] = string.Join(", ", von.Select(x => x.ToString("F3"))), ["audioOn"] = string.Join(", ", aon.Select(x => x.ToString("F3"))),
                    ["audioMinusVideoMs"] = string.Join(", ", av.Select(x => x.ToString("F0"))), ["videoSeconds"] = Math.Round(vdur, 3), ["audioSeconds"] = Math.Round(adur, 3), ["clockSeconds"] = Math.Round(clock, 3),
                    ["frames"] = st.Frames, ["duplicates"] = st.Duplicates, ["audioFormat"] = st.AudioFormat, ["audioBytes"] = st.AudioBytes, ["padBytes"] = st.PadBytes, ["peak"] = Math.Round(peak), ["allSoundRms"] = Math.Round(all) });
                Check("녹화본에서 화면 번쩍임 4번 · 소리 4번 모두 찾음", von.Count == 4 && aon.Count == 4 && peak > 20, $"화면 {von.Count}번, 소리 {aon.Count}번, 소리 크기 {peak:F0}");
                Check("목표: 화면·소리 어긋남 평균 100ms 이내, 최대 150ms 이내", av.Length == 4 && av.Select(Math.Abs).Average() <= 100 && av.Select(Math.Abs).Max() <= 150, string.Join(", ", av.Select(x => x.ToString("F0") + "ms")));
                Check("화면이 정한 순간에 찍힘(±100ms)", von.Count == 4 && Enumerable.Range(0, 4).All(i => Math.Abs(von[i] - marks[i]) <= 0.1), string.Join(", ", von.Zip(marks, (x, y) => ((x - y) * 1000).ToString("F0") + "ms")));
                Check("길이: 화면·소리·실제 시간 차이 0.2초 이내", Math.Abs(vdur - adur) <= 0.2 && Math.Abs(vdur - clock) <= 0.2, $"화면 {vdur:F2}초, 소리 {adur:F2}초, 실제 {clock:F2}초");
                Check("프레임: 빠짐 없이 30fps, 채운 프레임 5% 이하", Math.Abs(st.Frames - nf) <= 1 && Math.Abs(nf - clock * 30) <= 3 && st.Duplicates <= st.Frames * 0.05, $"보낸 {st.Frames}, 파일 {nf}, 채움 {st.Duplicates}");
                try { File.Delete(gray); File.Delete(pcm); } catch { }
            }
        }
        Check("녹화 뒤 정리: 바·테두리 닫힘, 작업 중 표시 해제", Bar() == null && !Application.OpenForms.OfType<RegionFrame>().Any() && !Busy.IsBusy && Recorder.Current == null);
        Toast.CloseCurrent();

        // ---- 2) 소리가 전혀 안 날 때도 소리 트랙 길이가 화면과 맞는가(무음 채움) ----
        kind = null; path = null; Recorder.Begin("mp4", rect); await Wait(2500); Bar().Press("바로 저장"); await Until(() => kind != null, 30000);
        if (kind == "record-saved")
        {
            var st = Recorder.LastStats; double d = await Recorder.DurationOf(path); var streams = await StreamsOf(path);
            Check("조용할 때 녹화: 소리 트랙이 무음으로 채워져 길이가 맞음", streams.Contains("Audio:") && Math.Abs(d - st.Seconds) <= 0.25, $"파일 {d:F2}초, 실제 {st.Seconds:F2}초, 무음 채움 {st.PadBytes}B / 받은 소리 {st.AudioBytes}B");
        }
        else Check("조용할 때 녹화", false, kind);
        Toast.CloseCurrent();

        // ---- 3) GIF 녹화: 영역을 끌면 바로 시작하지 않고 투명 플로팅 프레임+컨트롤 바 → [녹화] → 일시정지 → 바로 저장 ----
        kind = null; path = null;
        string Names() => string.Join(",", RecordReady.Current?.ButtonNames() ?? Array.Empty<string>());
        App.StartRecord("gif"); var ov = await WaitOverlay();
        Check("녹화 영역 고르기 오버레이", ov != null && ov.Mode == "record");
        Drag(ov, rect); await Until(() => GifFloatSession.Current != null, 3000);
        var gf = GifFloatSession.Current; await Wait(500);
        Check("영역 지정 뒤 바로 녹화 안 함: GIF 플로팅 프레임+하단 컨트롤 바, 바는 영역 밖",
            gf != null && RecordReady.Current == null && Recorder.Current == null && !Busy.IsBusy && gf.Rect == rect && gf.Frame.Visible && !gf.Bar.Bounds.IntersectsWith(rect),
            $"{gf?.Rect} 바 {gf?.Bar?.Bounds}");
        if (gf != null) try { using var bm = new Bitmap(gf.Bar.Width, gf.Bar.Height); gf.Bar.DrawToBitmap(bm, new Rectangle(0, 0, gf.Bar.Width, gf.Bar.Height)); bm.Save(Path.Combine(ShotDir, "record-ready-gif.png")); } catch (Exception e) { Log.Error("컨트롤 바 그림", e); }
        int gifsBefore = Directory.GetFiles(Store.GifFolder(), "*.gif").Length;
        gf?.Cancel(); await Wait(300);
        Check("플로팅 취소: 녹화·프레임·파일 없음", GifFloatSession.Current == null && Recorder.Current == null && kind == null && !Application.OpenForms.OfType<GifFrameForm>().Any() && Directory.GetFiles(Store.GifFolder(), "*.gif").Length == gifsBefore);
        App.StartRecord("gif"); ov = await WaitOverlay(); Drag(ov, rect); await Until(() => GifFloatSession.Current != null, 3000);
        bool againOk = GifFloatSession.Current?.Bar.PressWaitButton("영역 다시 잡기") == true; var ov2 = await WaitOverlay();
        Check("영역 다시 잡기: 플로팅 닫고 영역 고르기 다시", againOk && ov2 != null && ov2.Mode == "record" && GifFloatSession.Current == null && Recorder.Current == null);
        Drag(ov2, rect); await Until(() => GifFloatSession.Current != null, 3000);
        App.StartRecord("mp4"); string mp4Names = Names();
        Check("준비 중 MP4 단축키: MP4 준비 바로 전환·소리 단추 표시, 녹화는 아직 안 함", RecordReady.Current?.Kind == "mp4" && GifFloatSession.Current == null && Recorder.Current == null && mp4Names == "녹화 시작,소리 켬,다시 지정,취소", mp4Names);
        App.StartRecord("gif"); bool backGif = GifFloatSession.Current != null && RecordReady.Current == null && Recorder.Current == null;
        bool recStartOk = GifFloatSession.Current?.Bar.PressWaitButton("녹화") == true; await Until(() => Recorder.Current != null, 3000);
        var gr = Recorder.Current;
        Check("녹화 버튼 뒤에만 고른 영역으로 GIF 녹화 시작", backGif && recStartOk && gr != null && gr.Kind == "gif" && gr.Rect == rect, gr?.Rect.ToString());
        await Wait(1500); GifFloatSession.Current.Bar.PressRecButton("일시정지"); double pausedAt = gr.Elapsed.TotalSeconds; await Wait(1000); bool held = gr.Paused && Math.Abs(gr.Elapsed.TotalSeconds - pausedAt) < 0.05;
        GifFloatSession.Current.Bar.PressRecButton("계속"); await Wait(1000); double total = gr.Elapsed.TotalSeconds; GifFloatSession.Current.Bar.PressRecButton("바로 저장");
        await Until(() => kind != null, 60000);
        var gs = Recorder.LastStats;
        if (kind == "record-saved" && path != null)
        {
            var gi = GifInfo(path);
            Check("GIF 녹화 바로 저장: 640×360 GIF, 소리 없음", path.EndsWith(".gif") && gi.w == 640 && gi.h == 360 && gi.frames >= 30 && !gs.Audio && PathGuard.Inside(Store.GifFolder(), path), $"{path} {gi}");
            Check("일시정지: 멈춘 동안 시간이 안 가고 길이에 안 들어감", held && total is > 2.3 and < 2.9 && Math.Abs(gi.frames / 15.0 - gs.Seconds) <= 0.3, $"실제 {gs.Seconds:F2}초, GIF {gi.frames}프레임");
        }
        else Check("GIF 녹화 바로 저장", false, kind);
        Toast.CloseCurrent();

        // ---- 저장 실패: GIF 변환이 실패해도 녹화한 영상은 영상 폴더에 남는다 ----
        {
            int fpsWas = Store.S.gifFps; int vids = Directory.GetFiles(Store.VideoFolder(), "녹화_*.mp4").Length;
            kind = null; path = null; Recorder.Begin("gif", rect); await Wait(1500); Store.S.gifFps = 0; Bar().Press("바로 저장"); await Until(() => kind != null, 30000);
            Store.S.gifFps = fpsWas;
            Check("GIF 변환 실패 때 녹화 영상 남김(영상 폴더) + 알림", kind == "record-fail" && path != null && File.Exists(path) && PathGuard.Inside(Store.VideoFolder(), path) && Directory.GetFiles(Store.VideoFolder(), "녹화_*.mp4").Length == vids + 1 && Toast.LastTitle.Contains("녹화 영상 남김") && !Busy.IsBusy, $"{kind} {path} {Toast.LastTitle}");
            Toast.CloseCurrent();
        }
        // ---- 마무리 시간 초과: FFmpeg를 끄더라도 내용이 있는 임시 파일은 지우지 않는다 ----
        {
            int waitWas = Recorder.FinishWaitMs; long keepWas = Recorder.KeepMinBytes; Recorder.FinishWaitMs = -1; Recorder.KeepMinBytes = 1024;
            kind = null; path = null; Recorder.Begin("mp4", rect); var tr = Recorder.Current; await Wait(3000); Bar().Press("바로 저장"); await Until(() => kind != null, 30000);
            Recorder.FinishWaitMs = waitWas; Recorder.KeepMinBytes = keepWas;
            var left = Recorder.LastStats?.File;
            Check("녹화 마무리 시간 초과: 녹화 파일을 영상 폴더로 옮겨 남김 + 알림, 작업 중 표시 해제", kind == "record-fail" && left != null && File.Exists(left) && new FileInfo(left).Length >= 1024 && PathGuard.Inside(Store.VideoFolder(), left) && !PathGuard.Inside(Store.WorkDir, left) && Toast.LastTitle.Contains("녹화 파일 남김") && !Busy.IsBusy && Recorder.Current == null, $"{kind} {left} {(left != null && File.Exists(left) ? new FileInfo(left).Length : -1)}B {Toast.LastTitle}");
            Toast.CloseCurrent(); try { if (left != null) File.Delete(left); } catch { }
        }

        // ---- 4) 취소 ----
        int recFiles = Directory.GetFiles(Store.WorkDir, "rec-*.mp4").Length;
        kind = null; Recorder.Begin("mp4", rect); await Wait(1000); Bar().Press("취소"); await Wait(500);
        Check("녹화 취소: 파일 안 남음", Recorder.Current == null && kind == null && Directory.GetFiles(Store.WorkDir, "rec-*.mp4").Length == recFiles && !Busy.IsBusy);

        // ---- 5) 중지 → 편집기 타임라인 자동 진입(같은 단축키로 중지) ----
        kind = null; path = null; Recorder.Begin("mp4", rect); await Wait(2000);
        App.StartRecord("mp4"); // 녹화 중 같은 단축키 = 중지
        await Until(() => kind != null, 30000);
        var ed = App.Find("editor"); bool edReady = ed != null && await Until(() => ed.Ready, 30000);
        JsonNode lv = null;
        if (edReady) { await Js(ed, Prep); lv = await Js(ed, "(async () => { await __until(() => file && /^녹화_/.test(file.name) && v.readyState >= 1, 20000); return { name: file && file.name, scenes: scenes.length, w: v.videoWidth, h: v.videoHeight, d: v.duration, tab: $('videoTab').getAttribute('aria-selected'), path: file ? window.gifStudioDesktop.sourcePath(file) : '', convert: !$('convert').disabled }; })()"); }
        Check("녹화 중지 → 편집기 타임라인 자동 진입", kind == "record-editor" && edReady && Dn(lv?["scenes"]) == 1 && Dn(lv?["w"]) == 640 && Dn(lv?["h"]) == 360 && Dn(lv?["d"]) is > 1.6 and < 2.6 && PathGuard.Same(Sn(lv?["path"]), path) && B(lv?["convert"]), lv);
        if (edReady)
        {
            // 방금 녹화한 영상으로 편집기 MP4 내보내기까지(녹화 소리가 따라가는지)
            var ex = await Js(ed, "(async () => { $('exportMp4').click(); const done = await __cycle(120000); return { done, prog: $('webmProgress').textContent, alerts: window.__alerts.slice() }; })()");
            var outp = Newest(Store.VideoFolder(), "*.mp4"); var streams = outp != null ? await StreamsOf(outp) : "";
            Check("녹화 → 편집기 → MP4 내보내기(소리 포함)", B(ex["done"]) && outp != null && streams.Contains("Audio:") && Calls("saveMp4WithAudio") == 1, $"{streams} {ex["prog"]} {ex["alerts"]}");
            await Shot(ed, "editor-after-record");
        }
        flash.Close(); CaptureOverlay.TestGrab = null;
    }

    // 화면 점검 스크립트: 글자 명암비(4.5:1, 큰 글자 3:1), 아이콘 버튼 3:1, .hint · ● 개수, ⓘ, primary 개수, 가로 넘침
    const string Audit = """
        (() => { const cv = document.createElement('canvas'); cv.width = cv.height = 1; const cx = cv.getContext('2d', { willReadFrequently: true });
          const rgba = c => { cx.clearRect(0, 0, 1, 1); cx.fillStyle = '#000'; cx.fillStyle = c; cx.fillRect(0, 0, 1, 1); const d = cx.getImageData(0, 0, 1, 1).data; return [d[0], d[1], d[2], d[3] / 255]; };
          const over = (t, b) => { const a = t[3]; return [t[0] * a + b[0] * (1 - a), t[1] * a + b[1] * (1 - a), t[2] * a + b[2] * (1 - a), 1]; };
          const bgOf = el => { const st = []; for (let e = el; e; e = e.parentElement) { const c = rgba(getComputedStyle(e).backgroundColor); if (c[3] > 0) { st.push(c); if (c[3] >= .999) break; } }
            let base = [18, 18, 18, 1]; if (st.length && st[st.length - 1][3] >= .999) base = st.pop(); for (let i = st.length - 1; i >= 0; i--) base = over(st[i], base); return base; };
          const lum = c => { const f = v => { v /= 255; return v <= .03928 ? v / 12.92 : Math.pow((v + .055) / 1.055, 2.4); }; return .2126 * f(c[0]) + .7152 * f(c[1]) + .0722 * f(c[2]); };
          const ratio = (a, b) => { const l1 = lum(a), l2 = lum(b); return (Math.max(l1, l2) + .05) / (Math.min(l1, l2) + .05); };
          const visible = e => { const r = e.getBoundingClientRect(); if (r.width < 1 || r.height < 1) return false; for (let x = e; x; x = x.parentElement) { const s = getComputedStyle(x); if (s.display === 'none' || s.visibility === 'hidden' || +s.opacity === 0) return false; } return true; };
          const tagOf = e => e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + (typeof e.className === 'string' && e.className ? '.' + e.className.trim().split(/\s+/).join('.') : '');
          const root = window.__auditRoot ? document.querySelector(window.__auditRoot) : document.body, rows = [];
          const scope = window.__auditSel ? [...document.querySelectorAll(window.__auditSel)].flatMap(n => [n, ...n.querySelectorAll('*')]) : [...root.querySelectorAll('*')];
          for (const e of scope) {
            if (e.closest('script,style,svg,#tip,.tip,.toast,.cs-tip')) continue;
            const own = [...e.childNodes].some(n => n.nodeType === 3 && n.textContent.trim());
            const isInput = e.matches('input:not([type=checkbox]):not([type=radio]):not([type=range]):not([type=color]):not([type=file]),select,textarea');
            if (!own && !isInput) continue; if (!visible(e)) continue; if (e.closest(':disabled,[aria-disabled="true"]')) continue;
            const s = getComputedStyle(e), bg = bgOf(e); let fg = rgba(s.color), op = 1; for (let x = e; x; x = x.parentElement) op *= +getComputedStyle(x).opacity; fg = [fg[0], fg[1], fg[2], fg[3] * op];
            const size = parseFloat(s.fontSize), big = size >= 24 || (size >= 18.66 && +s.fontWeight >= 700);
            rows.push({ t: (own ? [...e.childNodes].filter(n => n.nodeType === 3).map(n => n.textContent).join(' ') : e.value || e.placeholder || '').trim().slice(0, 24), r: Math.round(ratio(over(fg, bg), bg) * 100) / 100, need: big ? 3 : 4.5, tag: tagOf(e) });
          }
          const icons = [];
          for (const e of scope) { if (!e.matches('button,.info,[role=button],.cs-i') || !visible(e) || e.closest(':disabled')) continue; if (e.textContent.trim() && !e.matches('.cs-i') || (!e.querySelector('svg') && !e.matches('.cs-i'))) continue; const s = getComputedStyle(e), bg = bgOf(e); icons.push({ r: Math.round(ratio(over(rgba(s.color), bg), bg) * 100) / 100, tag: tagOf(e) }); }
          const fails = rows.filter(x => x.r < x.need), iconFails = icons.filter(x => x.r < 3), infos = scope.filter(e => e.matches('.info[data-tip],.cs-i[data-tip]'));
          return { texts: rows.length, min: rows.reduce((m, x) => Math.min(m, x.r), 99), failCount: fails.length, fails: fails.slice(0, 12), icons: icons.length, iconMin: icons.reduce((m, x) => Math.min(m, x.r), 99), iconFails: iconFails.slice(0, 8),
            hint: scope.filter(e => e.matches('.hint')).length, dot: (window.__auditSel ? scope.map(e => e.textContent).join('') : document.documentElement.innerHTML).split('●').length - 1, infos: infos.length, infoEmpty: infos.filter(i => !i.dataset.tip.trim()).length,
            primary: scope.filter(e => e.matches('.primary') && visible(e)).length, overflowX: document.documentElement.scrollWidth > innerWidth + 1 }; })()
        """;

    static async Task<bool> ActiveDiffers(EditorForm f, string selector)
    {
        await Cdp(f, "DOM.enable"); await Cdp(f, "CSS.enable"); await Cdp(f, "DOM.getDocument", new JsonObject { ["depth"] = -1, ["pierce"] = true });
        var find = $"document.querySelector({Q(selector)})"; if (Scope.TryGetValue(f, out var view)) find = $"{FrameOf(view)}.{find}"; // 안쪽 화면 요소는 객체로 찾아 노드 번호를 받는다
        var obj = (string)(await Cdp(f, "Runtime.evaluate", new JsonObject { ["expression"] = find }))["result"]?["objectId"]; if (obj == null) return false;
        int id = (await Cdp(f, "DOM.requestNode", new JsonObject { ["objectId"] = obj }))["nodeId"].GetValue<int>(); if (id == 0) return false;
        string read = $"(() => {{ const s = getComputedStyle(document.querySelector({Q(selector)})); return [s.backgroundColor, s.transform, s.boxShadow, s.filter, s.color, s.borderTopColor, s.scale, s.translate].join('|'); }})()";
        var before = Sn(await Js(f, read));
        await Cdp(f, "CSS.forcePseudoState", new JsonObject { ["nodeId"] = id, ["forcedPseudoClasses"] = new JsonArray("active") }); await Wait(400);
        var after = Sn(await Js(f, read));
        await Cdp(f, "CSS.forcePseudoState", new JsonObject { ["nodeId"] = id, ["forcedPseudoClasses"] = new JsonArray() });
        return before != after;
    }
    static async Task<JsonNode> TipCheck(EditorForm f, string name)
    {
        var r = await Js(f, """
            (async () => { const i = [...document.querySelectorAll('.info[data-tip]')].find(e => e.getBoundingClientRect().width > 0); if (!i) return { none: true };
              i.scrollIntoView({ block: 'center' }); await new Promise(r => setTimeout(r, 150));
              i.dispatchEvent(new PointerEvent('pointerover', { bubbles: true, pointerType: 'mouse' })); await new Promise(r => setTimeout(r, 950));
              const t = document.getElementById('tip'), s = t ? getComputedStyle(t) : null, b = t ? t.getBoundingClientRect() : null;
              return { open: !!t && t.hasAttribute('data-open'), same: !!t && t.textContent === i.dataset.tip, opacity: s && s.opacity, inView: !!b && b.left >= 0 && b.top >= 0 && b.right <= innerWidth && b.bottom <= innerHeight && b.width > 20, text: t && t.textContent, lines: b ? Math.round(b.height) : 0 }; })()
            """);
        await Shot(f, name + "-tip");
        await Js(f, "document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))");
        return r;
    }
    static async Task AuditPage(EditorForm f, string name, string activeSelector)
    {
        await Wait(700);
        await Shot(f, name);
        var a = await Js(f, Audit);
        Note("audit-" + name, a);
        Check($"{name}: 글자 명암비 4.5:1(큰 글자 3:1) 미달 0건", Dn(a["failCount"]) == 0 && Dn(a["texts"]) > 3, $"글자 {a["texts"]}개, 최저 {a["min"]}:1, 미달 {a["fails"]?.ToJsonString()}");
        Check($"{name}: 아이콘·ⓘ 명암비 3:1 미달 0건", a["iconFails"].AsArray().Count == 0, $"아이콘 {a["icons"]}개, 최저 {a["iconMin"]}:1 {a["iconFails"].ToJsonString()}");
        Check($"{name}: .hint 0건 · 상태 점 ● 0건", Dn(a["hint"]) == 0 && Dn(a["dot"]) == 0, $".hint {a["hint"]}, ● {a["dot"]}");
        Check($"{name}: 강조 버튼 1개 이하 · 가로 넘침 없음", Dn(a["primary"]) <= 1 && !B(a["overflowX"]), $"primary {a["primary"]}");
        var tip = await TipCheck(f, name);
        Check($"{name}: ⓘ에 마우스를 올리면 말풍선", Dn(a["infos"]) > 0 && Dn(a["infoEmpty"]) == 0 && B(tip["open"]) && B(tip["same"]) && B(tip["inView"]) && Sn(tip["opacity"]) == "1", $"ⓘ {a["infos"]}개 · {tip.ToJsonString()}");
        Check($"{name}: 버튼을 누르는 동안(:active) 모양이 바뀜", await ActiveDiffers(f, activeSelector), activeSelector);
        var pu = await Js(f, PurpleScan); var pp = await PurplePixels(f, await TextlessShot(f, name + "-textless"));
        Note("purple-" + name, pu);
        Check($"{name}: CUI 색만 씀(보라·그라데이션·글로우·●·컬러 이모지 0건, 화면 보라 픽셀 0)", Dn(pu["bad"]) == 0 && Dn(pu["grad"]) == 0 && Dn(pu["glow"]) == 0 && Dn(pu["dots"]) == 0 && Dn(pu["emoji"]) == 0 && pp.purple == 0,
            $"색 {pu["bad"]} 그라데이션 {pu["grad"]} 글로우 {pu["glow"]} ● {pu["dots"]} 이모지 {pu["emoji"]} 픽셀 {pp.purple}/{pp.total} {pu["badList"]?.ToJsonString()} {pu["gradList"]?.ToJsonString()} {pu["emojiList"]?.ToJsonString()}");
    }

    /// <summary>새 화면(런처·설정·편집 창) UI 점검 + 편집 창 동작, 편집기에 추가한 칸 점검</summary>
    static async Task UiAudit()
    {
        UseTestFolders();
        // 최근 항목이 있는 상태로 본다
        var img = Path.Combine(Store.DataDir, "history", "cap-sample.png"); Directory.CreateDirectory(Path.GetDirectoryName(img));
        using (var b = PatternForm.Make(800, 500)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        Store.AddRecent("capture", img);

        ToastEdit(img);
        var la = await OpenReady("launcher");
        await AuditPage(la, "launcher", "[data-cap]");
        await HierCheck(la, "실행 창", needPrimary: true, disable: "[data-cap=region]");
        var lsize = await Js(la, "({ body: document.body.offsetHeight, inner: innerHeight, w: innerWidth, caps: [...document.querySelectorAll('[data-cap]')].map(b => b.dataset.cap).join(','), recs: [...document.querySelectorAll('[data-rec]')].map(b => b.dataset.rec).join(','), hk: [...document.querySelectorAll('[data-hk]')].map(e => e.textContent).join(','), recent: document.querySelectorAll('#recent li').length, ver: document.querySelector('#ver').textContent })");
        Check("런처: 창 높이가 내용에 맞음 · 캡처 5종 · 녹화 2종 · 단축키 표시", Math.Abs(Dn(lsize["body"]) - Dn(lsize["inner"])) <= 2 && Sn(lsize["caps"]).Split(',').Length == 5 && Sn(lsize["recs"]) == "gif,mp4" && Sn(lsize["hk"]).Contains("Ctrl+Shift+1") && Dn(lsize["recent"]) == 1 && Sn(lsize["ver"]).Contains(Program.Version), lsize);
        await RecentEdit(la, img);
        var wa = App.TargetScreen().WorkingArea;
        Check("런처: 오른쪽 아래 자리", la.Right <= wa.Right && la.Bottom <= wa.Bottom && la.Right > wa.Right - 40 && la.Bottom > wa.Bottom - 40 && la.TopMost, la.Bounds.ToString());
        la.Close();

        var se = await OpenReady("settings");
        await Js(se, "settingsTest.reload()");
        await AuditPage(se, "settings", "#recheck");
        await HierCheck(se, "설정");
        await Js(se, "window.scrollTo(0, document.body.scrollHeight)"); await Wait(300); await Shot(se, "settings-bottom");
        se.Close();

        var mx = await OpenReady("mux");
        await AuditPage(mx, "mux", "#videoBtn");
        await HierCheck(mx, "오디오 합성(불러오기 전)");
        mx.Close();

        var an = await OpenReady("annotate", img);
        await Js(an, "annotateTest.ready");
        await AuditPage(an, "annotate", "[data-tool=rect]");
        await HierCheck(an, "편집 창", disable: "#copy");
        await ToolTips(an);
        var t = await Js(an, """
            (async () => { await annotateTest.ready; const T = annotateTest, s0 = T.state();
              T.draw('rect', 50, 50, 200, 150); T.draw('ellipse', 220, 60, 320, 140); T.draw('arrow', 60, 200, 260, 260); T.draw('highlight', 60, 300, 300, 300); T.draw('pen', 60, 340, 300, 380);
              T.number(400, 100); T.number(450, 100); T.number(500, 100); T.text(400, 200, '편집 글자'); T.draw('mosaic', 500, 250, 640, 350); T.draw('blur', 500, 370, 640, 450);
              const s1 = T.state(); T.undo(); T.undo(); const s2 = T.state(); T.redo(); T.redo(); const s3 = T.state();
              const b1 = await T.exportBlob(), bm1 = await createImageBitmap(b1);
              // 내보낸 그림에 실제로 그려졌는가: 사각형 테두리 자리 · 모자이크 자리의 픽셀이 원본과 다름
              const c = document.createElement('canvas'); c.width = bm1.width; c.height = bm1.height; const x = c.getContext('2d'); x.drawImage(bm1, 0, 0);
              const src = new Image(); src.src = (await capStudio.getInit()).image; await src.decode(); const c0 = document.createElement('canvas'); c0.width = src.width; c0.height = src.height; const x0 = c0.getContext('2d'); x0.drawImage(src, 0, 0);
              const diff = (px, py, w, h) => { const a = x.getImageData(px, py, w, h).data, b = x0.getImageData(px, py, w, h).data; let n = 0; for (let i = 0; i < a.length; i += 4) if (a[i] !== b[i] || a[i + 1] !== b[i + 1] || a[i + 2] !== b[i + 2]) n++; return n; };
              const d = { edge: diff(48, 60, 6, 60), mosaic: diff(520, 270, 80, 60), blur: diff(520, 390, 80, 40), clean: diff(700, 20, 60, 20) };
              T.draw('crop', 100, 100, 500, 400); const s4 = T.state(); const b2 = await T.exportBlob(), bm2 = await createImageBitmap(b2); T.undo(); const s5 = T.state();
              T.redo();
              return { s0, s1, s2, s3, s4, s5, d, e1: [bm1.width, bm1.height, b1.type].join(','), e2: [bm2.width, bm2.height].join(',') }; })()
            """);
        Check("편집 창: 도형·화살표·형광펜·볼펜·번호·텍스트·모자이크·블러 그리기", Dn(t["s0"]["width"]) == 800 && Dn(t["s0"]["shapes"]) == 0 && Dn(t["s1"]["shapes"]) >= 9 && t["s1"]["numbers"].ToJsonString() == "[1,2,3]" && Dn(t["d"]["edge"]) > 0 && Dn(t["d"]["mosaic"]) > 1000 && Dn(t["d"]["blur"]) > 500 && Dn(t["d"]["clean"]) == 0, $"{t["s1"].ToJsonString()} {t["d"].ToJsonString()}");
        Check("편집 창: 실행 취소·다시 실행", B(t["s2"]["canRedo"]) && t["s3"].ToJsonString() == t["s1"].ToJsonString(), $"{t["s2"].ToJsonString()}");
        Check("편집 창: 자르기(400×300) · 자르기 취소 · 원본 해상도 PNG 내보내기", Sn(t["e1"]) == "800,500,image/png" && Sn(t["e2"]) == "400,300" && Dn(t["s4"]["width"]) == 400 && Dn(t["s5"]["width"]) == 800, $"{t["e1"]} → {t["e2"]}");
        // 복사 · 저장 · 다른 이름 저장 · 핀 → 프로그램까지
        await Js(an, "document.getElementById('copy').click()"); await Until(() => Calls("copyImageToClipboard") == 1, 5000);
        Check("편집 창 복사 → 클립보드", Clip.Last == "image:400x300", Clip.Last);
        int n0 = Directory.GetFiles(Store.CaptureFolder(), "*.png").Length;
        await Js(an, "document.getElementById('save').click()"); await Until(() => Directory.GetFiles(Store.CaptureFolder(), "*.png").Length == n0 + 1, 5000);
        var savedPng = Newest(Store.CaptureFolder(), "*.png"); Size ssz = Size.Empty; if (savedPng != null) { using var sb = new Bitmap(savedPng); ssz = sb.Size; }
        Check("편집 창 저장 → 캡처 폴더 PNG(400×300)", Directory.GetFiles(Store.CaptureFolder(), "*.png").Length == n0 + 1 && ssz == new Size(400, 300), $"{savedPng} {ssz}");
        var asPath = Path.Combine(Store.DataDir, "out", "다른이름.png"); Dialogs.TestAnswers.Enqueue(asPath);
        await Js(an, "document.getElementById('saveAs').click()"); await Until(() => File.Exists(asPath), 5000);
        Check("편집 창 다른 이름으로 저장", File.Exists(asPath), asPath);
        await Js(an, "__until(() => !document.getElementById('pin').disabled, 5000)"); await Js(an, "document.getElementById('pin').click()"); await Until(() => PinForm.Open.Count == 1, 5000);
        Check("편집 창 핀 고정 → 항상 위 창", PinForm.Open.Count == 1 && PinForm.Open[0].ClientSize == new Size(402, 302), PinForm.Open.FirstOrDefault()?.Bounds.ToString());
        foreach (var p in PinForm.Open.ToArray()) p.Close();
        await Shot(an, "annotate-drawn");
        an.Close();

        // ---- 편집기에 추가한 칸(원본 화면은 그대로 두고 새로 넣은 것만 본다) ----
        var ed = await OpenReady("editor");
        await LoadSample(ed); await Wait(500);
        await Js(ed, "window.__auditSel = '#csGifBox, #csCropRow, #csCutRow, #csDoneRow'");
        // 추가 칸은 인스펙터 탭(편집: 영역 자르기, 내보내기: GIF 엔진·용량)과 타임라인 '중간 삭제' 줄(항목 471부터 누르면 열리는 서랍)에 있다
        await Js(ed, "csLayout.select('edit'); csLayout.setCutOpen(true)"); await Wait(450); var ea = await Js(ed, Audit); Note("audit-editor-added", ea);
        await Js(ed, "csLayout.setCutOpen(false); csLayout.select('export')"); await Wait(300); var eb = await Js(ed, Audit); Note("audit-editor-added-export", eb);
        await Js(ed, "csLayout.select('edit')");
        Check("편집기 추가 칸: 글자 명암비 미달 0건 · .hint 0건 · ● 0건", Dn(ea["failCount"]) + Dn(eb["failCount"]) == 0 && Dn(ea["hint"]) + Dn(eb["hint"]) == 0 && Dn(ea["dot"]) + Dn(eb["dot"]) == 0 && Dn(ea["texts"]) + Dn(eb["texts"]) >= 8, $"글자 {ea["texts"]}+{eb["texts"]}개, 최저 {ea["min"]}·{eb["min"]}:1 {ea["fails"]?.ToJsonString()} {eb["fails"]?.ToJsonString()}");
        Check("편집기 추가 칸: ⓘ 명암비 3:1 이상", ea["iconFails"].AsArray().Count == 0 && Dn(ea["infos"]) == 4, $"ⓘ {ea["infos"]}개, 최저 {ea["iconMin"]}:1");
        var etip = await Js(ed, """
            (async () => { const i = document.querySelector('#csCropRow .cs-i'); i.scrollIntoView({ block: 'center' }); await new Promise(r => setTimeout(r, 150)); i.dispatchEvent(new MouseEvent('mouseenter')); await new Promise(r => setTimeout(r, 700));
              const t = document.querySelector('.cs-tip'), b = t.getBoundingClientRect(); return { open: t.classList.contains('on'), same: t.textContent === i.dataset.tip, inView: b.left >= 0 && b.top >= 0 && b.right <= innerWidth && b.bottom <= innerHeight, opacity: getComputedStyle(t).opacity }; })()
            """);
        await Shot(ed, "editor-added-tip");
        Check("편집기 추가 칸: ⓘ 말풍선", B(etip["open"]) && B(etip["same"]) && B(etip["inView"]) && Sn(etip["opacity"]) == "1", etip);
        await Js(ed, "document.querySelector('#csCropRow .cs-i').dispatchEvent(new MouseEvent('mouseleave')); capStudioExt.startCrop(); window.scrollTo(0, 0)"); await Wait(400); await Shot(ed, "editor-crop");
        await Js(ed, "capStudioExt.endCrop(); csLayout.select('export'); document.getElementById('gifSettingsPanel').scrollIntoView()"); await Wait(300); await Shot(ed, "editor-gif-panel");
        ed.Close();
    }

    /// <summary>런처·설정 화면에서 누른 것이 프로그램까지 가는가: 캡처·녹화 시작, 창 열기, 설정 저장, 단축키 충돌 표시, 폴더, 자동 실행, 업데이트 확인</summary>
    static async Task Flows()
    {
        UseTestFolders();
        var se = await OpenReady("settings");
        var ready = await Js(se, "(async () => { await settingsTest.reload(); return { rows: [...document.querySelectorAll('#readyRows tr')].map(r => r.textContent.trim()), hk: [...document.querySelectorAll('#hkRows .hk')].map(b => b.textContent), ver: document.querySelector('#appVer').textContent, data: document.querySelector('#dataDir').textContent, ff: document.querySelector('#ffWhere').textContent + ' ' + document.querySelector('#ffVer').textContent, folders: [...document.querySelectorAll('#folderRows .path')].map(e => e.textContent) }; })()");
        Check("설정: 준비 상태 4줄(WebView2 · FFmpeg · 저장 폴더 · 단축키)", ready["rows"].AsArray().Count == 4 && Sn(ready["rows"][0]).Contains("WebView2") && Sn(ready["rows"][1]).Contains("FFmpeg") && Sn(ready["rows"][2]).Contains("쓰기 가능") && Sn(ready["rows"][3]).Contains("4개 등록"), ready["rows"]);
        Check("설정: 기본 단축키 Ctrl+Shift+1~4, 버전·데이터 폴더 표시", string.Join("|", ready["hk"].AsArray().Select(Sn)) == "Ctrl+Shift+1|Ctrl+Shift+2|Ctrl+Shift+3|Ctrl+Shift+4|없음|없음" && Sn(ready["ver"]) == Program.Version && PathGuard.Same(Sn(ready["data"]), Store.DataDir), $"{ready["hk"].ToJsonString()} {ready["ver"]}");
        Check("설정: 첫 점검 뒤 '준비 점검함' 기록", Store.S.readinessDone);

        // 선택 칸·숫자·체크
        var opt = await Js(se, """
            (async () => { const wait = ms => new Promise(r => setTimeout(r, ms));
              document.querySelector('.seg[data-key=afterCapture] [data-val=annotate]').click(); document.querySelector('.seg[data-key=afterRecord] [data-val=save]').click();
              const num = (id, val) => { const e = document.getElementById(id); e.value = val; e.dispatchEvent(new Event('change', { bubbles: true })); };
              num('gifFps', '20'); num('mp4Fps', '99'); num('fixedW', '400'); num('fixedH', '300');
              document.getElementById('recordAudio').click(); document.getElementById('recordCursor').click(); await wait(900);
              return { mp4: document.getElementById('mp4Fps').value, pressed: document.querySelector('.seg[data-key=afterCapture] [aria-pressed=true]').dataset.val }; })()
            """);
        var s = Store.S;
        Check("설정 변경이 저장됨(캡처·녹화 뒤 동작, FPS, 고정 크기, 소리·커서)", s.afterCapture == "annotate" && s.afterRecord == "save" && s.gifFps == 20 && s.mp4Fps == 60 && s.fixedW == 400 && s.fixedH == 300 && !s.recordAudio && !s.recordCursor && Sn(opt["mp4"]) == "60", $"{s.afterCapture} {s.afterRecord} {s.gifFps} {s.mp4Fps} {s.fixedW}x{s.fixedH} {s.recordAudio} {s.recordCursor}");
        var disk = JsonNode.Parse(File.ReadAllText(Path.Combine(Store.DataDir, "settings.json")));
        Check("settings.json에 기록됨", Sn(disk["afterCapture"]) == "annotate" && Dn(disk["gifFps"]) == 20, disk["afterCapture"]);

        // 단축키: 키 입력으로 바꾸기 · 같은 단축키 충돌 · 해제 · 잘못된 값
        var hk = await Js(se, """
            (async () => { const wait = ms => new Promise(r => setTimeout(r, ms)); const fields = [...document.querySelectorAll('#hkRows .hk')];
              const press = (i, init) => { fields[i].click(); document.dispatchEvent(new KeyboardEvent('keydown', Object.assign({ bubbles: true, cancelable: true }, init))); };
              press(4, { code: 'KeyQ', key: 'q', ctrlKey: true, altKey: true }); await wait(700); const a = fields[4].textContent;
              press(5, { code: 'Digit1', key: '1', ctrlKey: true, shiftKey: true }); await wait(900);
              const err = [...document.querySelectorAll('#hkRows .err')].filter(e => !e.hidden).map(e => e.textContent), row = [...document.querySelectorAll('#readyRows tr')].map(r => r.textContent.trim())[3];
              document.querySelectorAll('#hkRows .row')[5].querySelector('.act button').click(); await wait(900);
              const errAfter = [...document.querySelectorAll('#hkRows .err')].filter(e => !e.hidden).length, cleared = fields[5].textContent;
              const bad = await capStudio.saveSettings({ hotkeys: { gif: 'Banana' } }).then(() => 'ok', e => e.message);
              return { a, err, row, errAfter, cleared, bad }; })()
            """);
        Check("단축키: 키 입력으로 지정(Ctrl+Alt+Q)", Sn(hk["a"]) == "Ctrl+Alt+Q" && Store.S.Hotkey("full") == "Ctrl+Alt+Q", hk["a"]);
        Check("단축키: 같은 조합이면 그 줄에 이유 표시 + 준비 상태에 충돌", hk["err"].AsArray().Count == 1 && Sn(hk["err"][0]).Contains("같은 단축키") && Sn(hk["row"]).Contains("1개 충돌"), $"{hk["err"].ToJsonString()} {hk["row"]}");
        Check("단축키: 해제하면 오류 줄 사라짐 · 잘못된 값 거절", Dn(hk["errAfter"]) == 0 && Sn(hk["cleared"]) == "없음" && Sn(hk["bad"]).Contains("형식"), $"{hk["cleared"]} {hk["bad"]}");

        // 폴더 변경·해제
        var newDir = Path.Combine(Store.DataDir, "out", "바꾼 폴더"); Directory.CreateDirectory(newDir); Dialogs.TestAnswers.Enqueue(newDir);
        var fo = await Js(se, """
            (async () => { const wait = ms => new Promise(r => setTimeout(r, ms)); const row0 = () => document.querySelectorAll('#folderRows .row')[0], btn = i => row0().querySelector(i ? '[data-act=clear]' : '[data-act=pick]');
              btn(0).click(); await wait(1200); const a = row0().querySelector('.path').textContent; btn(1).click(); await wait(1200);
              return { a, b: row0().querySelector('.path').textContent, dflt: !row0().querySelector('.dflt').hidden }; })()
            """);
        Check("저장 폴더: 변경 → 해제(기본 위치)", PathGuard.Same(Sn(fo["a"]), newDir) && B(fo["dflt"]) && Store.Folders()["capture"] == "", fo);
        int blockedWas = EditorForm.BlockedNavigations;
        var sec = await Js(se, $$"""
            (async () => { const wait = ms => new Promise(r => setTimeout(r, ms)); const out = {};
              location.href = 'https://example.com/'; await wait(800); out.host = location.host;
              try { out.get = (await fetch('/__bridge/getSettings')).status; } catch (e) { out.get = String(e); }
              try { await capStudio.openPath({{Q(Environment.ProcessPath)}}); out.exe = 'opened'; } catch (e) { out.exe = e.message; }
              const s = await capStudio.saveSettings({ settings: { ffmpegPath: 'C:/Windows/System32/calc.exe' } }); out.ff = s.settings.ffmpegPath;
              return out; })()
            """);
        Check("보안: 다른 주소로 화면 이동 막음 · 브리지는 우리 화면의 POST만 · 실행 파일은 안 엶 · FFmpeg 경로는 파일 선택으로만", Sn(sec["host"]) == "app.capstudio.local" && EditorForm.BlockedNavigations == blockedWas + 1 && Dn(sec["get"]) == 403 && Sn(sec["exe"]).Contains("형식") && Sn(sec["ff"]) == "", sec);
        // 파일로 받기(저장 폴더를 정하지 않은 GIF·프로젝트 백업이 쓰는 길): 이동 잠금이 이 길을 막지 않는다
        var dlDir = Path.Combine(Store.DataDir, "downloads"); var dlFile = Path.Combine(dlDir, "capstudio-download-test.txt");
        try { File.Delete(dlFile); } catch { }
        await Js(se, "(() => { const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob(['capstudio download'], { type: 'text/plain' })); a.download = 'capstudio-download-test.txt'; document.body.appendChild(a); a.click(); a.remove(); return 1; })()");
        bool got = await Until(() => File.Exists(dlFile) && new FileInfo(dlFile).Length == 18, 8000);
        Check("파일로 받기(a.download)는 화면 이동 잠금에 막히지 않음", got && EditorForm.BlockedNavigations == blockedWas + 1, $"{got} 막은 횟수 {EditorForm.BlockedNavigations - blockedWas}");
        // 쓸 수 없는 폴더(제어된 폴더 액세스 등): 앱 폴더로 대신 저장하고 준비 상태에 알린다
        Store.SetFolder("capture", Path.Combine(Store.DataDir, "settings.json", "sub"));
        var fbDir = Store.FolderFor("capture", out var fbUsed); var rd = await App.Readiness();
        var blockedUi = await Js(se, "(async () => { await settingsTest.reload(); const r = document.querySelectorAll('#folderRows .row'); return [...r].map(x => !x.querySelector('.st.warn').hidden).join(','); })()");
        Check("저장 폴더에 쓸 수 없으면 앱 폴더에 대신 저장 + 준비 상태·설정에 표시", fbUsed && PathGuard.Same(fbDir, Path.Combine(Store.DataDir, "saved", "capture")) && rd["items"][2]["ok"].GetValue<bool>() == false && Sn(blockedUi).Contains("true"), $"{fbDir} · {rd["items"][2]["state"]} · {blockedUi}");
        Store.SetFolder("capture", ""); await Js(se, "settingsTest.reload()");
        UseTestFolders();

        // 자동 실행(시험용 레지스트리 자리) · 업데이트 확인 · 데이터 폴더 열기
        var au = await Js(se, "(async () => { const wait = ms => new Promise(r => setTimeout(r, ms)); const c = document.getElementById('autoStart'); c.click(); await wait(700); return c.checked; })()");
        string runValue; using (var k = Registry.CurrentUser.OpenSubKey(@"Software\CapStudio-Test\Run")) runValue = k?.GetValue("CapStudio") as string;
        Check("Windows 시작 시 실행: 켜면 등록(--minimized)", B(au) && runValue != null && runValue.Contains("CapStudio.exe") && runValue.EndsWith("--minimized") && App.AutoStart(), runValue);
        await Js(se, "(async () => { document.getElementById('autoStart').click(); await new Promise(r => setTimeout(r, 700)); })()");
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\CapStudio-Test\Run")) Check("자동 실행: 끄면 등록 삭제", k?.GetValue("CapStudio") == null && !App.AutoStart());
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\CapStudio-Test", false); } catch { }
        var up = await Js(se, "(async () => { document.getElementById('updCheck').click(); await new Promise(r => setTimeout(r, 900)); const a = document.getElementById('updState').textContent; document.getElementById('dataOpen').click(); await new Promise(r => setTimeout(r, 400)); return a; })()");
        Check("업데이트: 개발본 상태 표시 · 데이터 폴더 열기 호출", Sn(up).Contains("개발본") && Calls("showInFolder") == 1, up);
        se.Close();

        // ---- 런처 → 프로그램 ----
        Store.S.afterCapture = "popup"; Store.S.afterRecord = "editor"; Store.Save();
        var la = await OpenReady("launcher");
        await Js(la, "document.querySelector('[data-cap=region]').click()");
        var ov = await WaitOverlay(5000);
        Check("런처 영역 캡처: 런처가 닫힌 뒤 오버레이", ov != null && ov.Mode == "region" && (App.Tray.Launcher == null || App.Tray.Launcher.IsDisposed) && Calls("startCapture") == 1, ov?.Mode);
        ov?.Cancel(); await Wait(300);
        la = await OpenReady("launcher");
        await Js(la, "(() => { document.querySelector('#delay [data-delay=\"3\"]').click(); document.querySelector('[data-cap=fixed]').click(); })()");
        await Wait(700); bool counting = Application.OpenForms.OfType<Countdown>().Any();
        ov = await WaitOverlay(7000);
        Check("런처 지연 3초 + 고정 크기 캡처", counting && ov != null && ov.Mode == "fixed", ov?.Mode);
        ov?.Cancel(); await Wait(300);
        la = await OpenReady("launcher");
        var keep = Sn(await Js(la, "document.querySelector('#delay [aria-pressed=true]').dataset.delay"));
        await Js(la, "(() => { document.querySelector('#delay [data-delay=\"0\"]').click(); document.querySelector('[data-rec=mp4]').click(); })()");
        ov = await WaitOverlay(5000);
        Check("런처 MP4 녹화: 영역 고르기 오버레이 · 지연 선택 기억", ov != null && ov.Mode == "record" && keep == "3" && Calls("startRecord") == 1, $"{ov?.Mode} 지연 {keep}");
        if (ov != null)
        {
            var scr = App.TargetScreen().Bounds; Drag(ov, new Rectangle(scr.X + 200, scr.Y + 200, 320, 200));
            await Until(() => RecordReady.Current != null, 3000); await Wait(500);
            var rr = RecordReady.Current; var rn = string.Join(",", rr?.ButtonNames() ?? Array.Empty<string>());
            Check("런처 MP4: 영역 지정 뒤 녹화 대기(녹화 시작·소리·다시 지정·취소), 녹화는 안 함", rr != null && rr.Kind == "mp4" && Recorder.Current == null && rn.StartsWith("녹화 시작,소리 ") && rn.EndsWith(",다시 지정,취소"), rn);
            rr?.Press("취소"); await Wait(300);
            Check("녹화 대기 취소: 대기 바·테두리 닫힘", RecordReady.Current == null && Recorder.Current == null && !Application.OpenForms.OfType<RegionFrame>().Any());
        }
        la = await OpenReady("launcher");
        string laEdName = Sn(await Js(la, "document.querySelector('#openEditor').textContent.trim()"));
        await Js(la, "document.querySelector('#openEditor').click()");
        bool edOpen = await Until(() => App.Find("editor") != null, 5000);
        var edw = App.Find("editor"); if (edw != null) await Until(() => edw.Ready && edw.Text.Contains("영상·GIF 편집기"), 15000);
        Check("런처 '영상·GIF 편집기 열기' → 창 제목 '영상·GIF 편집기'", edOpen && laEdName == "영상·GIF 편집기 열기" && edw != null && edw.Text == "CapStudio · 영상·GIF 편집기" && (App.Tray.Launcher == null || App.Tray.Launcher.IsDisposed), $"{laEdName} · {edw?.Text}");
        App.Find("editor")?.Close();
        App.ToggleLauncher(); bool opened = App.Tray.Launcher != null; await Wait(300); App.ToggleLauncher(); await Wait(200);
        Check("트레이 클릭: 런처 열기 ↔ 닫기", opened && (App.Tray.Launcher == null || App.Tray.Launcher.IsDisposed));
        var menu = string.Join(",", App.Tray.Icon.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Select(i => i.Text));
        Check("트레이 메뉴: '영상·GIF 편집기'·'실행 창'·'앱 설정'", menu.Contains("GIF 녹화,MP4 녹화,영상·GIF 편집기,실행 창,앱 설정,"), menu);

        // ---- 첫 실행: 준비 상태(설정) 창을 닫으면 실행 창이 자동으로 열림 ----
        var fr = App.OpenFirstRun(); await Until(() => fr.Ready, 30000);
        bool laBefore = App.Tray.Launcher is { IsDisposed: false };
        fr.Close(); bool laAuto = await Until(() => App.Tray.Launcher is { IsDisposed: false }, 5000);
        Check("첫 실행: 앱 설정 화면만 보고 닫으면 실행 창 자동 열림", fr.Tab == "settings" && !laBefore && laAuto, $"닫기 전 {laBefore} 닫은 뒤 {laAuto}");
        App.Tray.Launcher?.Close(); await Wait(200);
    }

    /// <summary>전역 단축키: 실제 등록 · 다른 프로그램이 쓰는 조합 감지 · 눌림 → 오버레이</summary>
    static async Task HotkeyFlow()
    {
        UseTestFolders();
        // 흔히 안 쓰는 조합으로 실제 등록한다(사용자 단축키와 겹치지 않게)
        Program.NoHotkeys = false;
        Store.S.hotkeys["region"] = "Ctrl+Alt+Shift+F9"; Store.S.hotkeys["window"] = "Ctrl+Alt+Shift+F10"; Store.S.hotkeys["gif"] = "Ctrl+Alt+Shift+F11"; Store.S.hotkeys["mp4"] = ""; Store.S.hotkeys["full"] = ""; Store.S.hotkeys["last"] = "";
        // 다른 창이 먼저 잡은 조합(F10)은 등록에 실패해야 한다
        using var other = new HotkeyWindow();
        Hotkey.TryParse("Ctrl+Alt+Shift+F10", out uint mod, out uint vk);
        bool otherOk = W.RegisterHotKey(other.Handle, 99, mod, vk);
        App.Tray.RegisterHotkeys();
        var a = App.Tray.HotkeyState("region"); var b = App.Tray.HotkeyState("window");
        Check("단축키 실제 등록 성공", otherOk && a.ok, a.error);
        Check("이미 쓰는 조합은 실패로 표시(다른 프로그램이 사용 중)", !b.ok && b.error.Contains("사용 중"), b.error);
        var r = await App.Readiness();
        Check("준비 상태에 단축키 충돌 표시", Sn(r["items"][3]["state"]).Contains("1개 충돌") && !B(r["items"][3]["ok"]), r["items"][3]);
        // 설정에서 단축키를 입력받는 동안: 등록이 풀려 다른 창이 같은 조합을 잡을 수 있고, 끝나면 다시 등록된다
        Hotkey.TryParse("Ctrl+Alt+Shift+F9", out uint m9, out uint v9);
        bool heldBefore = !W.RegisterHotKey(other.Handle, 98, m9, v9);
        App.Tray.SuspendHotkeys(true); bool freed = W.RegisterHotKey(other.Handle, 98, m9, v9); W.UnregisterHotKey(other.Handle, 98);
        App.Tray.SuspendHotkeys(false);
        Check("단축키 입력 중에는 전역 단축키 잠시 해제, 끝나면 다시 등록", heldBefore && freed && App.Tray.HotkeyState("region").ok && !App.Tray.HotkeysSuspended, $"{heldBefore} {freed}");
        // 눌림: WM_HOTKEY를 받는 창에 그대로 보낸다(1번 = 영역 캡처)
        W.PostMessage(App.Tray.HotkeyHandle, 0x0312, new IntPtr(1), IntPtr.Zero);
        var ov = await WaitOverlay(3000);
        Check("단축키 눌림 → 영역 캡처 오버레이", ov != null && ov.Mode == "region" && ov.ShownMs is >= 0 and < 400, ov == null ? "없음" : $"{ov.ShownMs:F0}ms");
        ov?.Cancel(); await Wait(200);
        W.UnregisterHotKey(other.Handle, 99);
        Store.S.hotkeys.Clear(); App.Tray.RegisterHotkeys();
        Check("기본값으로 되돌리면 4개 등록", Settings.HotkeyDefs.Count(d => Store.S.Hotkey(d.id).Length > 0) == 4);
        Program.NoHotkeys = true; App.Tray.RegisterHotkeys();
    }

    /// <summary>실제 클립보드에 써 본다(들어 있던 내용은 끝나고 형식째 되돌린다): 그림 · 파일(CF_HDROP)</summary>
    static async Task ClipboardReal()
    {
        // 사용자 클립보드를 건드리는 시험: 들어 있던 글자(HTML·서식 포함)·그림·파일 목록을 형식마다 보관했다가 한꺼번에 되돌린다.
        // 글자만 되돌리면 웹·문서에서 복사한 내용의 서식(HTML Format)이 사라진다. 보관할 수 있는 형식이 하나도 없으면 아예 하지 않는다
        var keep = new DataObject(); var kept = new List<string>(); string oldText = null; Image oldImage = null; bool hadOther = false;
        try
        {
            var d = Clipboard.GetDataObject();
            if (d != null)
            {
                foreach (var f in new[] { DataFormats.UnicodeText, DataFormats.Html, DataFormats.Rtf })
                    if (d.GetDataPresent(f, false) && d.GetData(f, false) is string s && s.Length > 0) { keep.SetData(f, false, s); kept.Add(f); if (f == DataFormats.UnicodeText) oldText = s; }
                if (Clipboard.ContainsFileDropList()) { keep.SetFileDropList(Clipboard.GetFileDropList()); kept.Add(DataFormats.FileDrop); }
                if (Clipboard.ContainsImage() && (oldImage = Clipboard.GetImage()) != null) { keep.SetImage(oldImage); kept.Add(DataFormats.Bitmap); }
                hadOther = kept.Count == 0 && d.GetFormats(false).Length > 0;
            }
        }
        catch (Exception e) { hadOther = true; Note("clipboardError", e.GetType().Name + " " + e.Message); }
        Note("clipboardBefore", kept.Count > 0 ? string.Join(" · ", kept) : hadOther ? "다른 형식" : "비어 있음");
        if (hadOther) { Check("클립보드에 되돌릴 수 없는 내용이 있어 시험하지 않음", false, "나중에 다시 실행"); return; }
        using (var bmp = PatternForm.Make(120, 80)) { Clip.SetImage(bmp); }
        await Wait(100);
        using (var got = Clipboard.GetImage()) Check("그림 복사: 클립보드에 120×80 그림", got != null && got.Size == new Size(120, 80), got?.Size.ToString());
        await ClipPng();
        var file = Path.Combine(Store.DataDir, "clip-test.gif"); File.WriteAllBytes(file, new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a' });
        Clip.SetFile(file); await Wait(100);
        var list = Clipboard.GetFileDropList();
        Check("파일 복사: CF_HDROP에 파일 경로 1개", Clipboard.ContainsFileDropList() && list.Count == 1 && PathGuard.Same(list[0], file), list.Count > 0 ? list[0] : "없음");
        Clip.SetText("CapStudio 경로 복사"); await Wait(100);
        Check("글자 복사", Clipboard.GetText() == "CapStudio 경로 복사");
        // 되돌리기: 보관한 형식 전부를 한 번에 넣는다(copy=true라 이 프로그램이 꺼져도 남는다)
        string restoreError = null;
        for (int i = 0; i < 8; i++)
        {
            try { if (kept.Count > 0) Clipboard.SetDataObject(keep, true); else Clipboard.Clear(); restoreError = null; break; }
            catch (Exception e) { restoreError = e.Message; await Wait(60); }
        }
        await Wait(100);
        var back = Clipboard.GetDataObject();
        var lost = kept.Where(f => back == null || !back.GetDataPresent(f, false)).ToList();
        bool sameText = oldText == null || Clipboard.GetText() == oldText;
        Check("끝난 뒤 클립보드 되돌림(보관한 형식 전부·글자 같음)", restoreError == null && lost.Count == 0 && sameText && (kept.Count > 0 || back == null || back.GetFormats(false).Length == 0),
            restoreError ?? (lost.Count > 0 ? "사라진 형식: " + string.Join(", ", lost) : kept.Count > 0 ? string.Join(" · ", kept) : "비어 있음"));
        oldImage?.Dispose();
    }

    /// <summary>편집창을 닫고 1분 뒤 트레이 대기 메모리</summary>
    static async Task IdleMemory()
    {
        var me = Process.GetCurrentProcess();
        var f = await OpenReady("editor"); await LoadSample(f); await Wait(1500);
        int browser = (int)f.View.CoreWebView2.BrowserProcessId;
        me.Refresh(); long wsOpen = me.WorkingSet64;
        f.Close(); var sw = Stopwatch.StartNew();
        var samples = new JsonArray();
        while (sw.Elapsed.TotalSeconds < 62) { await Wait(10000); me.Refresh(); samples.Add($"{sw.Elapsed.TotalSeconds:F0}s {me.WorkingSet64 / 1048576.0:F1}MB"); }
        me.Refresh(); double ws = me.WorkingSet64 / 1048576.0, priv = me.PrivateMemorySize64 / 1048576.0;
        bool browserGone; try { using var p = Process.GetProcessById(browser); browserGone = p.HasExited; } catch { browserGone = true; }
        Note("idleMemory", new JsonObject { ["workingSetMb"] = Math.Round(ws, 1), ["privateBytesMb"] = Math.Round(priv, 1), ["editorOpenWorkingSetMb"] = Math.Round(wsOpen / 1048576.0, 1), ["samples"] = samples, ["threads"] = me.Threads.Count, ["managedMb"] = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1) });
        Check("편집창을 닫으면 WebView2 프로세스가 내려감", browserGone && EditorForm.Open.Count == 0, $"브라우저 PID {browser}");
        Check("목표: 편집창 닫고 1분 뒤 대기 메모리(작업 집합) 40MB 이하", ws <= 40, $"작업 집합 {ws:F1}MB, 커밋 {priv:F1}MB");
    }

    /// <summary>업데이트를 이 앱에 이은 부분: 개발본 상태, 다시 시작을 막는 이유, 적용 중 새 작업 차단. 다운로드·교체·되돌리기는 tools/update-check.mjs가 실제 꾸러미로 본다</summary>
    static async Task UpdateFlow()
    {
        string Try(Action a) { try { a(); return "ok"; } catch (Exception e) { return e.Message; } }
        async Task<string> Act(string act, string proxy = null) { try { await Updates.Handle(act, null, proxy, null); return "ok"; } catch (BridgeError e) { return e.Message; } }
        var st = await Updates.Handle("state", null, null, null);
        Check("개발본(꾸러미 파일 목록 없음)은 업데이트 미지원 · 안내 없음", !B(st["supported"]) && !B(st["banner"]) && Sn(st["current"]) == Program.Version, st);
        Check("준비된 것이 없으면 다시 시작·다운로드·파일 업데이트 거절", await Act("apply") == "준비된 업데이트 없음" && await Act("download") == "새 버전 없음" && (await Act("nope")).Contains("알 수 없는"), $"{await Act("apply")} · {await Act("download")}");
        var badProxy = await Act("settings", "htp:/x y"); Check("프록시 형식이 틀리면 저장 안 함", badProxy != "ok" && Sn((await Updates.Handle("state", null, null, null))["proxy"]) == "", badProxy);

        // 다시 시작을 막는 이유: 저장하지 않은 것이 있을 수 있는 창과 하는 일
        Check("하는 일이 없으면 이유 없음", Updates.Reason() == null, Updates.Reason());
        string r1; using (Busy.Enter("시험")) r1 = Updates.Hold(); Check("변환 중이면 교체를 시작하지 않음", r1 == "변환 중" && !Updates.Applying, r1);
        var img = Path.Combine(Store.DataDir, "pin.png"); using (var b = PatternForm.Make(300, 200)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        var an = await OpenReady("annotate", img); var r2 = Updates.Hold(); an.Close();
        await Until(() => App.Find("annotate") == null, 5000);
        var mu = await OpenReady("mux"); var r3 = Updates.Hold(); Updates.Release(); // 고른 파일이 없으면 막지 않음
        Dialogs.TestAnswers.Enqueue(Sample); await Js(mu, "document.getElementById('videoBtn').click()"); await Until(() => mu.Work != null, 5000); var r3b = Updates.Hold();
        mu.Close(); await Until(() => App.Find("editor") == null, 5000);
        var ed = await OpenReady("editor"); var e1 = Updates.Hold(); Updates.Release(); await LoadSample(ed); await Until(() => ed.Work != null, 5000); var e2 = Updates.Hold();
        await Js(ed, "removeScene(0)"); await Until(() => ed.Work == null, 5000); var e3 = Updates.Hold(); Updates.Release(); ed.Close(); await Until(() => App.Find("editor") == null, 5000);
        Check("통합 창: 영상도 고른 파일도 없으면 막지 않고, 영상을 불러왔거나 합성 파일을 골랐으면 그 이름으로 막음", r3 == null && r3b == "오디오 합성 작업 있음" && e1 == null && e2 == "편집 중인 영상 있음" && e3 == null && !Updates.Applying, $"{r3} · {r3b} · {e1} · {e2} · {e3}");
        App.Pin(PatternForm.Make(300, 200), null); var r4 = Updates.Hold(); foreach (var p in PinForm.Open.ToArray()) p.Close();
        Check("캡처 편집 창, 핀 고정이 있으면 그 이름으로 막음", r2 == "캡처 편집 창 열림" && r4 == "핀 고정 1개 열림" && !Updates.Applying, $"{r2} · {r4}");

        // 교체를 시작하면 새 작업을 받지 않고, 시작하지 못하면 다시 받음
        var se = await OpenReady("settings"); var r5 = Updates.Hold();
        App.StartCapture("full", 0); App.StartRecord("gif"); App.Pin(PatternForm.Make(30, 20), null);
        var open = Try(() => App.OpenWindow("editor", null)); var enter = Try(() => Busy.Enter("시험").Dispose());
        Check("적용 중: 캡처·녹화·핀·편집기·변환을 시작하지 않음(앱 설정 화면은 막지 않음)", r5 == null && Updates.Applying && !App.Capturing && RecordReady.Current == null && GifFloatSession.Current == null && PinForm.Open.Count == 0 && open.Contains("업데이트 적용 중") && enter.Contains("업데이트 적용 중"), $"{r5} · {open} · {enter}");
        bool locked = B(await JsIn(se, null, "__until(() => document.querySelector('.app').inert, 3000)".Replace("__until", FrameOf("settings") + ".__until")));
        Updates.Release(); await Wait(200); bool free = !B(await JsIn(se, null, "document.querySelector('.app').inert"));
        Check("적용 중에는 통합 창 조작을 막고, 시작하지 못하면 풀림", locked && free, $"{locked} {free}");
        Check("교체를 시작하지 못하면 다시 작업할 수 있음", !Updates.Applying && Try(() => Busy.Enter("시험").Dispose()) == "ok" && Updates.Reason() == null);
        Toast.CloseCurrent(); se.Close();
        Check("다시 켤 때 인자: 데이터 폴더를 지키고 시험·창 인자는 뺌", Program.RestartArgs() is var ra && ra.Contains("--data") && !ra.Contains("--test") && !ra.Contains("--open") && !ra.Contains("--minimized"), string.Join(" ", Program.RestartArgs()));
    }

    /// <summary>순수 계산 단위 시험: GIF 변환 인자·용량 재시도, 좌표, 경로 검사. 창을 띄우지 않는다</summary>
    static async Task Unit()
    {
        string Try(Action a) { try { a(); return "ok"; } catch (Exception e) { return e.Message; } }
        var j = new GifJob { Source = "in.mp4", Start = 1, End = 4.5, Speed = 2, Crop = new[] { 10, 20, 300, 200 }, Width = 640, Fps = 15, Output = "out.gif" };
        Check("GIF 필터 순서: 배속 → fps → 자르기 → 크기", GifPlan.Chain(j, 640, 15) == "setpts=PTS/2,fps=15,crop=300:200:10:20,scale=640:-1:flags=lanczos", GifPlan.Chain(j, 640, 15));
        var p1 = GifPlan.Pass1(j, 640, 15, "pal.png"); var p2 = GifPlan.Pass2(j, 640, 15, "pal.png", "out.gif");
        Check("1차 인자: 구간(-ss 1 -t 3.5) + palettegen", string.Join(" ", p1).Contains("-ss 1 -t 3.5 -i in.mp4") && p1.Any(x => x.EndsWith("palettegen=stats_mode=diff")) && p1[^1] == "pal.png", string.Join(" ", p1));
        Check("2차 인자: paletteuse + 무한 반복 + 출력", p2.Any(x => x.Contains("paletteuse=dither=sierra2_4a")) && string.Join(" ", p2).Contains("-loop 0 -f gif out.gif"), string.Join(" ", p2));
        var fr = new GifJob { FramesPattern = "f_%05d.png", Width = 320, Fps = 10, Loop = false, Output = "o.gif" };
        Check("프레임 묶음 입력: -framerate, 자르기·배속 필터 없음, 한 번만 재생", string.Join(" ", GifPlan.Pass2(fr, 320, 10, "p.png", "o.gif")).Contains("-framerate 10 -i f_%05d.png") && GifPlan.Chain(fr, 320, 10) == "scale=320:-1:flags=lanczos" && string.Join(" ", GifPlan.Pass2(fr, 320, 10, "p.png", "o.gif")).Contains("-loop -1"));
        Check("검사: 입력 둘 다·구간 거꾸로·배속·크기·fps·디더·자르기·용량", new[] {
            Try(() => GifPlan.Validate(new GifJob { Source = "a", FramesPattern = "b", End = 1 })), Try(() => GifPlan.Validate(new GifJob { Source = "a", Start = 3, End = 2 })),
            Try(() => GifPlan.Validate(new GifJob { Source = "a", End = 1, Speed = 9 })), Try(() => GifPlan.Validate(new GifJob { Source = "a", End = 1, Width = 4 })),
            Try(() => GifPlan.Validate(new GifJob { Source = "a", End = 1, Fps = 0 })), Try(() => GifPlan.Validate(new GifJob { Source = "a", End = 1, Dither = "x" })),
            Try(() => GifPlan.Validate(new GifJob { Source = "a", End = 1, Crop = new[] { 0, 0, 1, 1 } })), Try(() => GifPlan.Validate(new GifJob { Source = "a", End = 1, TargetMb = -1 })) }.All(x => x != "ok") && Try(() => GifPlan.Validate(j)) == "ok");
        Check("용량 재시도: 목표 안이면 그대로", GifPlan.Shrink(640, 15, 4 * 1048576, 5) == null && GifPlan.Shrink(640, 15, 9 * 1048576, 0) == null);
        var s1 = GifPlan.Shrink(640, 15, 6 * 1048576, 5); var s2 = GifPlan.Shrink(640, 15, 100 * 1048576, 5); var s3 = GifPlan.Shrink(GifPlan.MinWidth, GifPlan.MinFps, 100 * 1048576, 5);
        Check("용량 재시도: 조금 넘으면 0.8배(512·12), 많이 넘으면 0.5배(320·8), 최소(120·4)에서는 멈춤", s1 == (512, 12) && s2 == (320, 8) && s3 == null, $"{s1} {s2} {s3}");
        Check("좌표: 두 점 → 사각형(끝점 제외), 화면 좌표, 잘라내기, 짝수", Coords.FromPoints(new Point(30, 40), new Point(10, 15)) == new Rectangle(10, 15, 20, 25) && Coords.ToScreen(new Rectangle(5, 6, 7, 8), new Point(-1920, 100)) == new Rectangle(-1915, 106, 7, 8)
            && Coords.Clamp(new Rectangle(-10, -10, 50, 50), new Rectangle(0, 0, 100, 100)) == new Rectangle(0, 0, 40, 40) && Coords.Even(new Rectangle(1, 1, 301, 207)) == new Rectangle(1, 1, 300, 206));
        Check("좌표: 배율(100·125·150·175%)", Coords.Scale(100, 96) == 100 && Coords.Scale(100, 120) == 125 && Coords.Scale(100, 144) == 150 && Coords.Scale(101, 168) == 177);
        var b = new Rectangle(1920, 0, 2560, 1440);
        Check("좌표: 고정 크기 틀이 화면 밖으로 안 나감", Coords.FixedAt(new Point(1925, 5), new Size(1280, 720), b) == new Rectangle(1920, 0, 1280, 720) && Coords.FixedAt(new Point(4470, 1430), new Size(1280, 720), b) == new Rectangle(3200, 720, 1280, 720)
            && Coords.FixedAt(new Point(3000, 700), new Size(9999, 9999), b) == b);
        Check("파일 이름: 폴더·금지 글자 제거, 확장자 보정, 빈 이름", PathGuard.SafeName("..\\..\\a:b*?.gif", ".gif") == "a_b__.gif" && PathGuard.SafeName("C:/x/캡처.png", ".png") == "캡처.png" && PathGuard.SafeName("영상", ".mp4") == "영상.mp4" && PathGuard.SafeName("...", ".gif") == "CapStudio.gif" && PathGuard.SafeName(null, ".png") == "CapStudio.png",
            $"{PathGuard.SafeName("a:b*?.gif", ".gif")} {PathGuard.SafeName("...", ".gif")}");
        var d = Store.DataDir;
        Check("경로: 폴더 안·밖(.. 빠져나가기)·같은 경로·덮어쓰기 거절", PathGuard.Inside(d, Path.Combine(d, "work", "a.mp4")) && !PathGuard.Inside(d, Path.Combine(d, "..", "x.mp4")) && !PathGuard.Inside(d, d + "2/a") && PathGuard.Same(Path.Combine(d, "A.MP4"), Path.Combine(d, "work", "..", "a.mp4"))
            && Try(() => PathGuard.NoOverwrite(Path.Combine(d, "a.mp4"), null, Path.Combine(d, "A.mp4"))) != "ok" && Try(() => PathGuard.NoOverwrite(Path.Combine(d, "b.mp4"), Path.Combine(d, "a.mp4"))) == "ok" && PathGuard.HasExt("x.MP4", ".mp4", ".mov") && !PathGuard.HasExt("x.exe", ".mp4"));
        Check("단축키 글 해석", Hotkey.TryParse("Ctrl+Shift+1", out _, out _) && Hotkey.TryParse("Ctrl+Alt+Q", out _, out _) && !Hotkey.TryParse("Banana", out _, out _) && !Hotkey.TryParse("Q", out _, out _), "");
        PrintKeys();
        await Task.CompletedTask;
    }

    /// <summary>실제 파일 선택 창: 브리지 호출 안에서 모달 창이 떠도 화면이 멈추지 않고, 닫으면 호출이 끝난다. 창은 이 프로세스가 띄운 것만 닫는다</summary>
    static async Task RealDialog()
    {
        var se = await OpenReady("settings");
        Dialogs.ForceReal = true;
        try
        {
            await Js(se, "window.__dlg = 'wait'; capStudio.pickFfmpeg().then(() => { window.__dlg = 'done'; }, e => { window.__dlg = 'fail ' + e.message; }); 0");
            IntPtr dlg = IntPtr.Zero; await Until(() => { var l = W.OwnDialogs(); if (l.Count > 0) dlg = l[0]; return dlg != IntPtr.Zero; }, 8000);
            Check("파일 선택 창이 뜸", dlg != IntPtr.Zero);
            // 창이 떠 있는 동안에도 화면은 살아 있다
            var alive = dlg == IntPtr.Zero ? null : await Js(se, "(async () => { const s = await capStudio.getSettings(); return { v: s.version, dlg: window.__dlg }; })()");
            Check("창이 떠 있는 동안 화면·브리지가 멈추지 않음", alive != null && Sn(alive["v"]) == Program.Version && Sn(alive["dlg"]) == "wait", alive);
            if (dlg != IntPtr.Zero) W.PostMessage(dlg, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE = 취소
            bool ended = await Until(() => W.OwnDialogs().Count == 0, 5000);
            var after = Sn(await Js(se, "__until(() => window.__dlg !== 'wait', 5000).then(() => window.__dlg)"));
            Check("창을 닫으면 호출이 끝나고 경로는 그대로", ended && after == "done" && Store.S.ffmpegPath == "", after);
        }
        finally { Dialogs.ForceReal = false; foreach (var h in W.OwnDialogs()) W.PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); }
    }
}
