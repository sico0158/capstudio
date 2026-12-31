using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CapStudio;

/// <summary>화면 영역 녹화. 화면은 이 프로그램이 물리 픽셀 그대로 찍어(배율이 다른 모니터에서도 어긋나지 않게) FFmpeg에 프레임으로 넘기고,
/// PC 소리는 WASAPI 루프백으로 받아 이름 있는 파이프로 넘긴다. 화면과 소리가 같은 시계에서 출발해 싱크가 어긋나지 않는다.
/// GIF 녹화는 소리 없이 찍고, 끝나면 편집기에서 GIF로 바꾼다</summary>
class Recorder
{
    public static Recorder Current;
    public class Stats { public long Frames, Duplicates; public double Seconds; public int Fps; public bool Audio; public string AudioFormat = ""; public long AudioBytes, PadBytes; public string File; public Size Size; public double WatermarkAvgMs; }
    public static Stats LastStats;

    public readonly string Kind; public readonly Rectangle Rect;
    readonly int fps; readonly bool wantCursor; bool audio;
    readonly string temp;
    readonly GifFloatSession floatSession;
    WatermarkLayer watermark;
    double wmTotalMs; long wmSamples;
    Process ff; Stream vin; NamedPipeServerStream apipe; WasapiLoopbackCapture cap; WaveFormat wf;
    Thread videoThread, audioThread;
    readonly Stopwatch clock = new();
    volatile bool stopping, paused, failed; bool ended;
    readonly ConcurrentQueue<(double at, byte[] data)> audioQueue = new();
    long frames, dupes, audioBytes, padBytes;
    string ffLog = "";
    RecordBar bar; RegionFrame frame; IDisposable busy;

    public bool Paused => paused;
    public TimeSpan Elapsed => clock.Elapsed;

    public static void Begin(string kind, Rectangle rect)
    {
        if (Current != null) return;
        rect = Coords.Even(rect);
        if (rect.Width < 16 || rect.Height < 16) throw new Exception("녹화 영역이 너무 작습니다.");
        var r = new Recorder(kind, rect, null, null);
        Current = r;
        try { r.Start(); }
        catch { Current = null; r.Cleanup(true); throw; }
    }

    /// <summary>GIF 플로팅 세션에서 녹화를 시작한다. 별도 RegionFrame·RecordBar를 띄우지 않고 세션 UI와 캐시 워터마크를 연동한다</summary>
    public static Recorder BeginFloat(GifFloatSession session, Rectangle rect, WatermarkLayer wm)
    {
        if (Current != null) throw new Exception("이미 녹화가 진행 중입니다.");
        rect = Coords.Even(rect);
        if (rect.Width < 16 || rect.Height < 16) throw new Exception("녹화 영역이 너무 작습니다.");
        var r = new Recorder("gif", rect, session, wm);
        Current = r;
        try { r.Start(); return r; }
        catch { Current = null; r.Cleanup(true, notifyFloat: false); throw; }
    }

    Recorder(string kind, Rectangle rect, GifFloatSession session, WatermarkLayer wm)
    {
        Kind = kind; Rect = rect; floatSession = session; watermark = wm;
        fps = kind == "gif" ? Store.S.gifFps : Store.S.mp4Fps;
        audio = kind == "mp4" && Store.S.recordAudio;
        wantCursor = Store.S.recordCursor;
        temp = Path.Combine(Store.WorkDir, $"rec-{Store.Stamp()}-{Guid.NewGuid().ToString("N")[..6]}.mp4");
    }

    void Start()
    {
        var exe = FfmpegService.Find() ?? throw new Exception("FFmpeg 실행 파일을 찾지 못했습니다.");
        busy = Busy.Enter(Kind == "gif" ? "GIF 녹화" : "MP4 녹화");
        string pipeName = null;
        if (audio)
        {
            try
            {
                cap = new WasapiLoopbackCapture(); wf = cap.WaveFormat;
                pipeName = "capstudio-audio-" + Guid.NewGuid().ToString("N")[..10];
                apipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
                cap.DataAvailable += (s, e) =>
                {
                    if (stopping || paused || !clock.IsRunning || e.BytesRecorded <= 0) return;
                    var copy = new byte[e.BytesRecorded]; Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
                    // 이 조각의 시작 시각 = 지금 - 조각 길이
                    audioQueue.Enqueue((clock.Elapsed.TotalSeconds - e.BytesRecorded / (double)wf.AverageBytesPerSecond, copy));
                };
                cap.StartRecording();
            }
            catch (Exception e) { Log.Error("소리 장치", e); audio = false; try { cap?.Dispose(); } catch { } cap = null; try { apipe?.Dispose(); } catch { } apipe = null; }
        }
        // 입력 분석을 끈다(형식은 아래에 다 적어 줌). 켜 두면 FFmpeg 7.1이 소리 파이프를 4초쯤 분석하는 동안 화면을 안 읽어 녹화 앞부분이 멈춘 그림이 된다(9.0.2는 안 멈춤)
        string[] noProbe = { "-probesize", "32", "-analyzeduration", "0" };
        var a = new List<string> { "-hide_banner", "-y", "-loglevel", "warning", "-stats" };
        a.AddRange(noProbe);
        a.AddRange(new[] { "-thread_queue_size", "512", "-f", "rawvideo", "-pix_fmt", "bgr0", "-video_size", $"{Rect.Width}x{Rect.Height}", "-framerate", fps.ToString(), "-i", "pipe:0" });
        if (audio)
        {
            bool isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat || (wf is WaveFormatExtensible ext && ext.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
            string fmt = isFloat && wf.BitsPerSample == 32 ? "f32le" : wf.BitsPerSample == 16 ? "s16le" : wf.BitsPerSample == 24 ? "s24le" : wf.BitsPerSample == 32 ? "s32le" : "f32le";
            a.AddRange(noProbe);
            a.AddRange(new[] { "-thread_queue_size", "512", "-f", fmt, "-ar", wf.SampleRate.ToString(), "-ac", wf.Channels.ToString(), "-i", @"\\.\pipe\" + pipeName, "-map", "0:v:0", "-map", "1:a:0" });
        }
        a.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "21", "-pix_fmt", "yuv420p", "-g", fps.ToString() });
        if (audio) a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-ac", "2" });
        a.Add(temp); // faststart는 쓰지 않는다: 끝낼 때 파일 전체를 다시 써서 긴 녹화의 마무리가 길어진다

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var x in a) psi.ArgumentList.Add(x);
        ff = Process.Start(psi); FfmpegService.Track(ff);
        ff.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (this) { ffLog = (ffLog + e.Data + "\n"); if (ffLog.Length > 8000) ffLog = ffLog[^4000..]; } } };
        ff.OutputDataReceived += (s, e) => { };
        ff.BeginErrorReadLine(); ff.BeginOutputReadLine();
        vin = ff.StandardInput.BaseStream;

        if (floatSession == null) { frame = new RegionFrame(Rect); frame.Show(); bar = new RecordBar(this); bar.Show(); }

        clock.Start();
        videoThread = new Thread(VideoLoop) { IsBackground = true, Name = "rec-video", Priority = ThreadPriority.AboveNormal }; videoThread.Start();
        if (audio) { audioThread = new Thread(AudioLoop) { IsBackground = true, Name = "rec-audio" }; audioThread.Start(); }
        Log.Info($"녹화 시작 {Kind} {Rect.Width}x{Rect.Height}@{Rect.X},{Rect.Y} {fps}fps 소리={(audio ? $"{wf.SampleRate}Hz {wf.Channels}ch {wf.BitsPerSample}bit" : "없음")}");
    }

    // ---- 화면: 프레임 i는 시각 i/fps에 찍는다. 늦으면 같은 그림을 한 번 더 보내 길이를 맞춘다(프레임이 빠지지 않는다) ----
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    unsafe void VideoLoop()
    {
        int w = Rect.Width, h = Rect.Height, size = w * h * 4;
        IntPtr screen = W.GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr dib = CreateDIBSection(screen, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0), old = SelectObject(mem, dib);
        try
        {
            while (!stopping)
            {
                if (paused) { Thread.Sleep(15); continue; }
                double t = clock.Elapsed.TotalSeconds; long due = (long)(t * fps);
                if (frames > due) { int ms = (int)((frames / (double)fps - t) * 1000); Thread.Sleep(Math.Clamp(ms, 1, 50)); continue; }
                if (CaptureOverlay.TestGrab != null) ScreenGrab.GrabTo(mem, Rect); else W.BitBlt(mem, 0, 0, w, h, screen, Rect.X, Rect.Y, W.SRCCOPY | W.CAPTUREBLT);
                if (wantCursor) DrawCursor(mem);
                if (watermark != null)
                {
                    long wm0 = Stopwatch.GetTimestamp();
                    watermark.Draw(mem);
                    wmTotalMs += (Stopwatch.GetTimestamp() - wm0) * 1000.0 / Stopwatch.Frequency;
                    wmSamples++;
                }
                var span = new ReadOnlySpan<byte>((void*)bits, size);
                vin.Write(span); frames++;
                // 찍는 데 한 프레임보다 오래 걸렸으면 같은 그림으로 채운다
                long now = (long)(clock.Elapsed.TotalSeconds * fps);
                while (frames < now && !stopping && !paused) { vin.Write(span); frames++; dupes++; }
            }
        }
        catch (Exception e) { if (!stopping) { failed = true; Log.Error("녹화 화면", e); App.Tray?.Ui.BeginInvoke(() => Stop(false)); } }
        finally { SelectObject(mem, old); W.DeleteObject(dib); DeleteDC(mem); W.ReleaseDC(IntPtr.Zero, screen); }
    }

    void DrawCursor(IntPtr dc)
    {
        var ci = new W.CURSORINFO { cbSize = Marshal.SizeOf<W.CURSORINFO>() };
        if (!W.GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!W.GetIconInfo(ci.hCursor, out var ii)) return;
        try { W.DrawIconEx(dc, ci.pt.X - ii.xHotspot - Rect.X, ci.pt.Y - ii.yHotspot - Rect.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3); }
        finally { if (ii.hbmMask != IntPtr.Zero) W.DeleteObject(ii.hbmMask); if (ii.hbmColor != IntPtr.Zero) W.DeleteObject(ii.hbmColor); }
    }

    // ---- 소리: 루프백은 아무 소리도 안 날 때 조각을 주지 않는다. 빈 구간은 무음으로 채워 화면과 길이를 맞춘다 ----
    void AudioLoop()
    {
        try
        {
            apipe.WaitForConnection();
            int rate = wf.AverageBytesPerSecond, block = wf.BlockAlign; long written = 0; var zeros = new byte[rate / 5 / block * block];
            void Pad(long upTo)
            {
                upTo -= upTo % block;
                while (written < upTo) { int n = (int)Math.Min(zeros.Length, upTo - written); apipe.Write(zeros, 0, n); written += n; padBytes += n; }
            }
            while (true)
            {
                if (audioQueue.TryDequeue(out var c))
                {
                    long start = (long)(c.at * rate);
                    if (start - written > rate / 20) Pad(start);   // 50ms 넘게 비었으면 무음으로 채우고 이어 붙임
                    apipe.Write(c.data, 0, c.data.Length); written += c.data.Length; audioBytes += c.data.Length;
                    continue;
                }
                if (stopping) break;
                if (!paused) Pad((long)((clock.Elapsed.TotalSeconds - 0.25) * rate)); // 조용한 동안은 0.25초 뒤처져 따라간다
                Thread.Sleep(10);
            }
            Pad((long)(clock.Elapsed.TotalSeconds * rate));
            apipe.Flush();
        }
        catch (Exception e) { if (!stopping) Log.Error("녹화 소리", e); }
        finally { try { apipe.Dispose(); } catch { } }
    }

    public void TogglePause()
    {
        if (ended) return;
        paused = !paused;
        if (paused) clock.Stop(); else clock.Start();
        frame?.SetPaused(paused); bar?.Invalidate();
    }

    /// <summary>녹화를 끝내고 파일을 마무리한다. saveNow면 편집기를 거치지 않고 저장</summary>
    public async void Stop(bool saveNow)
    {
        if (ended) return; ended = true;
        bar?.SetClosing();
        floatSession?.Bar?.SetClosing();
        var ok = await Task.Run(Finish);
        var stats = new Stats { Frames = frames, Duplicates = dupes, Seconds = clock.Elapsed.TotalSeconds, Fps = fps, Audio = audio, AudioFormat = audio ? $"{wf.SampleRate}Hz {wf.Channels}ch" : "", AudioBytes = audioBytes, PadBytes = padBytes, File = temp, Size = Rect.Size, WatermarkAvgMs = wmSamples > 0 ? Math.Round(wmTotalMs / wmSamples, 3) : 0 };
        LastStats = stats;
        Cleanup(false);
        Current = null;
        Log.Info($"녹화 끝 {stats.Seconds:F2}초 프레임 {frames}(채움 {dupes}) 소리 {audioBytes}B(무음 채움 {padBytes}B) ok={ok}");
        if (!ok || failed || !File.Exists(temp) || new FileInfo(temp).Length < 1024)
        {
            string tail; lock (this) tail = FfmpegService.Tail(ffLog, 400);
            // 내용이 있는 파일은 지우지 않고 남긴다(복구 도구로 살릴 수 있다). 빈 파일만 지운다.
            // 임시 폴더(work)는 하루 뒤·제거 때 정리되므로 영상 폴더로 옮겨 둔다
            bool keep = false; try { keep = File.Exists(temp) && new FileInfo(temp).Length >= KeepMinBytes; } catch { }
            if (keep) { var kept = Store.KeepRecording(temp) ?? temp; stats.File = kept; Log.Info("녹화 실패, 녹화 파일 남김 " + kept); Toast.Saved(timedOut ? "녹화 마무리 시간 초과 · 녹화 파일 남김" : "녹화 실패 · 녹화 파일 남김", kept); }
            else { try { File.Delete(temp); } catch { } Toast.Say("녹화 실패: " + (tail.Length > 0 ? tail : "파일이 만들어지지 않았습니다.")); }
            App.AfterRecordFailed();
            return;
        }
        App.AfterRecord(Kind, temp, saveNow, Rect.Size);
    }

    bool Finish()
    {
        clock.Stop(); stopping = true;
        try { videoThread?.Join(3000); } catch { }
        try { vin?.Flush(); vin?.Close(); } catch { }
        try { cap?.StopRecording(); } catch { }
        try { audioThread?.Join(4000); } catch { }
        try { apipe?.Dispose(); } catch { } // FFmpeg가 소리 파이프에 붙기 전에 죽었으면 기다리던 스레드를 여기서 푼다
        // 마무리(남은 프레임 인코딩 + 색인 쓰기)는 길이에 비례할 수 있어 넉넉히 기다린다. 그래도 안 끝나면 끄되 파일은 지우지 않는다
        try { if (ff != null && (FinishWaitMs < 0 || !ff.WaitForExit(FinishWaitMs))) { timedOut = true; try { ff.Kill(true); ff.WaitForExit(3000); } catch { } return false; } return ff?.ExitCode == 0; } catch { return false; }
    }

    public static int FinishWaitMs = 600000; /* 음수 = 시험에서 시간 초과로 다룸 */ public static long KeepMinBytes = 64 * 1024; bool timedOut;

    public void Cancel()
    {
        if (ended) return; ended = true;
        stopping = true; clock.Stop();
        try { if (ff != null && !ff.HasExited) ff.Kill(true); } catch { }
        try { videoThread?.Join(1500); } catch { }
        try { cap?.StopRecording(); } catch { }
        try { apipe?.Dispose(); } catch { }
        Cleanup(true);
        Current = null;
        Log.Info("녹화 취소");
    }

    void Cleanup(bool deleteFile, bool notifyFloat = true)
    {
        try { if (ff != null) { FfmpegService.Untrack(ff); ff.Dispose(); ff = null; } } catch { }
        try { cap?.Dispose(); cap = null; } catch { }
        try { apipe?.Dispose(); } catch { }
        try { watermark?.Dispose(); watermark = null; } catch { }
        try { bar?.Close(); bar = null; frame?.Close(); frame = null; } catch { }
        if (notifyFloat) try { floatSession?.OnRecorderFinished(); } catch { }
        try { busy?.Dispose(); busy = null; } catch { }
        if (deleteFile) { try { File.Delete(temp); } catch { } }
    }

    public static async Task<double> DurationOf(string file)
    {
        var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-i", file }, timeoutMs: 15000);
        var m = Regex.Match(r.Detail, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
        return m.Success ? int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
    }
}

/// <summary>화면 캡처에서 빼는 창(녹화 바·영역 테두리가 녹화본에 찍히지 않게)</summary>
static class CaptureExclude
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    public static void Apply(IntPtr h) { try { SetWindowDisplayAffinity(h, 0x11); } catch { } } // WDA_EXCLUDEFROMCAPTURE (Windows 10 2004부터)
}

/// <summary>녹화 영역 테두리(영역 바로 바깥 2px, 클릭이 통과). 준비 중은 파랑(Info), 녹화 중은 빨강(Bad), 일시정지는 회색</summary>
class RegionFrame : Form
{
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    public RegionFrame(Rectangle rect, Color? color = null)
    {
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = color ?? Ui.Bad;
        int t = 2; var outer = Rectangle.Inflate(rect, t, t);
        Bounds = outer;
        var reg = new Region(new Rectangle(0, 0, outer.Width, outer.Height)); reg.Exclude(new Rectangle(t, t, rect.Width, rect.Height)); Region = reg;
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE | W.WS_EX_TRANSPARENT | W.WS_EX_LAYERED; return p; } }
    // 겹침 창(WS_EX_LAYERED)은 불투명도를 정해 줘야 화면에 그려진다
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); try { SetLayeredWindowAttributes(Handle, 0, 255, 2); } catch { } CaptureExclude.Apply(Handle); }
    public void SetPaused(bool paused) { BackColor = paused ? Ui.Fg2 : Ui.Bad; }
}

/// <summary>녹화 중 미니 바: 경과 시간 · 일시정지 · 중지 · 바로 저장 · 취소</summary>
class RecordBar : Form
{
    readonly Recorder rec; readonly int dpi; readonly System.Windows.Forms.Timer tick = new() { Interval = 250 };
    readonly Button pause, stop, save, cancel; readonly FlowLayoutPanel row; bool closing;
    int Dp(int v) => Coords.Scale(v, dpi);
    public RecordBar(Recorder r)
    {
        rec = r;
        dpi = W.DpiAt(new Point(r.Rect.X + r.Rect.Width / 2, r.Rect.Y + r.Rect.Height / 2));
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = Ui.Raised; DoubleBuffered = true;
        row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Ui.Raised };
        pause = Ui.Button("일시정지", dpi, () => { rec.TogglePause(); pause.Text = rec.Paused ? "계속" : "일시정지"; });
        stop = Ui.Button("중지", dpi, () => rec.Stop(false), primary: true);
        save = Ui.Button("바로 저장", dpi, () => rec.Stop(true));
        cancel = Ui.Button("취소", dpi, () => rec.Cancel(), danger: true);
        row.Controls.AddRange(new Control[] { pause, stop, save, cancel });
        Controls.Add(row);
        int pad = Dp(8), labelW = Dp(118), h = Dp(46);
        row.PerformLayout(); int w = pad + labelW + row.PreferredSize.Width + pad;
        row.Location = new Point(pad + labelW, (h - Dp(30)) / 2);
        Bounds = Near(r.Rect, w, h, dpi);
        tick.Tick += (s, e) => Invalidate(new Rectangle(0, 0, pad + labelW, h));
        Shown += (s, e) => tick.Start();
        FormClosed += (s, e) => tick.Dispose();
    }
    /// <summary>바 자리: 영역 위쪽 바깥 → 없으면 아래쪽 바깥 → 없으면 영역 안 위쪽(녹화본에는 찍히지 않는다)</summary>
    public static Rectangle Near(Rectangle region, int w, int h, int dpi)
    {
        var scr = Screen.FromRectangle(region); int gap = Coords.Scale(8, dpi);
        int x = Math.Clamp(region.X + (region.Width - w) / 2, scr.Bounds.Left + 4, Math.Max(scr.Bounds.Left + 4, scr.Bounds.Right - w - 4));
        int y = region.Top - h - gap >= scr.WorkingArea.Top ? region.Top - h - gap : region.Bottom + gap + h <= scr.WorkingArea.Bottom ? region.Bottom + gap : region.Top + gap;
        return new Rectangle(x, y, w, h);
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE; return p; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); CaptureExclude.Apply(Handle); }
    public void SetClosing() { closing = true; foreach (Control c in row.Controls) c.Enabled = false; Invalidate(); }
    public bool Press(string text) { var b = row.Controls.OfType<Button>().FirstOrDefault(x => x.Text == text); if (b == null || !b.Enabled) return false; b.PerformClick(); return true; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var edge = new Pen(Ui.Border); g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        var t = rec.Elapsed; string time = $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
        string label = closing ? "저장 중" : rec.Paused ? "일시정지" : (rec.Kind == "gif" ? "GIF 녹화" : "MP4 녹화");
        using var f = Ui.Font(Dp(13)); using var c1 = new SolidBrush(rec.Paused || closing ? Ui.Fg2 : Ui.Bad); using var c2 = new SolidBrush(Ui.Fg);
        float y = (Height - f.GetHeight(g)) / 2f;
        g.DrawString(label, f, c1, Dp(10), y);
        g.DrawString(time, f, c2, Dp(10) + g.MeasureString(label, f).Width + Dp(2), y);
    }
}

/// <summary>MP4 녹화 준비: 영역을 고른 뒤 바로 찍지 않는다. 테두리(파랑)를 고정해 보이고 영역 바깥 바에서 [녹화 시작]을 기다린다.
/// Enter·같은 단축키 = 녹화 시작, Esc = 취소(파일 안 만듦), 다시 지정 = 영역 고르기부터. (GIF 녹화는 GifFloatSession을 쓴다)</summary>
class RecordReady : Form
{
    public static RecordReady Current;
    public string Kind { get; private set; }
    public readonly Rectangle Rect;
    readonly RegionFrame frame; readonly FlowLayoutPanel row; readonly Button sound; readonly int dpi; bool done;
    int Dp(int v) => Coords.Scale(v, dpi);
    int labelW;

    /// <summary>고른 영역으로 준비 상태를 연다. 너무 작으면 알리고 끝낸다</summary>
    public static RecordReady Open(string kind, Rectangle rect)
    {
        Current?.Cancel();
        rect = Coords.Even(rect);
        if (rect.Width < 16 || rect.Height < 16) { Toast.Say("녹화 영역이 너무 작습니다."); return null; }
        var r = new RecordReady(kind, rect);
        Current = r;
        r.frame.Show(); r.Show();
        if (!Program.TestMode) { r.Activate(); W.SetForegroundWindow(r.Handle); }
        Log.Info($"녹화 준비 {kind} {rect.Width}x{rect.Height}@{rect.X},{rect.Y}");
        return r;
    }

    RecordReady(string kind, Rectangle rect)
    {
        Kind = kind; Rect = rect;
        dpi = W.DpiAt(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = Ui.Raised; DoubleBuffered = true; KeyPreview = true; Text = "CapStudio 녹화 준비";
        frame = new RegionFrame(rect, Ui.Info);
        row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Ui.Raised };
        row.Controls.Add(Ui.Button("녹화 시작", dpi, Start, primary: true));
        sound = Ui.Button(SoundText(), dpi, ToggleSound);
        row.Controls.Add(sound);
        row.Controls.Add(Ui.Button("다시 지정", dpi, Again));
        row.Controls.Add(Ui.Button("취소", dpi, Cancel));
        Controls.Add(row);
        Layout2();
        FormClosed += (s, e) => { if (!done) { done = true; Finish(); } };
    }
    string SoundText() => Store.S.recordAudio ? "소리 켬" : "소리 끔";
    void Layout2()
    {
        sound.Visible = Kind == "mp4";
        using (var g = CreateGraphics()) using (var f = Ui.Font(Dp(13)))
            labelW = (int)Math.Ceiling(Math.Max(g.MeasureString("GIF 녹화 준비", f).Width, g.MeasureString("MP4 녹화 준비", f).Width) + g.MeasureString($"  {Rect.Width} × {Rect.Height}", f).Width) + Dp(16);
        int pad = Dp(8), h = Dp(46);
        row.PerformLayout(); int w = pad + labelW + row.PreferredSize.Width + pad;
        row.Location = new Point(pad + labelW, (h - Dp(30)) / 2);
        Bounds = RecordBar.Near(Rect, w, h, dpi);
        Invalidate();
    }
    protected override bool ShowWithoutActivation => Program.TestMode;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_TOOLWINDOW; if (Program.TestMode) p.ExStyle |= W.WS_EX_NOACTIVATE; return p; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); CaptureExclude.Apply(Handle); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Key(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }
    /// <summary>Enter = 녹화 시작, Esc = 취소. 시험이 같은 함수를 부른다</summary>
    public bool Key(Keys k)
    {
        if (k == Keys.Enter) { Start(); return true; }
        if (k == Keys.Escape) { Cancel(); return true; }
        return false;
    }
    /// <summary>준비 중 다른 녹화 단축키를 누르면 종류만 바꾼다</summary>
    public void SetKind(string kind) { if (done || kind == Kind) return; Kind = kind; Layout2(); }
    void ToggleSound() { Store.S.recordAudio = !Store.S.recordAudio; Store.Save(); sound.Text = SoundText(); Layout2(); }
    public bool Press(string text) { var b = row.Controls.OfType<Button>().FirstOrDefault(x => x.Text == text && x.Visible); if (b == null || !b.Enabled) return false; b.PerformClick(); return true; }
    public string[] ButtonNames() => row.Controls.OfType<Button>().Where(b => b.Visible).Select(b => b.Text).ToArray();
    public bool FrameVisible => frame is { IsDisposed: false, Visible: true };

    void Finish() { if (Current == this) Current = null; try { frame.Close(); } catch { } }
    void End() { done = true; Finish(); try { Close(); } catch { } }
    /// <summary>녹화 시작을 누른 뒤 실제 녹화가 붙기까지(약 60ms). 이 사이 단축키가 새 영역 고르기를 열지 않게 막는다</summary>
    public static bool Starting { get; private set; }
    public void Start()
    {
        if (done) return;
        string kind = Kind; var rect = Rect; Starting = true; End();
        // 준비 바·테두리가 화면에서 사라진 뒤 첫 프레임을 찍는다
        var t = new System.Windows.Forms.Timer { Interval = 60 };
        t.Tick += (s, e) =>
        {
            t.Stop(); t.Dispose();
            try { Recorder.Begin(kind, rect); }
            catch (Exception ex) { Log.Error("녹화 시작", ex); Toast.Say("녹화 시작 실패: " + ex.Message); }
            finally { Starting = false; }
        };
        t.Start();
    }
    public void Again() { if (done) return; string kind = Kind; End(); Log.Info("녹화 영역 다시 지정"); App.SelectRecordRegion(kind); }
    public void Cancel() { if (done) return; End(); Log.Info("녹화 준비 취소"); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var edge = new Pen(Ui.Border); g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        using var f = Ui.Font(Dp(13)); using var c1 = new SolidBrush(Ui.Fg); using var c2 = new SolidBrush(Ui.Fg2);
        string label = Kind == "gif" ? "GIF 녹화 준비" : "MP4 녹화 준비";
        float y = (Height - f.GetHeight(g)) / 2f;
        g.DrawString(label, f, c1, Dp(10), y);
        g.DrawString($"{Rect.Width} × {Rect.Height}", f, c2, Dp(10) + g.MeasureString(label, f).Width + Dp(4), y);
    }
}
