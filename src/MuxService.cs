using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CapStudio;

/// <summary>오디오 합성에 넣을 조각 하나: 음원에서 Start~End를 잘라 영상 At초에 놓는다. 화면은 지금 하나만 만들지만 합성은 여러 개를 받는다</summary>
class MuxClip { public string Path; public double Start, End, At, Volume = 1, FadeIn, FadeOut; public bool Mono, Exact = true; }

class MuxJob
{
    public string Video, Mode = "mix"; // mix 섞기 · replace 구간 교체 · mute 원본 음소거
    public double Duration, OrigVolume = 1; public bool HasAudio, Mono;
    public List<MuxClip> Clips = new();
}

/// <summary>Mono: 첫 소리가 한 채널 · Exact: 중간 위치를 바로 찾아도 정확한 형식(MP3·AAC 파일은 어림으로 찾아 수백 ms까지 어긋남)</summary>
class MediaProbe { public double Duration; public int Width, Height; public bool HasVideo, HasAudio, Mono, Exact; }

/// <summary>오디오 합성(mux.html)의 파일 정보·파형·미리듣기 음원·필터. 영상은 다시 인코딩하지 않고 복사한다</summary>
static class MuxService
{
    public static readonly string[] AudioExts = { ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".flac", ".mp4", ".webm", ".mov", ".mkv" };
    const double MinLen = 0.01, Soft = 0.005; // Soft: 자른 자리에서 '틱' 소리가 안 나게 늘 거는 짧은 페이드
    static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    public static async Task<MediaProbe> Probe(string file)
    {
        var d = (await FfmpegService.RunAsync(new[] { "-hide_banner", "-i", file }, timeoutMs: 15000)).Detail; var p = new MediaProbe();
        var m = Regex.Match(d, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
        if (m.Success) p.Duration = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        var s = Regex.Match(d, @"Stream #\d+:\d+.*?: Audio:(.*)"); p.HasAudio = s.Success; p.Mono = Regex.IsMatch(s.Groups[1].Value, @", (mono|1 channels)\b");
        p.Exact = !Regex.IsMatch(d, @"Input #0, (mp3|aac),");
        foreach (Match v in Regex.Matches(d, @"Stream #\d+:\d+.*?: Video:(.*)"))
        {
            if (v.Groups[1].Value.Contains("attached pic")) continue; // 음원에 든 앨범 그림
            m = Regex.Match(v.Groups[1].Value, @"[ ,](\d{2,5})x(\d{2,5})"); if (!m.Success) continue;
            p.HasVideo = true; p.Width = int.Parse(m.Groups[1].Value); p.Height = int.Parse(m.Groups[2].Value); break;
        }
        return p;
    }

    /// <summary>파형: FFmpeg가 8kHz 모노로 푼 소리를 흘려 읽으며 10ms마다 가장 큰 값만 남긴다(긴 파일도 메모리를 거의 안 씀). 돌려주는 값은 0~255, 길이는 실제로 풀린 소리 길이</summary>
    public static async Task<(byte[] peaks, double seconds)> Peaks(string file, CancellationToken cancel)
    {
        var exe = FfmpegService.Find() ?? throw new BridgeError("FFmpeg 실행 파일을 찾지 못했습니다.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-i", file, "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", "aresample=8000:async=1:first_pts=0", "-ac", "1", "-f", "s16le", "-" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi); FfmpegService.Track(p); int id = p.Id;
        try
        {
            using var stop = cancel.Register(() => { try { p.Kill(true); } catch { } });
            try { p.StandardInput.Close(); } catch { }
            var err = p.StandardError.ReadToEndAsync();
            return await Task.Run(async () =>
            {
                const int Bucket = 80; var list = new List<byte>(8192); var buf = new byte[1 << 16]; var s = p.StandardOutput.BaseStream;
                int have = 0, inBucket = 0, max = 0; long samples = 0;
                for (int n; (n = s.Read(buf, have, buf.Length - have)) > 0;)
                {
                    n += have; int even = n & ~1;
                    for (int i = 0; i < even; i += 2)
                    {
                        int v = Math.Abs((int)(short)(buf[i] | buf[i + 1] << 8)); if (v > max) max = v;
                        if (++inBucket == Bucket) { list.Add((byte)Math.Min(255, max >> 7)); inBucket = 0; max = 0; }
                    }
                    samples += even / 2; have = n - even; if (have == 1) buf[0] = buf[even];
                }
                if (inBucket > 0) list.Add((byte)Math.Min(255, max >> 7));
                await p.WaitForExitAsync(); cancel.ThrowIfCancellationRequested();
                if (samples == 0) throw new BridgeError("소리를 읽지 못했습니다: " + FfmpegService.Tail(await err, 300));
                double sec = samples / 8000.0; int want = (int)Math.Clamp(sec * 20, 800, 6000);
                if (list.Count <= want) return (list.ToArray(), sec);
                var o = new byte[want]; // 화면에 쓸 만큼만: 묶음마다 가장 큰 값
                for (int i = 0; i < want; i++) { byte m = 0; for (int k = (int)((long)i * list.Count / want), e = (int)((long)(i + 1) * list.Count / want); k < e; k++) if (list[k] > m) m = list[k]; o[i] = m; }
                return (o, sec);
            });
        }
        finally { FfmpegService.UntrackId(id); }
    }

    /// <summary>미리듣기용 WAV. 브라우저는 MP3·AAC의 중간 위치를 어림으로 찾아 합성 결과와 어긋나므로 위치가 정확한 형식으로 바꿔 들려준다. 긴 음원은 음질을 낮춰 크기를 막는다</summary>
    public static async Task<string> PreviewWav(string file, double seconds, string dir, CancellationToken cancel)
    {
        // mono|stereo: 한 채널은 한 채널 그대로 둔다(FFmpeg가 두 채널로 바꾸면 3dB 작아짐)
        var (rate, ch) = seconds <= 1200 ? ("44100", "mono|stereo") : seconds <= 7200 ? ("22050", "mono") : ("8000", "mono");
        Directory.CreateDirectory(dir); var o = Path.Combine(dir, "preview.wav");
        var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", file, "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", $"aresample={rate}:async=1:first_pts=0,aformat=channel_layouts={ch}", "-c:a", "pcm_s16le", o }, cancel: cancel);
        if (r.Cancelled) throw new OperationCanceledException();
        if (!r.Ok) throw new BridgeError("미리듣기 준비 실패: " + FfmpegService.Tail(r.Detail, 300));
        return o;
    }

    /// <summary>합성 조건 검사와 정리: 무음 영상은 원본 음소거로, 영상 끝을 넘는 조각은 영상 끝까지만</summary>
    public static void Normalize(MuxJob j)
    {
        if (!(j.Duration > 0)) throw new BridgeError("영상 길이를 읽지 못했습니다.");
        if (j.Mode is not ("mix" or "replace" or "mute")) throw new BridgeError("원본 소리 처리 방식이 올바르지 않습니다.");
        if (!j.HasAudio) j.Mode = "mute";
        if (!(j.OrigVolume >= 0 && j.OrigVolume <= 2)) throw new BridgeError("볼륨은 0~200% 사이여야 합니다.");
        if (j.Clips.Count is 0 or > 50) throw new BridgeError("추가할 오디오를 선택해 주세요.");
        foreach (var c in j.Clips)
        {
            if (!(c.Volume >= 0 && c.Volume <= 2)) throw new BridgeError("볼륨은 0~200% 사이여야 합니다.");
            if (!(c.Start >= 0) || !(c.End - c.Start >= MinLen) || c.End > 360000) throw new BridgeError("오디오 구간이 올바르지 않습니다.");
            if (!(c.At >= 0) || !(j.Duration - c.At >= MinLen)) throw new BridgeError("삽입 시점이 영상 길이를 벗어났습니다.");
            c.End = Math.Min(c.End, c.Start + j.Duration - c.At); double len = c.End - c.Start;
            c.FadeIn = Math.Clamp(double.IsFinite(c.FadeIn) ? c.FadeIn : 0, Math.Min(Soft, len / 2), len / 2);
            c.FadeOut = Math.Clamp(double.IsFinite(c.FadeOut) ? c.FadeOut : 0, Math.Min(Soft, len / 2), len / 2);
        }
    }

    public static string Filter(MuxJob j)
    {
        // 형식이 다른 음원도 48kHz 스테레오로 맞춘 뒤 다룬다. 한 채널은 양쪽에 그대로 복사한다(자동 변환은 3dB 작아짐)
        static string Same(bool mono) => "aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=" + (mono ? "mono,pan=stereo|c0=c0|c1=c0" : "stereo");
        var f = new System.Text.StringBuilder();
        if (j.Mode == "mute") f.Append("anullsrc=r=48000:cl=stereo");
        else
        {
            f.Append("[0:a:0]").Append(Same(j.Mono)).Append(",volume=").Append(N(j.OrigVolume));
            // 구간 교체: 5ms 단위로 나눠 구간 바깥 15ms에 걸쳐 줄이고 키운다
            if (j.Mode == "replace")
            {
                f.Append(",asetnsamples=n=240:p=0");
                foreach (var c in j.Clips) f.Append($",volume=volume='max(clip(({N(c.At)}-t)/0.015,0,1),clip((t-{N(c.At + c.End - c.Start)})/0.015,0,1))':eval=frame");
            }
            f.Append(",apad");
        }
        f.Append($",atrim=end={N(j.Duration)}[o]");
        for (int i = 0; i < j.Clips.Count; i++)
        {
            var c = j.Clips[i]; double len = c.End - c.Start;
            f.Append($";[{i + 1}:a:0]{Same(c.Mono)},atrim={(c.Exact ? $"end={N(len)}" : $"start={N(c.Start)}:end={N(c.End)},asetpts=PTS-STARTPTS")},afade=t=in:st=0:d={N(c.FadeIn)},afade=t=out:st={N(len - c.FadeOut)}:d={N(c.FadeOut)},volume={N(c.Volume)},adelay={(long)Math.Round(c.At * 48000)}S:all=1[c{i}]");
        }
        // normalize=0: 섞을 때 소리를 반으로 줄이지 않는다. 대신 넘치는 소리는 alimiter가 누른다(level=0: 작은 소리를 키우지 않음)
        f.Append(";[o]").Append(string.Concat(j.Clips.Select((_, i) => $"[c{i}]"))).Append($"amix=inputs={j.Clips.Count + 1}:normalize=0:duration=first:dropout_transition=0,alimiter=limit=0.97:level=0[a]");
        return f.ToString();
    }

    public static List<string> Args(MuxJob j, string output)
    {
        var a = new List<string> { "-hide_banner", "-y", "-i", j.Video };
        // 위치를 어림으로 찾는 형식은 처음부터 풀면서 필터(atrim)로 자른다
        foreach (var c in j.Clips) a.AddRange(c.Exact ? new[] { "-ss", N(c.Start), "-t", N(c.End - c.Start), "-i", c.Path } : new[] { "-t", N(c.End + 1), "-i", c.Path });
        a.AddRange(new[] { "-filter_complex", Filter(j), "-map", "0:v:0", "-map", "[a]", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output });
        return a;
    }

    /// <summary>합성한다. 끝까지 된 것만 결과 자리에 놓이게 같은 폴더의 임시 이름으로 만든 뒤 바꾼다. 덮어쓸 파일을 다른 프로그램이 열어 두었으면 번호를 붙여 남긴다. 돌려주는 path가 실제로 저장된 자리</summary>
    public static async Task<(RunResult r, string path)> Run(MuxJob j, string output, bool overwrite, Action<string> onLine, CancellationToken cancel)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)), ".capstudio-" + Guid.NewGuid().ToString("N")[..8] + ".mp4");
        Program.TempFiles[tmp] = true;
        try
        {
            var r = await FfmpegService.RunAsync(Args(j, tmp), onLine, cancel: cancel);
            if (r.Cancelled) throw new OperationCanceledException();
            if (r.Ok)
            {
                try { File.Move(tmp, output, overwrite); }
                catch (Exception e) when (File.Exists(output) && e is IOException or UnauthorizedAccessException) { output = Store.UniquePath(Path.GetDirectoryName(output), Path.GetFileName(output)); File.Move(tmp, output); }
            }
            return (r, output);
        }
        finally { try { File.Delete(tmp); Program.TempFiles.TryRemove(tmp, out _); } catch { } }
    }
}
