using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CapStudio;

/// <summary>변환·녹화 중 표시. 이름 있는 뮤텍스(CapStudio.Busy)를 잡아 설치 프로그램·업데이트가 그동안 파일을 바꾸지 못하게 한다</summary>
static class Busy
{
    public const string MutexName = "CapStudio.Busy";
    static int count; static bool blocked; static Mutex held; static readonly object Gate = new();
    static Thread holder; static ManualResetEventSlim release;
    public static bool IsBusy => Volatile.Read(ref count) > 0;
    public static event Action Changed;
    /// <summary>업데이트가 파일을 바꾸기 직전: 하는 일이 없을 때만 새 작업을 막고 true. false를 주면 푼다</summary>
    public static bool Block(bool on) { lock (Gate) { if (on && count > 0) return false; blocked = on; return true; } }
    /// <summary>작업 하나 시작. 돌려받은 것을 Dispose하면 끝</summary>
    public static IDisposable Enter(string what)
    {
        lock (Gate)
        {
            if (blocked) throw new BridgeError("업데이트 적용 중입니다.");
            if (++count == 1)
            {
                // 뮤텍스는 잡은 스레드가 놓아야 하므로 전용 스레드가 잡고 있다가 놓는다
                release = new ManualResetEventSlim(false); var rel = release; var ready = new ManualResetEventSlim(false);
                holder = new Thread(() => { try { held = new Mutex(true, MutexName); ready.Set(); rel.Wait(); try { held.ReleaseMutex(); } catch { } held.Dispose(); held = null; } catch { ready.Set(); } }) { IsBackground = true, Name = "busy" };
                holder.Start(); ready.Wait(2000);
            }
        }
        Log.Info("작업 시작: " + what);
        try { Changed?.Invoke(); } catch { }
        return new Token(what);
    }
    sealed class Token : IDisposable
    {
        readonly string what; int done;
        public Token(string w) { what = w; }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) != 0) return;
            lock (Gate) { if (--count == 0) { release?.Set(); holder?.Join(2000); holder = null; } }
            Log.Info("작업 끝: " + what);
            try { Changed?.Invoke(); } catch { }
        }
    }
    /// <summary>다른 CapStudio 프로세스가 작업 중인가(설치·업데이트 직전 확인용)</summary>
    public static bool OtherBusy()
    {
        try { if (Mutex.TryOpenExisting(MutexName, out var m)) { m.Dispose(); return true; } } catch { }
        return false;
    }
}

class RunResult { public bool Ok; public int? Code; public string Detail = ""; public bool Cancelled; }

/// <summary>FFmpeg 찾기·실행·1회 내려받기·2-pass GIF</summary>
static class FfmpegService
{
    // 앱 전용 폴더에 한 번 내려받는 공식 Windows 빌드(gyan.dev essentials, GitHub 릴리스). 해시는 GitHub가 적어 둔 값과 직접 받아 확인한 값이 같다
    public const string DownloadVersion = "9.0.2";
    public const string DownloadUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-essentials_build.zip";
    public const string DownloadSha256 = "60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba";
    public const long DownloadBytes = 114768076;

    static readonly ConcurrentDictionary<int, Process> Children = new();
    public static string LocalExe => Path.Combine(Store.BinDir, "ffmpeg.exe");

    /// <summary>찾는 순서: 설정에 적은 경로 → 앱 전용 폴더 → PATH. 없으면 null</summary>
    public static string Find()
    {
        var s = Store.S.ffmpegPath;
        if (!string.IsNullOrWhiteSpace(s) && File.Exists(s)) return s;
        if (File.Exists(LocalExe)) return LocalExe;
        if (Environment.GetEnvironmentVariable("CAPSTUDIO_NO_PATH_FFMPEG") == "1") return null; // 시험: 이 PC에 깔린 FFmpeg를 못 본 척
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(d.Trim().Trim('"'), "ffmpeg.exe"); if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }
    public static string Where()
    {
        var f = Find(); if (f == null) return "없음";
        if (!string.IsNullOrWhiteSpace(Store.S.ffmpegPath) && PathGuard.Same(f, Store.S.ffmpegPath)) return "설정 경로";
        return PathGuard.Same(f, LocalExe) ? "앱 전용 폴더" : "시스템 PATH";
    }

    public static async Task<RunResult> RunAsync(IList<string> args, Action<string> onData = null, int timeoutMs = 0, CancellationToken cancel = default, string exe = null, Stream stdin = null)
    {
        exe ??= Find();
        if (exe == null) return new RunResult { Ok = false, Detail = "FFmpeg 실행 파일을 찾지 못했습니다." };
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var sb = new StringBuilder(); var gate = new object();
        void Collect(string s) { if (s == null) return; lock (gate) { sb.Append(s).Append('\n'); if (sb.Length > 24000) sb.Remove(0, sb.Length - 12000); } try { onData?.Invoke(s); } catch { } }
        Process p;
        try { p = Process.Start(psi); } catch (Exception e) { return new RunResult { Ok = false, Detail = e.Message }; }
        Children[p.Id] = p;
        try
        {
            p.OutputDataReceived += (s, e) => Collect(e.Data); p.ErrorDataReceived += (s, e) => Collect(e.Data);
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (stdin == null) { try { p.StandardInput.Close(); } catch { } }
            using var tcs = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, tcs.Token);
            if (timeoutMs > 0) tcs.CancelAfter(timeoutMs);
            bool cancelled = false;
            try { await p.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException) { cancelled = true; Kill(p); try { await p.WaitForExitAsync(); } catch { } }
            p.WaitForExit(); // 남은 출력 비우기
            string detail; lock (gate) detail = sb.ToString();
            if (detail.Length > 12000) detail = detail[^12000..];
            return new RunResult { Ok = !cancelled && p.ExitCode == 0, Code = cancelled ? null : p.ExitCode, Detail = detail, Cancelled = cancelled && cancel.IsCancellationRequested };
        }
        finally { Children.TryRemove(p.Id, out _); p.Dispose(); }
    }
    static void Kill(Process p) { try { if (!p.HasExited) p.Kill(true); } catch { } }
    /// <summary>앱이 띄운 FFmpeg를 받은 PID로만 끈다(앱을 닫을 때)</summary>
    public static void KillAll() { foreach (var p in Children.Values) Kill(p); }
    public static void Track(Process p) { Children[p.Id] = p; }
    public static void Untrack(Process p) { Children.TryRemove(p.Id, out _); }
    public static void UntrackId(int id) { Children.TryRemove(id, out _); }

    public static async Task<(bool ok, string detail, string location)> ProbeAsync()
    {
        var exe = Find();
        if (exe == null) return (false, "FFmpeg 실행 파일을 찾지 못했습니다.", "");
        var r = await RunAsync(new[] { "-version" }, timeoutMs: 8000, exe: exe);
        return (r.Ok, r.Detail.Length > 1200 ? r.Detail[..1200] : r.Detail, exe);
    }
    public static string VersionOf(string detail)
    {
        var m = Regex.Match(detail ?? "", @"ffmpeg version (\S+)"); return m.Success ? m.Groups[1].Value : "";
    }
    public static async Task<bool> HasAudio(string file)
    {
        var info = await RunAsync(new[] { "-hide_banner", "-i", file }, timeoutMs: 15000);
        return Regex.IsMatch(info.Detail, @"Stream #\d+:\d+(?:\[[^\]]+\])?(?:\([^)]*\))?: Audio:", RegexOptions.IgnoreCase);
    }

    /// <summary>FFmpeg를 앱 전용 폴더(데이터 폴더\bin)에 내려받는다. 관리자 권한·PC 전역 설치 없음. 해시가 다르면 쓰지 않는다</summary>
    public static async Task InstallAsync(Action<string, double> progress, CancellationToken cancel, string url = null, string sha = null)
    {
        // 주소·해시를 바꾸는 환경 변수는 시험 모드에서만 읽는다(배포본은 고정 주소·고정 해시만 쓴다)
        url ??= (Program.TestMode ? Environment.GetEnvironmentVariable("CAPSTUDIO_FFMPEG_URL") : null) ?? DownloadUrl;
        sha ??= (Program.TestMode ? Environment.GetEnvironmentVariable("CAPSTUDIO_FFMPEG_SHA256") : null) ?? DownloadSha256;
        Directory.CreateDirectory(Store.BinDir);
        var zip = Path.Combine(Store.BinDir, "ffmpeg-download.zip.part");
        try
        {
            progress?.Invoke("다운로드 중", 0);
            if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || File.Exists(url))
            {
                File.Copy(url.StartsWith("file:") ? new Uri(url).LocalPath : url, zip, true);
            }
            else
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("CapStudio");
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? DownloadBytes, got = 0;
                await using var src = await resp.Content.ReadAsStreamAsync(cancel);
                await using var dst = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                var buf = new byte[1 << 16]; int n; var last = Stopwatch.StartNew();
                while ((n = await src.ReadAsync(buf, cancel)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), cancel); got += n;
                    if (last.ElapsedMilliseconds > 200) { last.Restart(); progress?.Invoke("다운로드 중", Math.Min(0.95, got / (double)total * 0.95)); }
                }
            }
            progress?.Invoke("파일 확인 중", 0.96);
            string hash; await using (var s = File.OpenRead(zip)) hash = Convert.ToHexString(await SHA256.HashDataAsync(s, cancel)).ToLowerInvariant();
            if (!string.Equals(hash, sha, StringComparison.OrdinalIgnoreCase)) throw new Exception("다운로드한 파일의 해시가 다릅니다. 설치를 중단했습니다.");
            progress?.Invoke("압축 푸는 중", 0.98);
            var tmpExe = LocalExe + ".new";
            using (var z = ZipFile.OpenRead(zip))
            {
                var entry = z.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) || e.FullName.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new Exception("압축 파일 안에 ffmpeg.exe가 없습니다.");
                entry.ExtractToFile(tmpExe, true);
                var lic = z.Entries.FirstOrDefault(e => e.Name.Equals("LICENSE", StringComparison.OrdinalIgnoreCase));
                lic?.ExtractToFile(Path.Combine(Store.BinDir, "FFMPEG-LICENSE.txt"), true);
            }
            File.Move(tmpExe, LocalExe, true);
            var probe = await RunAsync(new[] { "-version" }, timeoutMs: 15000, exe: LocalExe);
            if (!probe.Ok) throw new Exception("다운로드한 FFmpeg가 실행되지 않습니다.");
            progress?.Invoke("완료", 1);
            Log.Info("FFmpeg 내려받음 " + VersionOf(probe.Detail) + " → " + LocalExe);
        }
        finally { try { File.Delete(zip); } catch { } try { File.Delete(LocalExe + ".new"); } catch { } }
    }

    public class GifResult { public string Output; public long Size; public int Width, Fps, Tries; public bool OverTarget; public double Seconds; }

    /// <summary>2-pass GIF. 목표 용량을 넘으면 가로·fps를 줄여 최대 2번 더 만든다</summary>
    public static async Task<GifResult> ExportGifAsync(GifJob j, Action<string, double> progress, CancellationToken cancel)
    {
        GifPlan.Validate(j);
        if (Find() == null) throw new Exception("FFmpeg 실행 파일을 찾지 못했습니다.");
        var sw = Stopwatch.StartNew();
        var work = Path.Combine(Store.WorkDir, "gif-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var palette = Path.Combine(work, "palette.png"); var tmpOut = Path.Combine(work, "out.gif");
        int width = j.Width, fps = j.Fps, tries = 0; long size = 0;
        double outDur = j.Source != null ? (j.End - j.Start) / j.Speed : 0;
        try
        {
            using var busy = Busy.Enter("GIF 변환");
            for (; ; )
            {
                tries++;
                string label = tries == 1 ? "" : $" (용량 맞춤 {tries - 1}/{GifPlan.MaxRetries})";
                progress?.Invoke("팔레트 분석" + label, 0.02);
                var r1 = await RunAsync(GifPlan.Pass1(j, width, fps, palette), cancel: cancel);
                if (r1.Cancelled) throw new OperationCanceledException();
                if (!r1.Ok || !File.Exists(palette)) throw new Exception("팔레트 생성 실패: " + Tail(r1.Detail));
                progress?.Invoke("GIF 쓰는 중" + label, 0.3);
                var r2 = await RunAsync(GifPlan.Pass2(j, width, fps, palette, tmpOut), line =>
                {
                    var m = Regex.Match(line, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                    if (m.Success && outDur > 0)
                    {
                        double t = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                        progress?.Invoke("GIF 쓰는 중" + label, 0.3 + 0.7 * Math.Min(1, t / outDur));
                    }
                }, cancel: cancel);
                if (r2.Cancelled) throw new OperationCanceledException();
                if (!r2.Ok || !File.Exists(tmpOut)) throw new Exception("GIF 변환 실패: " + Tail(r2.Detail));
                size = new FileInfo(tmpOut).Length;
                var next = tries <= GifPlan.MaxRetries ? GifPlan.Shrink(width, fps, size, j.TargetMb) : null;
                if (next == null) break;
                (width, fps) = next.Value;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(j.Output));
            File.Move(tmpOut, j.Output, false);
            return new GifResult { Output = j.Output, Size = size, Width = width, Fps = fps, Tries = tries, OverTarget = j.TargetMb > 0 && size > j.TargetMb * 1024 * 1024, Seconds = sw.Elapsed.TotalSeconds };
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
    public static string Tail(string s, int n = 900) => s == null ? "" : s.Length > n ? s[^n..] : s;
}
