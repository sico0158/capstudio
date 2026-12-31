using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 9(2026-12-24 Head 항목 546): 오디오 합성 2트랙 화면.
//  mux    불러오기 3길·미리보기·자르기와 배치(실제 마우스·키)·싱크 재생·실행 취소·저장 위치·좁은 창
//  muxout 합성 결과의 위치·주파수·길이·소요 시간, 부분 요청(Range), 음원 형식별 이동
static partial class TestRunner
{
    const int Rate = 48000;
    static async Task<string> Make(string name, params string[] args)
    {
        var o = Path.Combine(Store.DataDir, name); var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y" }.Concat(args).Append(o).ToArray(), timeoutMs: 90000);
        if (!r.Ok) throw new Exception("시험 파일 만들기 실패 " + name + ": " + FfmpegService.Tail(r.Detail, 300)); return o;
    }
    static async Task<float[]> Pcm(string file)
    {
        var o = Path.Combine(Store.WorkDir, "pcm-" + Guid.NewGuid().ToString("N")[..6] + ".raw"); await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", file, "-map", "0:a:0", "-af", "pan=mono|c0=c0", "-ar", Rate.ToString(), "-f", "f32le", o });
        if (!File.Exists(o)) return Array.Empty<float>(); var b = File.ReadAllBytes(o); File.Delete(o); var f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, f.Length * 4); return f;
    }
    /// <summary>한 주파수의 진폭(0~1). at초부터 n표본</summary>
    static double Amp(float[] x, double at, double hz, int n = 4800)
    {
        double s = 0, c = 0; int i0 = (int)(at * Rate); for (int i = 0; i < n; i++) { double v = i0 + i < x.Length && i0 + i >= 0 ? x[i0 + i] : 0, w = 2 * Math.PI * hz * i / Rate; s += v * Math.Sin(w); c += v * Math.Cos(w); } return 2 * Math.Sqrt(s * s + c * c) / n;
    }
    /// <summary>그 주파수가 처음·마지막으로 들리는 시각(10ms 창 가운데)</summary>
    static (double from, double to) Span(float[] x, double hz, double min)
    {
        double a = -1, b = -1; for (int i = 0; i + 480 <= x.Length; i += 120) if (Amp(x, (double)i / Rate, hz, 480) > min) { double t = (i + 240.0) / Rate; if (a < 0) a = t; b = t; } return (a, b);
    }
    static Task<string> Tone(string name, params string[] codec) => Make(name, new[] { "-f", "lavfi", "-i", "aevalsrc='if(between(t,3,5),0.125*sin(2*PI*3500*t),0)':d=20:s=48000" }.Concat(codec).ToArray());
    static Task<string> Mp4(string name, int sec, bool sound, string size = "1920x1080") => Make(name, new[] { "-f", "lavfi", "-i", $"testsrc2=s={size}:r=30:d={sec}" }.Concat(sound ? new[] { "-f", "lavfi", "-i", $"sine=f=500:r=44100:d={sec}", "-c:a", "aac" } : Array.Empty<string>()).Concat(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p" }).ToArray());
    /// <summary>합성이 몇 초 걸리게 긴 MP4(1시간, 1초에 한 장)</summary>
    static Task<string> LongMp4(string name) => Make(name, "-f", "lavfi", "-i", "color=c=gray:s=160x90:r=1:d=3600", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p");
    static Task<JsonNode> MuxCall(EditorForm f, JsonObject a) => Js(f, $"gifStudioDesktop.mux({a.ToJsonString()}).catch(e => ({{ ok: false, error: e.message }}))");
    static JsonObject MuxArgs(string video, string audio, double start, double end, double at, string mode, string output, double ov = 1, double av = 1, double fi = 0, double fo = 0) => new()
    { ["video"] = video, ["mode"] = mode, ["origVolume"] = ov, ["output"] = output, ["clips"] = new JsonArray(new JsonObject { ["audio"] = audio, ["start"] = start, ["end"] = end, ["at"] = at, ["volume"] = av, ["fadeIn"] = fi, ["fadeOut"] = fo }) };

    static async Task MuxOut()
    {
        UseTestFolders(); string dir = Store.VideoFolder(); var f = await OpenReady("mux");
        var made = await Task.WhenAll(Mp4("원본 소리 있음 10s.mp4", 10, true), Mp4("silent10.mp4", 10, false), Tone("tone.wav"), Tone("mono22.mp3", "-ar", "22050", "-ac", "1", "-q:a", "4"), Tone("stereo.m4a", "-af", "pan=stereo|c0=c0|c1=c0", "-c:a", "aac", "-b:a", "192k"), Tone("adts.aac", "-c:a", "aac")); string clip = made[0], silent = made[1], tone = made[2], mp3 = made[3]; // clip·tone은 한 채널
        double srcLen = await Recorder.DurationOf(clip);

        // ---- 부분 요청 계산 ----
        string R(string h, long n) => EditorForm.ParseRange(h, n) is var (a, b) ? $"{a}-{b}" : "없음"; const long M4 = 4 << 20;
        var ranges = string.Join(" ", R("bytes=0-", 100), R("bytes=10-19", 100), R("bytes=90-500", 100), R("bytes=-10", 100), R("bytes=-500", 100), R("bytes=100-", 100), R("bytes=5-2", 100), R("bytes=-", 100), R("items=0-1", 100), R("bytes=0-", 0), R("bytes=8-", M4 * 3));
        Check("부분 요청 계산: 처음·가운데·끝·뒤에서·파일 밖·잘못된 글·4MB 상한", ranges == $"0-99 10-19 90-99 90-99 0-99 없음 없음 없음 없음 없음 8-{8 + M4 - 1}", ranges);

        // ---- 세 방식과 무음 MP4: 원본 500Hz, 추가 3500Hz(음원 3~5초에만 소리). 3.5~4.5초를 잘라 4.2초에 놓음 ----
        var cases = new (string name, string video, string audio, string mode, double inO, double outO, double ov, double av)[] {
            ("섞기", clip, tone, "mix", 1, 1, 1, 1), ("구간 교체", clip, tone, "replace", 0, 1, 1, 1), ("원본 음소거", clip, tone, "mute", 0, 0, 1, 1), ("무음 MP4(섞기로 보내도 음소거)", silent, tone, "mix", 0, 0, 1, 1), ("볼륨 원본 50%·추가 200%", clip, tone, "mix", .5, .5, .5, 2), ("모노 22kHz 가변 비트레이트 MP3", clip, mp3, "mix", 1, 1, 1, 1), ("스테레오 M4A", clip, made[4], "mix", 1, 1, 1, 1), ("AAC", clip, made[5], "mix", 1, 1, 1, 1) };
        int k = 0;
        foreach (var c in cases)
        {
            var o = Path.Combine(dir, $"mode-{k++}.mp4"); var r = await MuxCall(f, MuxArgs(c.video, c.audio, 3.5, 4.5, 4.2, c.mode, o, c.ov, c.av)); if (!B(r["ok"])) { Check(c.name, false, r); continue; }
            var x = await Pcm(o); var (a, b) = Span(x, 3500, .03); const double U = .125; double o1 = Amp(x, 1, 500), o2 = Amp(x, 4.65, 500), o3 = Amp(x, 8, 500), t0 = Amp(x, 1, 3500), t1 = Amp(x, 4.65, 3500), t2 = Amp(x, 8, 3500), len = await Recorder.DurationOf(o);
            bool Near(double v, double want) => Math.Abs(v - want * U) < .012;
            Check($"{c.name}: 삽입 위치 ±50ms · 구간 안팎의 500Hz·3500Hz 크기 · 길이 ±0.1초", Math.Abs(a - 4.2) <= .05 && Math.Abs(b - 5.2) <= .05 && Near(o1, c.outO) && Near(o3, c.outO) && Near(o2, c.inO) && Near(t1, c.av) && t0 < .003 && t2 < .003 && Math.Abs(len - srcLen) <= .1,
                $"3500Hz {a:F3}~{b:F3}초 · 500Hz 밖 {o1:F3}/{o3:F3} 안 {o2:F3} · 3500Hz 안 {t1:F3} 밖 {t0:F4} · {len:F2}초");
        }
        // 구간 교체는 구간 바로 바깥 원본을 안 지움
        { var x = await Pcm(Path.Combine(dir, "mode-1.mp4")); double before = Amp(x, 4.1, 500, 2400), after = Amp(x, 5.25, 500, 2400); Check("구간 교체: 구간 50ms 바깥은 원본 그대로", before > .11 && after > .11, $"{before:F3} {after:F3}"); }

        { var z = Path.Combine(dir, "zero.mp4"); var r = await MuxCall(f, MuxArgs(clip, tone, 3, 5, 0, "replace", z)); var x = await Pcm(z); var s = Span(x, 3500, .03); Check("삽입 시점 0초: 처음부터 들리고 2초에 끝남", B(r["ok"]) && s.from <= .05 && Math.Abs(s.to - 2) <= .05 && Amp(x, 1, 500) < .003 && Amp(x, 5, 500) > .11, $"{s.from:F3}~{s.to:F3}"); }

        // ---- 영상 끝을 넘는 오디오 · 페이드 · 큰 소리 ----
        var over = Path.Combine(dir, "over.mp4"); var ro = await MuxCall(f, MuxArgs(clip, tone, 3, 20, 9.2, "mix", over)); double overLen = await Recorder.DurationOf(over); var ox = await Pcm(over); var os = Span(ox, 3500, .03);
        Check("영상보다 긴 오디오: 영상 길이 유지(±0.1초), 끝까지 들림", B(ro["ok"]) && Math.Abs(overLen - srcLen) <= .1 && Math.Abs(os.from - 9.2) <= .05 && os.to > 9.9, $"{overLen:F2}초 {os.from:F2}~{os.to:F2}");
        var fade = Path.Combine(dir, "fade.mp4"); await MuxCall(f, MuxArgs(silent, tone, 3, 5, 2, "mute", fade, 1, 1, 1, 1)); var fx = await Pcm(fade); double f1 = Amp(fx, 2.2, 3500), f2 = Amp(fx, 2.95, 3500), f3 = Amp(fx, 3.7, 3500);
        Check("페이드 인·아웃 1초: 앞뒤는 작고 가운데가 큼", f1 is > .02 and < .045 && f2 > .11 && f3 is > .02 and < .05, $"{f1:F3} {f2:F3} {f3:F3}");
        var loud = await Make("loud.wav", "-f", "lavfi", "-i", "aevalsrc='0.9*sin(2*PI*3500*t)':d=3:s=48000"); var lo = Path.Combine(dir, "loud.mp4"); await MuxCall(f, MuxArgs(clip, loud, 0, 3, 1, "mix", lo, 2, 2)); var peak = (await Pcm(lo)).Max(Math.Abs);
        Check("큰 소리를 200%로 섞어도 최대 크기를 넘지 않음", peak is > .8f and <= 1.02f, $"{peak:F3}");

        // ---- 영상은 그대로 복사 · 저장 위치 · 덮어쓰기 · 최근 항목 · 잘못된 값 ----
        async Task<string> VHash(string p) { var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-loglevel", "error", "-i", p, "-map", "0:v:0", "-c", "copy", "-f", "md5", "-" }); return r.Detail.Trim(); }
        var h1 = await VHash(clip); var h2 = await VHash(Path.Combine(dir, "mode-0.mp4")); Check("영상은 다시 인코딩하지 않음(영상 데이터 MD5 같음)", h1.StartsWith("MD5=") && h1 == h2, h1 + " " + h2);
        var au = MuxArgs(clip, tone, 3, 4, 1, "mix", null); var a1 = await MuxCall(f, au.DeepClone().AsObject()); var a2 = await MuxCall(f, au.DeepClone().AsObject()); string n1 = Sn(a1["output"]), n2 = Sn(a2["output"]);
        Check("저장 위치를 안 정하면 영상 저장 폴더에 번호를 붙여 저장", Path.GetFileName(n1) == "원본 소리 있음 10s_audio.mp4" && Path.GetFileName(n2) == "원본 소리 있음 10s_audio (1).mp4" && PathGuard.Same(Path.GetDirectoryName(n1), dir), $"{n1} · {n2}");
        Check("합성한 파일이 최근 항목 맨 위", PathGuard.Same(Store.Recent()[0].path, n2) && Store.Recent()[0].kind == "video", Store.Recent()[0].path);
        var bads = new JsonObject(); async Task Bad(string name, JsonObject a) => bads[name] = Sn((await MuxCall(f, a))["error"]);
        await Bad("영상 덮어쓰기", MuxArgs(clip, tone, 3, 4, 1, "mix", clip)); await Bad("음원 덮어쓰기", MuxArgs(clip, clip, 3, 4, 1, "mix", clip)); await Bad("확장자", MuxArgs(clip, tone, 3, 4, 1, "mix", Path.Combine(dir, "x.avi"))); await Bad("거꾸로 된 구간", MuxArgs(clip, tone, 4, 3, 1, "mix", null)); await Bad("영상 밖 시점", MuxArgs(clip, tone, 3, 4, 10, "mix", null)); await Bad("볼륨", MuxArgs(clip, tone, 3, 4, 1, "mix", null, 3)); await Bad("방식", MuxArgs(clip, tone, 3, 4, 1, "nope", null)); await Bad("없는 파일", MuxArgs(clip, "Z:/없음.mp3", 3, 4, 1, "mix", null));
        Check("잘못된 값은 이유와 함께 거절하고 원본은 그대로", bads.All(kv => Sn(kv.Value) is { Length: > 5 } s && s != "null") && await VHash(clip) == h1, bads);
        Check("임시 파일이 저장 폴더에 안 남음", !Directory.GetFiles(dir, ".capstudio-*").Any(), string.Join(",", Directory.GetFiles(dir, ".capstudio-*")));
        // 덮어쓰기로 고른 파일을 다른 프로그램이 열어 둠: 결과를 버리지 않고 번호를 붙임
        { var held = Path.Combine(dir, "held.mp4"); File.WriteAllText(held, "old"); JsonNode r; using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read)) r = await MuxCall(f, MuxArgs(clip, tone, 3, 4, 1, "mix", held)); Check("덮어쓸 파일이 열려 있으면 번호를 붙여 저장", B(r["ok"]) && Path.GetFileName(Sn(r["output"])) == "held (1).mp4" && File.ReadAllText(held) == "old", r["output"]); }
        // 원본 계약(offset·speed): 새 인자 없이 부르면 옛 동작 그대로(원본 소리는 빠지고 0초부터)
        var leg = Path.Combine(dir, "legacy.mp4"); var lr = await MuxCall(f, new JsonObject { ["video"] = clip, ["audio"] = tone, ["output"] = leg, ["offset"] = "2", ["speed"] = "1" }); var lx = await Pcm(leg); var ls = Span(lx, 3500, .03);
        Check("옛 인자(offset·speed)만으로 불러도 전처럼 됨", B(lr["ok"]) && Math.Abs(ls.from - 1) <= .05 && Amp(lx, 1.5, 500) < .003, $"{ls.from:F2}초");

        // ---- 소요 시간: 10초 1080p 합성 3초·파형 1초 이내, 긴 음원 ----
        var times = new List<double>(); for (int i = 0; i < 3; i++) { var sw = Stopwatch.StartNew(); await MuxCall(f, MuxArgs(clip, tone, 3, 5, 4, "replace", Path.Combine(dir, $"time{i}.mp4"))); times.Add(sw.Elapsed.TotalSeconds); }
        double ms1 = Dn((await Js(f, $"capStudio.mediaPeaks({Q(clip)}, 'video')"))["ms"]);
        var longMp3 = await Make("long10m.mp3", "-f", "lavfi", "-i", "anoisesrc=d=600:a=0.3:r=44100", "-ac", "2", "-q:a", "3"); double ms2 = Dn((await Js(f, $"capStudio.mediaPeaks({Q(longMp3)}, 'audio')"))["ms"]);
        Note("muxSeconds", times.Max()); Note("peaksMs", ms1); Note("peaksLongMs", ms2);
        Check("10초 1080p 합성 3초 이내 · 파형 1초 이내", times.Max() <= 3 && ms1 <= 1000, $"합성 {string.Join("/", times.Select(t => t.ToString("F2")))}초 · 파형 {ms1}ms · 10분 MP3 파형 {ms2}ms");

        // ---- 큰 MP4 이동: 밝기가 시각을 뜻하는 영상(lum = 16 + 7*초)으로 옮긴 자리의 화면까지 확인 ----
        var big = await Make("big.mp4", "-f", "lavfi", "-i", "nullsrc=s=32x18:r=30:d=30,geq=lum='16+7*T':cb=128:cr=128,scale=1920:1080:flags=neighbor,noise=alls=22:allf=t", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-b:v", "30M", "-g", "60"); long size = new FileInfo(big).Length; int req0 = EditorForm.RangeRequests;
        var sk = await Js(f, $$"""
            (async () => { const i = await capStudio.mediaInfo({{Q(big)}}), e = document.createElement('video'); e.muted = true; e.preload = 'auto'; const t0 = performance.now(); e.src = i.url; await new Promise((r, j) => { e.onloadeddata = r; e.onerror = () => j(new Error('영상 오류 ' + e.error.message)); }); const open = performance.now() - t0;
              const c = document.createElement('canvas'); c.width = 64; c.height = 36; const x = c.getContext('2d', { willReadFrequently: true }), out = [];
              for (const t of [27.5, 3.2, 18.4, 29.4, 0.5, 12.1, 24.7, 7.9]) { const s = performance.now(); const shown = new Promise(r => { const f = (n, m) => Math.abs(m.mediaTime - t) < .06 ? r() : e.requestVideoFrameCallback(f); e.requestVideoFrameCallback(f); }); e.currentTime = t; await Promise.race([shown, new Promise(r => setTimeout(r, 5000))]); const ms = performance.now() - s; x.drawImage(e, 0, 0, 64, 36); const d = x.getImageData(0, 0, 64, 36).data; let n = 0; for (let k = 0; k < d.length; k += 4) n += d[k]; out.push({ t, at: e.currentTime, ms: Math.round(ms), sec: (n / (d.length / 4) * 219 / 255) / 7 }); }
              const seek = e.seekable.length ? e.seekable.end(0) : 0; e.removeAttribute('src'); e.load(); return { open: Math.round(open), seek, out }; })()
            """);
        var jumps = sk["out"].AsArray(); Note("bigSeek", sk);
        Check("큰 MP4: 어느 자리로 옮겨도 1초 안에 그 자리 화면이 나옴(부분 요청 206)", size > 50e6 && EditorForm.RangeRequests > req0 && Dn(sk["seek"]) > 29 && jumps.All(j => Dn(j["ms"]) < 1000 && Math.Abs(Dn(j["at"]) - Dn(j["t"])) < .05 && Math.Abs(Dn(j["sec"]) - Dn(j["t"])) < 1), $"{size / 1048576}MB · 부분 요청 {EditorForm.RangeRequests - req0}번 · {sk.ToJsonString()}");

        // ---- 음원 형식별: 형식 이름(MIME)·길이·그 자리로 이동 ----
        var forms = new (string ext, string type, string[] codec)[] { ("mp3", "audio/mpeg", new[] { "-q:a", "2" }), ("wav", "audio/wav", new[] { "-c:a", "pcm_s16le" }), ("m4a", "audio/mp4", new[] { "-c:a", "aac" }), ("aac", "audio/aac", new[] { "-c:a", "aac" }), ("ogg", "audio/ogg", new[] { "-c:a", "libvorbis" }), ("flac", "audio/flac", new[] { "-c:a", "flac" }) };
        var files = await Task.WhenAll(forms.Select(x => Tone("fmt." + x.ext, x.codec)));
        for (int i = 0; i < forms.Length; i++)
        {
            var r = await Js(f, $$"""
                (async () => { const i = await capStudio.mediaInfo({{Q(files[i])}}), h = await fetch(i.url, { headers: { Range: 'bytes=0-9' } }), body = (await h.arrayBuffer()).byteLength; const ok = await csPage.loadAudio({{Q(files[i])}}), e = document.getElementById('a'); const ready = await __until(() => e.readyState >= 1 && e.getAttribute('src'), 15000); e.currentTime = 12; await __until(() => !e.seeking, 5000);
                  return { status: h.status, type: h.headers.get('content-type'), range: h.headers.get('content-range'), body, ok, ready, at: e.currentTime, dur: e.duration, seconds: csPage.state().audio.dur, peaks: csPage.state().audio.peaks, wav: /preview\.wav$/.test(e.src) }; })()
                """);
            bool conv = forms[i].ext is "mp3" or "aac";
            Check($"{forms[i].ext}: 206·{forms[i].type} · 길이 20초 · 12초로 이동{(conv ? " · 정확한 WAV로 바꿔 들음" : "")}", Dn(r["status"]) == 206 && Sn(r["type"]) == forms[i].type && Sn(r["range"]).StartsWith("bytes 0-9/") && Dn(r["body"]) == 10 && B(r["ok"]) && B(r["ready"]) && Math.Abs(Dn(r["at"]) - 12) < .05 && Math.Abs(Dn(r["seconds"]) - 20) < .12 && Math.Abs(Dn(r["dur"]) - 20) < .15 && Dn(r["peaks"]) >= 400 && B(r["wav"]) == conv, r);
        }
        // 합성 중 앱 종료(TrayHost.Quit이 부르는 순서 그대로): 사용자 폴더에 임시 파일이 안 남음
        var lg = await LongMp4("long60m.mp4"); _ = MuxCall(f, MuxArgs(lg, longMp3, 0, 600, 0, "mix", Path.Combine(dir, "quit.mp4"))); bool mid = await Until(() => Directory.GetFiles(dir, ".capstudio-*").Any(x => new FileInfo(x).Length > 0), 8000); FfmpegService.KillAll(); Program.CleanTemp(); Check("합성 중 종료해도 저장 폴더에 임시 파일이 안 남음", mid && !Directory.GetFiles(dir, ".capstudio-*").Any() && !File.Exists(Path.Combine(dir, "quit.mp4")), mid); await Wait(500);
        // 미리듣기 변환 도중 창 닫기
        string[] Wavs() => Directory.GetDirectories(Store.WorkDir, "mux-*"); await Js(f, "csPage.clear()"); await Wait(300); int w0 = Wavs().Length; await Js(f, $"void csPage.loadAudio({Q(longMp3)})"); bool conv0 = await Until(() => Wavs().Length > w0, 15000); bool off = B(await Js(f, "document.getElementById('solo').disabled && document.getElementById('solo').textContent === '준비 중'")); Check("MP3 미리듣기 준비 중에는 [미리듣기]가 꺼지고 '준비 중'", conv0 && off, $"{conv0} {off}");
        f.Close(); await Wait(1500); Check("변환 도중 창을 닫아도 미리듣기 임시 파일이 남지 않음", !Directory.GetDirectories(Store.WorkDir, "mux-*").Any(), string.Join(",", Directory.GetDirectories(Store.WorkDir, "mux-*")));
    }

    static async Task MuxView()
    {
        UseTestFolders(); string dir = Store.VideoFolder(); var made = await Task.WhenAll(Mp4("화면 녹화 (1).mp4", 10, true), Mp4("silent8.mp4", 8, false, "640x360"), Tone("효과음 톤.wav"), Tone("tone.mp3", "-q:a", "3")); string clip = made[0], silent = made[1], tone = made[2], mp3 = made[3];
        Store.AddRecent("video", silent); Store.AddRecent("gif", Path.Combine(Store.DataDir, "x.gif"));
        var f = await OpenReady("mux"); f.Size = new Size(1280, 800); await Wait(500); var mark = await Js(f, "JSON.stringify(csPage.state())"); await Shot(f, "mux-empty");
        async Task<JsonNode> St() => await Js(f, "csPage.state()");
        async Task<double[]> At(string sel, double fx = .5, double fy = .5) { var r = await Js(f, $"(() => {{ const b = document.querySelector({Q(sel)}).getBoundingClientRect(), o = frameElement.getBoundingClientRect(); return [o.left + b.left + b.width * {N(fx)}, o.top + b.top + b.height * {N(fy)}]; }})()"); return new[] { Dn(r[0]), Dn(r[1]) }; }
        static string N(double d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture);
        async Task Drag(double x0, double y, double x1, int steps = 8) { await Mouse(f, "mouseMoved", x0, y); await Mouse(f, "mousePressed", x0, y); for (int i = 1; i <= steps; i++) { await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = x0 + (x1 - x0) * i / steps, ["y"] = y, ["button"] = "left", ["buttons"] = 1 }); await Wait(16); } await Mouse(f, "mouseReleased", x1, y); await Wait(120); }
        async Task Click(string sel) { var p = await At(sel); await Mouse(f, "mouseMoved", p[0], p[1]); await Mouse(f, "mousePressed", p[0], p[1]); await Mouse(f, "mouseReleased", p[0], p[1]); await Wait(120); }
        async Task Type(string sel, string text) { await Click(sel); await Js(f, $"document.querySelector({Q(sel)}).select()"); await Cdp(f, "Input.insertText", new JsonObject { ["text"] = text }); await Cdp(f, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyDown", ["key"] = "Enter", ["code"] = "Enter", ["windowsVirtualKeyCode"] = 13, ["text"] = "\r" }); await Cdp(f, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyUp", ["key"] = "Enter", ["code"] = "Enter", ["windowsVirtualKeyCode"] = 13 }); await Wait(100); await Js(f, "document.activeElement.blur()"); }
        async Task DropFile(string sel, params string[] files) { var p = await At(sel); var arr = new JsonArray(); foreach (var x in files) arr.Add(x); foreach (var t in new[] { "dragEnter", "dragOver", "drop" }) await Cdp(f, "Input.dispatchDragEvent", new JsonObject { ["type"] = t, ["x"] = p[0], ["y"] = p[1], ["data"] = new JsonObject { ["items"] = new JsonArray(), ["files"] = arr.DeepClone(), ["dragOperationsMask"] = 1 } }); }
        // 첫 프레임이 화면에 실제로 보이는가(영상 칸 픽셀이 한 색이 아님)
        const string Seen = "(async () => { const v = $$('v'); if (!await __until(() => v.readyState >= 2 && v.videoWidth, 10000)) return 0; const c = document.createElement('canvas'); c.width = 64; c.height = 36; const x = c.getContext('2d'); x.drawImage(v, 0, 0, 64, 36); const d = x.getImageData(0, 0, 64, 36).data, s = new Set(); for (let i = 0; i < d.length; i += 4) s.add(d[i] >> 4 << 8 | d[i + 1] >> 4 << 4 | d[i + 2] >> 4); return v.getBoundingClientRect().height > 100 ? s.size : 0; })()";
        await Js(f, "window.$$ = id => document.getElementById(id)");

        // ---- 불러오기 3길 ----
        var s0 = await St(); Check("처음: 파일 없음, 합성 단추 꺼짐, 잃을 작업 없음", s0["video"] == null && s0["audio"] == null && B(await Js(f, "$$('run').disabled")) && f.Work == null && B(s0["ff"]), mark);
        Dialogs.TestAnswers.Enqueue(clip); await Click("#dropVideo"); bool l1 = B(await Js(f, "__until(() => csPage.state().video, 8000)")); double see1 = Dn(await Js(f, Seen)); var s1 = await St();
        Check("파일 열기로 MP4: 이름·크기·길이·원본 소리 표시, 미리보기 화면", l1 && see1 > 8 && PathGuard.Same(Sn(s1["video"]["path"]), clip) && Math.Abs(Dn(s1["video"]["dur"]) - 10) < .1 && Sn(await Js(f, "$$('meta').textContent")).Contains("1920×1080") && Sn(await Js(f, "$$('origBadge').textContent")) == "원본 소리 있음" && f.Work == EditorForm.MuxWork, $"색 {see1} {Sn(await Js(f, "$$('meta').textContent"))} {f.Work}");
        Check("썸네일 10장·원본 파형", B(await Js(f, "__until(() => { const s = csPage.state(); return s.film === 10 && s.video.peaks >= 400; }, 20000)")), await St());
        await Js(f, "csPage.clear()"); await DropFile("#preview", clip); bool l2 = B(await Js(f, "__until(() => csPage.state().video, 8000)")); double see2 = Dn(await Js(f, Seen)); Check("끌어다 놓기로 MP4: 실제 경로까지, 미리보기 화면", l2 && see2 > 8 && PathGuard.Same(Sn((await St())["video"]["path"]), clip), see2);
        await DropFile("#audioSec", tone); bool l3 = B(await Js(f, "__until(() => csPage.state().audio && csPage.state().audio.peaks, 8000)")); var s3 = await St(); Check("오디오 칸에 끌어다 놓기: 영상 길이에 맞춰 0~10초로 잘림", l3 && Math.Abs(Dn(s3["audio"]["dur"]) - 20) < .05 && Math.Abs(Dn(s3["clip"]["end"]) - Dn(s3["video"]["dur"])) < .02 && !B(s3["over"]), s3);
        await DropFile("#preview", Path.Combine(Store.DataDir, "settings.json")); await Wait(700); Check("지원하지 않는 파일을 놓아도 불러온 것은 그대로", PathGuard.Same(Sn((await St())["audio"]["path"]), tone) && B(await Js(f, "!!window.csPage")), Sn(await Js(f, "document.querySelector('.toast') && document.querySelector('.toast').textContent")));
        await Click("#recentBtn"); await Js(f, "__until(() => 'open' in $$('recentPop').dataset, 3000)"); await Wait(350); await Shot(f, "mux-recent"); var rec = Sn(await Js(f, "[...document.querySelectorAll('#recentPop button')].map(b => b.firstChild.textContent).join()")); await Click("#recentPop button");
        bool l4 = B(await Js(f, "__until(() => /silent8/.test(csPage.state().video.name), 8000)")); double see3 = Dn(await Js(f, Seen)); var s4 = await St();
        Check("최근 파일로 MP4: MP4만 목록에, 한 번 눌러 불러옴", rec == "silent8.mp4" && l4 && see3 > 8, $"{rec} {see3}");
        await KeyIn(f, " ", "Space", 0x20, 0); await Wait(300); bool rp = B((await St())["playing"]); await KeyIn(f, " ", "Space", 0x20, 0); await Wait(100); Check("최근 파일을 마우스로 고른 뒤 Space는 재생·일시정지", rp && !B((await St())["playing"]) && !B(await Js(f, "'open' in $$('recentPop').dataset")));
        await Click("#recentBtn"); await Js(f, "document.querySelector('#recentPop button').focus()"); await Cdp(f, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyDown", ["key"] = "Escape", ["code"] = "Escape", ["windowsVirtualKeyCode"] = 27 }); Check("최근 파일 목록에서 Esc: 닫히고 초점이 단추로", B(await Js(f, "!('open' in $$('recentPop').dataset) && document.activeElement === $$('recentBtn')"))); await Js(f, "document.activeElement.blur()");
        Check("무음 MP4: 원본 음소거로 고정(다른 방식·원본 볼륨 꺼짐)", Sn(s4["mode"]) == "mute" && B(await Js(f, "$$('mode').children[0].disabled && $$('mode').children[1].disabled && !$$('mode').children[2].disabled && $$('mode').children[2].getAttribute('aria-pressed') === 'true' && $$('origVol').disabled && $$('hearOrig').disabled && $$('origBadge').textContent === '원본 소리 없음'")), Sn(s4["mode"])); await Shot(f, "mux-silent");

        // ---- 자르기·배치: 실제 마우스 ----
        await Js(f, $"csPage.loadVideo({Q(clip)})"); await Js(f, "__until(() => csPage.state().film === 10, 20000)"); await Wait(200); Check("소리 있는 MP4로 바꾸면 섞기로 돌아옴", Sn((await St())["mode"]) == "mix");
        async Task DragHandle(string sel, string box, double sec, double total) { var p = await At(sel); var w = Dn(await Js(f, $"document.querySelector({Q(box)}).clientWidth")); await Drag(p[0], p[1], p[0] + sec / total * w); }
        await DragHandle("#trimL", "#trim", 3, 20); await DragHandle("#trimR", "#trim", -4, 20); var d1 = await St(); Check("오른쪽 파형 손잡이 끌기: 시작 +3초·끝 -4초", Math.Abs(Dn(d1["clip"]["start"]) - 3) < .08 && Math.Abs(Dn(d1["clip"]["end"]) - 6) < .08, d1["clip"]);
        var body = await At("#clip"); double lane = Dn(await Js(f, "$$('aLane').clientWidth")); await Drag(body[0], body[1], body[0] + 4 / 10.0 * lane); var d2 = await St(); Check("타임라인 조각 끌기: 삽입 시점 +4초, 자른 구간은 그대로", Math.Abs(Dn(d2["clip"]["at"]) - 4) < .05 && Dn(d2["clip"]["start"]) == Dn(d1["clip"]["start"]) && Dn(d2["clip"]["end"]) == Dn(d1["clip"]["end"]), d2["clip"]);
        await DragHandle("#clip .h[data-h=l]", "#aLane", 1, 10); var d3 = await St(); await DragHandle("#clip .h[data-h=r]", "#aLane", -.5, 10); var d4 = await St();
        Check("조각 왼쪽 손잡이: 시작과 삽입 시점이 같이 +1초(소리 위치 유지) · 오른쪽 손잡이: 끝 -0.5초", Math.Abs(Dn(d3["clip"]["start"]) - Dn(d2["clip"]["start"]) - 1) < .05 && Math.Abs(Dn(d3["clip"]["at"]) - Dn(d2["clip"]["at"]) - 1) < .05 && Math.Abs(Dn(d4["clip"]["end"]) - Dn(d3["clip"]["end"]) + .5) < .05 && Dn(d4["clip"]["at"]) == Dn(d3["clip"]["at"]), $"{d3["clip"].ToJsonString()} {d4["clip"].ToJsonString()}");
        int undo0 = (int)Dn(d4["undo"]); await Js(f, "document.activeElement.blur()"); for (int i = 0; i < 5; i++) await KeyIn(f, "z", "KeyZ", 0x5A, 2); var u1 = await St(); for (int i = 0; i < 5; i++) await KeyIn(f, "y", "KeyY", 0x59, 2); var u2 = await St();
        Check("실행 취소 5번 → 처음, 다시 실행 5번 → 끝(끌기 한 번이 한 단계)", undo0 == 5 && Dn(u1["clip"]["start"]) == 0 && Dn(u1["clip"]["at"]) == 0 && Dn(u1["undo"]) == 0 && u2["clip"].ToJsonString() == d4["clip"].ToJsonString(), $"{undo0} {u1["clip"].ToJsonString()}");

        // ---- 시간 입력·현재 위치에 배치·키보드 ----
        await Type("#aStart", "0:03.50"); await Type("#aEnd", "4.5"); await Type("#at", "00:04.20"); var t1 = await St(); Check("시간 입력(분:초·초): 3.5~4.5초를 4.2초에", Dn(t1["clip"]["start"]) == 3.5 && Dn(t1["clip"]["end"]) == 4.5 && Dn(t1["clip"]["at"]) == 4.2, t1["clip"]);
        await Type("#aStart", "6"); var t0 = await St(); Check("시작을 끝보다 뒤로 적으면 길이를 지킨 채 구간이 옮겨감", Dn(t0["clip"]["start"]) == 6 && Dn(t0["clip"]["end"]) == 7, t0["clip"]); await KeyIn(f, "z", "KeyZ", 0x5A, 2);
        await Type("#at", "abc"); await Type("#aEnd", "1"); var t2 = await St(); Check("읽을 수 없는 값은 무시, 시작보다 앞선 끝은 가장 짧은 길이로", Dn(t2["clip"]["at"]) == 4.2 && Math.Abs(Dn(t2["clip"]["end"]) - 3.55) < .001 && Sn(await Js(f, "$$('at').value")) == "00:04.20", t2["clip"]); await Type("#aEnd", "4.5");
        var ru = await At("#ruler", .7); await Mouse(f, "mousePressed", ru[0], ru[1]); await Mouse(f, "mouseReleased", ru[0], ru[1]); await Wait(400); var t3 = await St(); await Click("#placeHere"); var t4 = await St();
        Check("눈금자를 눌러 7초로 이동 → [현재 위치에 배치]", Math.Abs(Dn(t3["t"]) - 7) < .05 && Math.Abs(Dn(await Js(f, "$$('v').currentTime")) - Dn(t3["t"])) < .05 && Math.Abs(Dn(t4["clip"]["at"]) - Dn(t3["t"])) < .002, $"{Dn(t3["t"]):F2} {t4["clip"].ToJsonString()}");
        await Js(f, "$$('clip').focus()"); await KeyIn(f, "ArrowLeft", "ArrowLeft", 0x25, 0); await KeyIn(f, "ArrowLeft", "ArrowLeft", 0x25, 8); var t5 = await St(); Check("조각에 초점을 두고 방향키: -0.01초, Shift -0.1초", Math.Abs(Dn(t4["clip"]["at"]) - Dn(t5["clip"]["at"]) - .11) < .002, t5["clip"]); await Js(f, "document.activeElement.blur()");
        await KeyIn(f, "ArrowRight", "ArrowRight", 0x27, 0); var t6 = await St(); Check("방향키로 재생 위치 +0.1초", Math.Abs(Dn(t6["t"]) - Dn(t5["t"]) - .1) < .01, Dn(t6["t"]));

        // ---- 추가 오디오 삭제·복원(12-24 항목 568): 뒤의 싱크 시험은 여기서 되돌린 오디오로 돈다 ----
        const string Gone = "(() => { const s = csPage.state(); return !s.audio && !s.clip && !$$('a').getAttribute('src') && $$('audioDel').hidden && $$('audioBox').hidden && !$$('dropAudio').hidden && $$('clip').hidden && $$('run').disabled && $$('aStart').disabled && $$('addVol').disabled && $$('audioBtn').textContent === '불러오기'; })()";
        const string Set = "(o => { for (const [id, v] of Object.entries(o)) { $$(id).value = v; $$(id).dispatchEvent(new Event('input')); $$(id).dispatchEvent(new Event('change')); } })";
        static bool SameWork(JsonNode x, JsonNode y) => Sn(x["video"]["path"]) == Sn(y["video"]["path"]) && Dn(x["t"]) == Dn(y["t"]) && Sn(x["mode"]) == Sn(y["mode"]) && Dn(x["origVol"]) == Dn(y["origVol"]) && Sn(x["target"]) == Sn(y["target"]) && (x["out"]?.ToJsonString() ?? "") == (y["out"]?.ToJsonString() ?? "");
        static bool SameAudio(JsonNode x, JsonNode y) => y["audio"] != null && x["audio"].ToJsonString() == y["audio"].ToJsonString() && x["clip"].ToJsonString() == y["clip"].ToJsonString();
        async Task Undo() => await KeyIn(f, "z", "KeyZ", 0x5A, 2); async Task Redo() => await KeyIn(f, "y", "KeyY", 0x59, 2); async Task Del() => await KeyIn(f, "Delete", "Delete", 0x2E, 0);
        await Js(f, Set + "({ origVol: 80, addVol: 150, fadeIn: '0.5' })"); var b0 = await St(); double low0 = Dn(await Js(f, "document.querySelector('.times').getBoundingClientRect().top")); await Shot(f, "mux-del-before");
        await Click("#audioDel"); var b1 = await St(); double low1 = Dn(await Js(f, "document.querySelector('.times').getBoundingClientRect().top")); await Shot(f, "mux-del-after");
        Check("[삭제]: 추가 오디오·구간만 비움, MP4·재생 위치·저장 위치·원본 소리 설정·원본 파일은 그대로", B(await Js(f, Gone)) && SameWork(b0, b1) && File.Exists(tone) && f.Work == EditorForm.MuxWork, b1);
        Check("삭제해도 아래 칸이 움직이지 않음", Math.Abs(low1 - low0) <= 1, $"{low0} {low1}");
        await Undo(); var b2 = await St(); await Redo(); bool b3 = B(await Js(f, Gone)); await Undo(); var b4 = await St(); bool wavOk = B(await Js(f, "__until(() => $$('a').readyState >= 1, 5000)"));
        Check("Ctrl+Z: 오디오·파형·구간·삽입 시점·볼륨·페이드 복원, Ctrl+Y: 다시 삭제", SameAudio(b0, b2) && SameWork(b0, b2) && b3 && SameAudio(b0, b4) && Dn(b4["clip"]["vol"]) == 150 && Dn(b4["clip"]["fadeIn"]) == .5 && Dn(b4["audio"]["peaks"]) >= 400 && wavOk && !B(await Js(f, "$$('audioDel').hidden || $$('clip').hidden")), $"{b2["clip"]?.ToJsonString()} {b4["clip"]?.ToJsonString()}");
        await Undo(); var b5 = await St(); await Redo(); Check("복원한 뒤 앞 단계 실행 취소도 이어짐", b5["audio"] != null && Dn(b5["clip"]["fadeIn"]) == 0 && Dn(b5["clip"]["vol"]) == 150, b5["clip"]);
        await Js(f, "document.activeElement.blur()"); await Del(); bool k0 = (await St())["audio"] != null; await Js(f, "$$('at').focus()"); await Del(); bool k1 = (await St())["audio"] != null; await Js(f, "document.activeElement.blur()");
        await Click("#clip"); bool k2 = B(await Js(f, "document.activeElement === $$('clip') && getComputedStyle($$('clip')).boxShadow.includes('2.5px')")); await Shot(f, "mux-clip-selected"); await Del(); bool k3 = B(await Js(f, Gone)); await Undo(); var b6 = await St();
        Check("타임라인 조각을 누르면 선택 표시, Delete로 삭제, Ctrl+Z로 복원. 선택 안 했거나 시간 칸에서는 삭제 안 됨", k0 && k1 && k2 && k3 && SameAudio(b0, b6), $"{k0} {k1} {k2} {k3}");
        // 끄는 도중·재생 도중
        var gp = await At("#clip"); await Mouse(f, "mousePressed", gp[0], gp[1]); await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = gp[0] - 60, ["y"] = gp[1], ["button"] = "left", ["buttons"] = 1 }); await Del(); await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = gp[0] - 90, ["y"] = gp[1], ["button"] = "left", ["buttons"] = 1 }); await Mouse(f, "mouseReleased", gp[0] - 90, gp[1]); bool g1 = B(await Js(f, Gone)); await Undo(); var b7 = await St(); Check("조각을 끄는 도중 삭제해도 멈추지 않고, 복원하면 끌기 전 자리", g1 && SameAudio(b0, b7), b7["clip"]);
        await Js(f, "csPage.seek(csPage.state().clip.at)"); await Js(f, "__until(() => !$$('v').seeking, 4000)"); await Js(f, "void csPage.play()"); bool p1 = B(await Js(f, "__until(() => !$$('a').paused, 3000)")); await Js(f, "$$('audioDel').click()"); await Wait(150); bool p2 = B(await Js(f, "csPage.state().playing && !$$('v').paused && $$('a').paused")); await Undo(); bool p3 = B(await Js(f, "__until(() => csPage.state().playing && !$$('a').paused, 1500)")); await Js(f, "csPage.pause()");
        Check("재생 중 삭제: 영상은 계속 재생되고 추가 소리만 멈춤, 복원하면 다시 들림", p1 && p2 && p3, $"{p1} {p2} {p3}");
        await Js(f, Set + "({ origVol: 100, addVol: 100, fadeIn: '0' })");

        // ---- 싱크 미리보기: 실제로 나는 소리(WebAudio 출력)에서 3500Hz·500Hz를 재생 위치마다 측정 ----
        const string Listen = """
            (async (mode, at) => { const s = csPage, g = s.graph(), an = g.ctx.createAnalyser(); an.fftSize = 1024; an.smoothingTimeConstant = 0; g.out.connect(an); const b = new Float32Array(an.frequencyBinCount), k = hz => Math.round(hz / g.ctx.sampleRate * an.fftSize), rows = [];
              document.querySelector(`#mode [data-mode=${mode}]`).click(); s.seek(at - 1.2); await __until(() => !$$('v').seeking, 4000); await s.play(); const t0 = performance.now();
              while (performance.now() - t0 < 8000 && s.state().t < at + 1.8) { an.getFloatFrequencyData(b); const st = s.state(), c = st.clip, on = st.t > at + .15 && st.t < at + st.shown - .1; rows.push([$$('v').currentTime, b[k(3500)] > -45, Math.max(b[k(500)], b[k(500) - 1], b[k(500) + 1]) > -45, on ? Math.abs($$('a').currentTime - (c.start + $$('v').currentTime - at)) : 0]); await new Promise(r => setTimeout(r, 8)); }
              const playing = s.state().playing; s.pause(); g.out.disconnect(an); const add = rows.filter(r => r[1]), mid = rows.filter(r => r[0] > at + .2 && r[0] < at + .8), out = rows.filter(r => r[0] < at - .3 || r[0] > at + 1.3);
              return { n: rows.length, playing, first: add.length ? add[0][0] : -1, last: add.length ? add[add.length - 1][0] : -1, drift: Math.max(0, ...mid.map(r => r[3])), inOrig: mid.filter(r => r[2]).length / Math.max(1, mid.length), outOrig: out.filter(r => r[2]).length / Math.max(1, out.length), ctx: g.ctx.state }; })
            """;
        await Type("#at", "4.2"); await Js(f, Listen + "('mix', 4.2)"); // 처음 한 번은 디코더 준비
        foreach (var (m, inO, outO) in new[] { ("mix", 1, 1), ("replace", 0, 1), ("mute", 0, 0) })
        {
            var r = await Js(f, $"{Listen}('{m}', 4.2)"); bool Rate(JsonNode x, int want) => want == 1 ? Dn(x) > .9 : Dn(x) < .1;
            Check($"미리보기 {m}: 추가 소리가 4.2~5.2초에 들림(±0.1초), 원본 소리는 방식대로, 어긋남 0.05초 이하", B(r["playing"]) && Math.Abs(Dn(r["first"]) - 4.2) <= .1 && Math.Abs(Dn(r["last"]) - 5.2) <= .1 && Dn(r["drift"]) <= .05 && Rate(r["inOrig"], inO) && Rate(r["outOrig"], outO), r);
        }
        await Js(f, "$$('mode').children[0].click()"); await Click("#playClip"); await Wait(600); bool pc = B((await St())["playing"]); bool pe = B(await Js(f, "__until(() => !csPage.state().playing, 4000)")); double pt = Dn((await St())["t"]); Check("추가 구간 미리듣기: 삽입 시점부터 재생하고 구간 끝에서 멈춤", pc && pe && Math.Abs(pt - 5.2) < .12, pt);
        await Click("#solo"); await Wait(400); var so = await St(); bool sv = B(await Js(f, "$$('v').paused && !$$('a').paused")); bool se = B(await Js(f, "__until(() => !csPage.state().solo, 4000)")); double sa = Dn(await Js(f, "$$('a').currentTime")); Check("미리듣기: 자른 구간만 들리고 끝에서 멈춤", B(so["solo"]) && sv && se && Math.Abs(sa - 4.5) < .1, sa);
        await Js(f, "document.activeElement.blur()"); await KeyIn(f, " ", "Space", 0x20, 0); await Wait(300); bool sp1 = B((await St())["playing"]); await KeyIn(f, " ", "Space", 0x20, 0); bool sp2 = B((await St())["playing"]); Check("Space로 재생·일시정지", sp1 && !sp2);
        await KeyIn(f, " ", "Space", 0x20, 0); await Wait(200); await NavClick(f, "editor"); await Until(() => f.Tab == "editor", 3000); bool left = B(await JsIn(f, "mux", "csPage.state().playing")); await NavClick(f, "csMux"); await Shown(f, "mux"); Scope.Remove(f); Scope.Add(f, "mux"); Check("다른 화면으로 가면 재생이 멈추고 돌아오면 작업이 남아 있음", !left && Dn((await St())["clip"]["at"]) == 4.2);

        // ---- 내보내기: 화면에서 끝까지 ----
        await Js(f, "$$('mode').children[1].click()"); await Shot(f, "mux-work"); var tgt = Sn((await St())["target"]); await Click("#run"); bool fin = B(await Js(f, "__until(() => csPage.state().result && !csPage.state().running, 30000)")); await Wait(450); await Shot(f, "mux-done"); var res = Sn((await St())["result"]);
        var px = fin ? await Pcm(res) : Array.Empty<float>(); var sp = Span(px, 3500, .03); Check("화면에서 구간 교체로 합성: 보여 준 자리에 저장, 4.2~5.2초에 3500Hz(±50ms), 그 구간만 500Hz 없음", fin && PathGuard.Same(res, tgt) && Math.Abs(sp.from - 4.2) <= .05 && Math.Abs(sp.to - 5.2) <= .05 && Amp(px, 4.65, 500) < .003 && Amp(px, 1, 500) > .1, $"{res} {sp.from:F3}~{sp.to:F3}");
        await Click("#copy"); await Click("#show"); await Click("#open"); Check("완료 뒤 폴더 열기·파일 복사·재생", Clip.Last == "file:" + res && Calls("showOutput") >= 1 && Calls("openExportFile") >= 1, Clip.Last);
        var pick = Path.Combine(dir, "직접 고른 이름.mp4"); File.WriteAllText(pick, "old"); Dialogs.TestAnswers.Enqueue(pick); await Click("#saveBtn"); await Js(f, "__until(() => csPage.state().out, 3000)"); await Click("#run"); await Js(f, "__until(() => csPage.state().result && !csPage.state().running, 30000)"); var r1 = Sn((await St())["result"]); await Click("#run"); await Js(f, "__until(() => csPage.state().running, 2000)"); await Js(f, "__until(() => csPage.state().result && !csPage.state().running, 30000)"); var r2 = Sn((await St())["result"]);
        Check("위치 변경: 저장 창에서 고른 자리에 저장(덮어쓰기는 저장 창이 물음), 같은 자리로 또 합성하면 번호를 붙임", PathGuard.Same(r1, pick) && new FileInfo(pick).Length > 1000 && Path.GetFileName(r2) == "직접 고른 이름 (1).mp4", $"{r1} {r2}");
        await Type("#aEnd", "20"); await Type("#at", "9"); var ov = await St(); Check("영상 끝을 넘으면 미리 알림", B(ov["over"]) && Math.Abs(Dn(ov["shown"]) - 1) < .05 && B(await Js(f, "/영상 끝에서 자동 자름/.test($$('sum').textContent) && !$$('clipCut').hidden && !$$('trimCut').hidden")), ov["shown"]); await Shot(f, "mux-over");

        // ---- MP3: 미리듣기를 정확한 WAV로 · 취소 ----
        await Js(f, $"csPage.loadAudio({Q(mp3)})"); await Js(f, "__until(() => /preview\\.wav$/.test($$('a').src) && $$('a').readyState >= 1, 10000)"); await Js(f, "$$('mode').children[0].click()"); await Type("#aStart", "3.5"); await Type("#aEnd", "4.5"); await Type("#at", "4.2"); var mr = await Js(f, Listen + "('mix', 4.2)"); Check("MP3 미리보기도 제자리에서 들림", Math.Abs(Dn(mr["first"]) - 4.2) <= .1 && Dn(mr["drift"]) <= .05, mr);
        await Js(f, "csPage.pause()"); await Js(f, $"csPage.loadVideo({Q(await LongMp4("long60m.mp4"))})"); int had = Directory.GetFiles(dir, "*.mp4").Length; await Click("#run"); bool began = await Until(() => Directory.GetFiles(dir, ".capstudio-*").Any(f => new FileInfo(f).Length > 0), 8000); bool lockDel = B(await Js(f, "csPage.state().running && !$$('audioDel').hidden && $$('audioDel').disabled")); await Js(f, "$$('clip').focus()"); await Del(); var ls = await St(); Check("합성 중에는 [삭제]가 꺼지고 Delete 키도 안 먹음", lockDel && B(ls["running"]) && ls["audio"] != null, lockDel); await Js(f, $"csPage.loadVideo({Q(clip)})"); await Click("#stop"); await Js(f, "__until(() => !csPage.state().running, 20000)"); var can = Sn(await Js(f, "$$('log').textContent")); var cs = await St();
        Check("합성 취소([취소] 단추): 결과 파일·임시 파일이 안 남고, 합성 중에는 다른 파일을 불러오지 않음", began && can.Contains("취소: ") && !can.Contains("완료: ") && cs["result"] == null && Sn(cs["video"]["name"]) == "long60m.mp4" && Directory.GetFiles(dir, "*.mp4").Length == had && !Directory.GetFiles(dir, ".capstudio-*").Any(), $"{began} {(can.Length > 80 ? can[^80..] : can)}");
        await Js(f, $"csPage.loadVideo({Q(clip)})"); await Js(f, "__until(() => csPage.state().film === 10, 20000)"); Check("다른 MP4로 바꾸면 고른 폴더는 두고 이름은 새 영상으로", B(await Js(f, "__until(() => /화면 녹화 \\(1\\)_audio( \\(\\d+\\))?\\.mp4$/.test(csPage.state().target), 5000)")), (await St())["target"]);
        // 준비하는 도중 다른 파일이 거절돼도 앞 파일 준비는 끝까지
        var rej = await Js(f, $"(async () => {{ csPage.loadAudio({Q(mp3)}); await __until(() => csPage.state().audio.name === 'tone.mp3' && !csPage.state().audio.ready, 5000); const mid = csPage.state().audio.ready, a = await csPage.loadAudio({Q(silent)}), r = await __until(() => csPage.state().audio.ready && csPage.state().audio.peaks, 10000); csPage.loadVideo({Q(clip)}); await __until(() => csPage.state().film < 5, 5000); const b = await csPage.loadVideo({Q(tone)}), w = await __until(() => csPage.state().film === 10 && csPage.state().video.peaks, 20000); return [mid === false, a === false, !!r, b === false, !!w]; }})()");
        Check("소리 없는 파일·MP4가 아닌 파일이 거절돼도 앞 파일의 미리듣기·썸네일 준비는 끝까지", rej.AsArray().All(B), rej);
        // 준비(파형·미리듣기 WAV)가 끝나기 전에 삭제했다가 복원
        await Js(f, $"void csPage.loadAudio({Q(mp3)})"); bool early = B(await Js(f, "__until(() => csPage.state().audio && csPage.state().audio.name === 'tone.mp3' && !csPage.state().audio.ready, 5000)")); await Js(f, "$$('audioDel').click()"); bool e1 = B(await Js(f, Gone)); await Wait(2500); bool e2 = B(await Js(f, Gone)); await Js(f, "document.activeElement.blur()"); await Undo(); var em = await St(); bool e3 = B(await Js(f, "__until(() => { const s = csPage.state(); return s.audio && s.audio.ready && s.audio.peaks && $$('a').src.endsWith('preview.wav') && $$('a').readyState >= 1; }, 5000)"));
        Check("준비 중 삭제해도 저절로 돌아오지 않고, 복원하면 파형·미리듣기까지 살아 있음", early && e1 && e2 && e3 && Math.Abs(Dn(em["clip"]["at"]) + Dn(em["clip"]["end"]) - Dn(em["video"]["dur"])) < .05, $"{early} {e1} {e2} {e3} {em["clip"]?.ToJsonString()}");
        await Js(f, "$$('audioDel').click()"); await Js(f, $"csPage.loadAudio({Q(tone)})"); var nw = await St(); Check("삭제 뒤 다른 오디오: 새로 불러오고 실행 취소 기록은 비움", Sn(nw["audio"]["name"]) == "효과음 톤.wav" && Dn(nw["undo"]) == 0 && Dn(nw["clip"]["vol"]) == 100, nw["clip"]);
        // 큰 소리: 합성과 같이 넘치는 만큼 눌러서 들려준다
        var loud = await Make("loud.wav", "-f", "lavfi", "-i", "aevalsrc='0.9*sin(2*PI*3500*t)':d=5:s=48000"); await Js(f, $"csPage.loadAudio({Q(loud)})"); await Js(f, "__until(() => csPage.state().audio.peaks && $$('a').readyState >= 1, 8000)");
        var lim = await Js(f, "(async () => { const g = csPage.graph(), mk = n => { const a = g.ctx.createAnalyser(); a.fftSize = 2048; n.connect(a); return a; }, p = mk(g.out), q = mk(g.limit), b = new Float32Array(2048), top = a => { a.getFloatTimeDomainData(b); return Math.max(...b.map(Math.abs)); }; for (const id of ['origVol', 'addVol']) { $$(id).value = 200; $$(id).dispatchEvent(new Event('input')); } csPage.seek(csPage.state().clip.at + .1); await csPage.play(); await new Promise(r => setTimeout(r, 1000)); let x = 0, y = 0; for (let i = 0; i < 30; i++) { x = Math.max(x, top(p)); y = Math.max(y, top(q)); await new Promise(r => setTimeout(r, 15)); } csPage.pause(); for (const id of ['origVol', 'addVol']) { $$(id).value = 100; $$(id).dispatchEvent(new Event('input')); } return [x, y]; })()");
        Check("미리보기도 200% 큰 소리를 최대 크기 안으로 누름", Dn(lim[0]) > 1.6 && Dn(lim[1]) is > .8 and < 1.1, lim); await Js(f, $"csPage.loadAudio({Q(mp3)})"); await Js(f, "__until(() => csPage.state().audio.ready && $$('a').readyState >= 1, 10000)"); await Type("#at", "4.2"); await Type("#aEnd", "4.5"); await Type("#aStart", "3.5");

        // ---- 창 크기별 배치 ----
        foreach (var (w, h, min) in new[] { (1280, 800, 400), (1440, 900, 500), (960, 650, 270) })
        {
            f.Size = new Size(w, h); await Wait(500); await Shot(f, $"mux-{w}x{h}");
            var o = await Js(f, """
                (() => { const out = [], vis = e => e.getClientRects().length && getComputedStyle(e).visibility !== 'hidden'; for (const e of document.querySelectorAll('button,input,select,h1,h2,label,.badge,.sum,.tc')) { if (!vis(e)) continue; const r = e.getBoundingClientRect(); const s = e.closest('.insp-s'); if (r.right > innerWidth + 1 || r.left < -1 || !s && r.bottom > innerHeight + 1) out.push(e.id || e.textContent.slice(0, 12)); }
                  const row = (a, b) => { const x = document.querySelector(a).getBoundingClientRect(), y = document.querySelector(b).getBoundingClientRect(); return x.right <= y.left + 1; }, cut = [...document.querySelectorAll('.btn')].filter(e => vis(e) && e.scrollWidth > e.clientWidth + 1).map(e => e.id);
                  return { out, cut, over: document.documentElement.scrollWidth - innerWidth, overY: document.documentElement.scrollHeight - innerHeight, preview: Math.round($$('preview').clientHeight), order: row('.tc', '#toStart') && row('#toAt', '#hearOrig') && row('#meta', '#videoBtn'), side: document.querySelector('.insp-s').scrollHeight - document.querySelector('.insp-s').clientHeight, nul: /\bnull\b|undefined|NaN/.test(document.body.innerText) }; })()
                """);
            Check($"{w}×{h}: 넘침·잘린 단추·겹침 0, 미리보기 {min}px 이상", o["out"].AsArray().Count == 0 && o["cut"].AsArray().Count == 0 && Dn(o["over"]) <= 0 && Dn(o["overY"]) <= 0 && B(o["order"]) && !B(o["nul"]) && Dn(o["preview"]) >= min, o);
        }
        f.Size = new Size(1280, 800); await Wait(300); await AuditPage(f, "mux-loaded", "#placeHere"); await HierCheck(f, "오디오 합성(불러온 뒤)", needPrimary: true, disable: "#run");
        await Click("#reset"); await Wait(200); var z = await St(); Check("초기화: 전부 비움, 잃을 작업 없음", z["video"] == null && z["audio"] == null && z["clip"] == null && await Until(() => f.Work == null, 2000)); f.Close();
    }
}
