using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CapStudio;

/// <summary>파일·폴더 대화상자. 시험에서는 창을 띄우지 않고 미리 넣어 둔 답을 돌려준다</summary>
static class Dialogs
{
    public static readonly Queue<string> TestAnswers = new();
    public static bool ForceReal; // 시험에서 실제 대화상자를 띄울 때
    static bool Test(out string answer) { answer = null; if (!Program.TestMode || ForceReal) return false; answer = TestAnswers.Count > 0 ? TestAnswers.Dequeue() : null; return true; }
    public static string Folder(IWin32Window owner, string title, string initial)
    {
        if (Test(out var a)) return a;
        using var d = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(owner) == DialogResult.OK ? d.SelectedPath : null;
    }
    public static string OpenFile(IWin32Window owner, string filter)
    {
        if (Test(out var a)) return a;
        using var d = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        return d.ShowDialog(owner) == DialogResult.OK ? d.FileName : null;
    }
    public static string SaveFile(IWin32Window owner, string defaultName, string filter, string initialDir = null)
    {
        if (Test(out var a)) return a;
        using var d = new SaveFileDialog { FileName = defaultName, Filter = filter, OverwritePrompt = true };
        if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog(owner) == DialogResult.OK ? d.FileName : null;
    }
}

/// <summary>화면 → 프로그램 호출 처리. 원본 GIF Studio의 window.gifStudioDesktop 16개 메서드(main.cjs)와 새 window.capStudio 메서드를 같이 받는다.
/// sourcePath·onProgress는 화면 쪽(bridge-adapter.js)에서 끝난다</summary>
class Bridge : IDisposable
{
    readonly EditorForm form;
    readonly List<string> restored = new();                       // prepareRestoredSource가 만든 임시 폴더
    readonly Dictionary<string, CancellationTokenSource> jobs = new();
    readonly Dictionary<string, string> frames = new();           // 프레임 묶음 id → 폴더
    public Bridge(EditorForm f) { form = f; }
    public void Emit(JsonObject msg) => form.Post(msg);
    void Progress(string line) => Progress(line, "editor");
    // 편집기와 오디오 합성이 한 창에 있어 진행 줄이 섞이지 않게 어느 화면 것인지 붙인다(bridge-adapter.js onProgress)
    void Progress(string line, string view) => Emit(new JsonObject { ["t"] = "muxProgress", ["view"] = view, ["line"] = line.Length > 500 ? line[^500..] : line });

    public void Dispose()
    {
        foreach (var c in jobs.Values) { try { c.Cancel(); } catch { } }
        foreach (var d in restored.Concat(frames.Values)) { try { Directory.Delete(d, true); } catch { } }
        restored.Clear(); frames.Clear();
    }

    static string S(JsonNode n, string key) => n?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static double D(JsonNode n, string key, double def = double.NaN)
    {
        if (n?[key] is not JsonValue v) return def;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return def;
    }
    static bool B(JsonNode n, string key, bool def = false) => n?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;
    static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    static JsonObject FoldersJson() { var o = new JsonObject(); foreach (var kv in Store.Folders()) o[kv.Key] = kv.Value; return o; }

    /// <summary>시험용: 메서드별 호출 횟수</summary>
    public static readonly Dictionary<string, int> Calls = new();

    public async Task<JsonNode> Handle(string method, JsonNode a, ArraySegment<byte> body)
    {
        if (Program.TestMode) lock (Calls) Calls[method] = Calls.GetValueOrDefault(method) + 1;
        switch (method)
        {
            // ================= 원본 gifStudioDesktop =================
            case "probe":
                {
                    var (ok, detail, location) = await FfmpegService.ProbeAsync();
                    return new JsonObject { ["ok"] = ok, ["detail"] = detail, ["location"] = location };
                }
            case "getExportFolders": return FoldersJson();
            case "pickExportFolder":
                {
                    var kind = S(a, "kind");
                    if (Array.IndexOf(Store.FolderKinds, kind) < 0) throw new BridgeError("잘못된 저장 경로 종류입니다.");
                    var cur = Store.Folders()[kind];
                    var title = kind == "gif" ? "GIF 저장 폴더 선택" : kind == "video" ? "영상 저장 폴더 선택" : "캡처 저장 폴더 선택";
                    var picked = Dialogs.Folder(form, title, string.IsNullOrEmpty(cur) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads" : cur);
                    if (!string.IsNullOrEmpty(picked)) Store.SetFolder(kind, picked);
                    return FoldersJson();
                }
            case "clearExportFolder":
                {
                    var kind = S(a, "kind");
                    if (Array.IndexOf(Store.FolderKinds, kind) < 0) throw new BridgeError("잘못된 저장 경로 종류입니다.");
                    Store.SetFolder(kind, ""); return FoldersJson();
                }
            case "saveExportFile":
                {
                    string kind = S(a, "kind"), filename = S(a, "filename");
                    if (kind != "gif" && kind != "video") throw new BridgeError("잘못된 저장 형식입니다.");
                    var ext = Path.GetExtension(filename ?? "").ToLowerInvariant();
                    if ((kind == "gif" && ext != ".gif") || (kind == "video" && ext != ".mp4" && ext != ".webm")) throw new BridgeError("파일 형식이 올바르지 않습니다.");
                    var folder = Store.Folders()[kind];
                    if (string.IsNullOrEmpty(folder)) return new JsonObject { ["configured"] = false };
                    if (!Directory.Exists(folder)) throw new BridgeError("저장 폴더가 존재하지 않습니다. 앱 설정 > 저장 폴더에서 다시 지정하세요.");
                    if (body.Count < 1) throw new BridgeError("저장할 파일 데이터가 없습니다.");
                    var name = PathGuard.SafeName(filename, ext);
                    for (int i = 0; i < 10000; i++)
                    {
                        var output = Path.Combine(folder, i == 0 ? name : $"{name[..^ext.Length]} ({i}){ext}");
                        try
                        {
                            await using (var fs = new FileStream(output, FileMode.CreateNew, FileAccess.Write)) await fs.WriteAsync(body);
                            Store.AddRecent(kind, output);
                            return new JsonObject { ["configured"] = true, ["output"] = output };
                        }
                        catch (IOException) when (File.Exists(output)) { continue; }
                    }
                    throw new BridgeError("같은 이름의 파일이 너무 많습니다.");
                }
            case "prepareRestoredSource":
                {
                    if (body.Count < 1) throw new BridgeError("복원된 원본 영상 데이터가 없습니다.");
                    var dir = Path.Combine(Path.GetTempPath(), "capstudio-restored-" + Guid.NewGuid().ToString("N")[..8]);
                    Directory.CreateDirectory(dir);
                    var ext = Path.GetExtension(S(a, "name") ?? "").ToLowerInvariant();
                    if (!PathGuard.HasExt("x" + ext, ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mpeg", ".mpg")) ext = ".mp4";
                    var target = Path.Combine(dir, "source" + ext);
                    try { await File.WriteAllBytesAsync(target, body.ToArray()); restored.Add(dir); Program.TempDirs.Add(dir); return target; }
                    catch { try { Directory.Delete(dir, true); } catch { } throw; }
                }
            case "saveMp4WithAudio": return await SaveMp4WithAudio(a, body);
            case "saveAllMp4WithAudio": return await SaveAllMp4WithAudio(a, body);
            case "pickVideo": return Dialogs.OpenFile(form, "MP4 영상|*.mp4");
            case "pickAudio": return Dialogs.OpenFile(form, "오디오 또는 원본 영상|*.mp4;*.m4a;*.mp3;*.wav;*.aac;*.webm;*.mov;*.mkv");
            case "chooseOutput": return Dialogs.SaveFile(form, "GIF_Studio_오디오포함.mp4", "MP4|*.mp4");
            case "mux":
                {
                    string video = S(a, "video"), audio = S(a, "audio"), output = S(a, "output");
                    if (string.IsNullOrEmpty(video) || string.IsNullOrEmpty(audio) || string.IsNullOrEmpty(output)) throw new BridgeError("파일을 선택해 주세요.");
                    if (!File.Exists(video) || !File.Exists(audio)) throw new BridgeError("입력 파일을 찾을 수 없습니다.");
                    if (!PathGuard.HasExt(output, ".mp4")) throw new BridgeError("출력 파일은 MP4여야 합니다.");
                    PathGuard.NoOverwrite(output, video, audio);
                    double n = D(a, "offset"), rate = D(a, "speed", 1);
                    if (!(n >= 0 && n <= 86400)) throw new BridgeError("오디오 시작 위치가 잘못되었습니다.");
                    if (!(rate >= 0.25 && rate <= 4)) throw new BridgeError("오디오 배속은 0.25~4 사이여야 합니다.");
                    using var busy = Busy.Enter("오디오 합성");
                    var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", video, "-ss", Num(n), "-i", audio,
                        "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", "-af", "atempo=" + Num(rate), "-c:a", "aac", "-b:a", "192k",
                        "-shortest", "-movflags", "+faststart", output }, line => Progress(line, "mux"));
                    return new JsonObject { ["ok"] = r.Ok, ["detail"] = FfmpegService.Tail(r.Detail, 2500), ["output"] = r.Ok ? output : null };
                }
            case "showOutput":
            case "showInFolder":
                {
                    var file = S(a, "file");
                    if (string.IsNullOrEmpty(file) || (!File.Exists(file) && !Directory.Exists(file))) return false;
                    // 폴더는 그 안을 열고, 파일은 그 파일을 선택한 채로 연다
                    if (!Program.TestMode) Process.Start(new ProcessStartInfo("explorer.exe", (Directory.Exists(file) ? "\"" : "/select,\"") + file + "\"") { UseShellExecute = false });
                    return true;
                }
            case "openExportFile":
            case "openPath":
                {
                    var file = S(a, "file");
                    if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;
                    // 기본 앱으로 여는 것은 그림·영상·소리 파일만(실행 파일·스크립트는 열지 않는다)
                    if (!PathGuard.HasExt(file, ".gif", ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".mp4", ".webm", ".mkv", ".mov", ".avi", ".mp3", ".m4a", ".aac", ".wav", ".ogg", ".flac")) throw new BridgeError("이 형식의 파일은 열 수 없습니다.");
                    if (!Program.TestMode) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                    return true;
                }

            // ================= 새 capStudio =================
            case "getInit": return form.InitData.DeepClone();
            case "getSettings": return App.SettingsJson();
            case "saveSettings": App.ApplySettings(a as JsonObject); return App.SettingsJson();
            case "setAutoStart": App.SetAutoStart(B(a, "on")); return App.SettingsJson();
            case "checkReadiness": return await App.Readiness();
            case "suspendHotkeys": App.Tray?.SuspendHotkeys(B(a, "on")); return true;
            case "installFfmpeg":
                {
                    var id = "ffmpeg-install";
                    if (jobs.ContainsKey(id)) throw new BridgeError("FFmpeg를 이미 설치하는 중입니다."); // 편집기와 앱 설정이 한 창이라 양쪽에서 누를 수 있다
                    var cts = NewJob(id);
                    try
                    {
                        using var busy = Busy.Enter("FFmpeg 다운로드");
                        await FfmpegService.InstallAsync((label, p) => Emit(new JsonObject { ["t"] = "ffmpegInstall", ["label"] = label, ["p"] = p }), cts.Token);
                    }
                    finally { jobs.Remove(id); }
                    return await App.Readiness();
                }
            case "cancelJob": { var id = S(a, "id"); if (id != null && jobs.TryGetValue(id, out var c)) c.Cancel(); return true; }
            case "startCapture": App.FromPage(form, () => App.StartCapture(S(a, "mode") ?? "region", (int)D(a, "delay", 0))); return true;
            case "startRecord": App.FromPage(form, () => App.StartRecord(S(a, "kind") == "mp4" ? "mp4" : "gif")); return true;
            case "openWindow":
                {
                    var name = S(a, "name"); var file = S(a, "file");
                    if (form.Page == "launcher") App.FromPage(form, () => App.OpenWindow(name, file)); else App.OpenWindow(name, file);
                    return true;
                }
            case "closeWindow": form.BeginInvoke(() => form.Close()); return true;
            case "getRecent":
                {
                    var arr = new JsonArray(); int max = (int)D(a, "max", 5);
                    foreach (var r in Store.Recent().Where(r => File.Exists(r.path)).Take(max))
                        arr.Add(new JsonObject { ["kind"] = r.kind, ["path"] = r.path, ["name"] = Path.GetFileName(r.path), ["time"] = r.time });
                    return arr;
                }
            case "copyFileToClipboard":
                {
                    var file = S(a, "file");
                    if (string.IsNullOrEmpty(file) || !File.Exists(file)) throw new BridgeError("파일을 찾을 수 없습니다.");
                    Clip.SetFile(file); return true;
                }
            case "copyText": Clip.SetText(S(a, "text") ?? ""); return true;
            case "copyImageToClipboard":
                {
                    using var bmp = Imaging.FromBytes(body); Clip.SetImage(bmp, body.ToArray()); return true;
                }
            case "pinImage":
                {
                    var bmp = Imaging.FromBytes(body); App.Pin(bmp, null); return true;
                }
            case "saveCapture":
                {
                    if (body.Count < 8) throw new BridgeError("저장할 그림 데이터가 없습니다.");
                    string output;
                    if (B(a, "ask"))
                    {
                        output = Dialogs.SaveFile(form, S(a, "name") ?? $"캡처_{Store.Stamp()}.png", "PNG|*.png", Store.CaptureFolder());
                        if (output == null) return new JsonObject { ["cancelled"] = true };
                        if (!PathGuard.HasExt(output, ".png")) output += ".png";
                    }
                    else output = Store.UniquePath(Store.CaptureFolder(), PathGuard.SafeName(S(a, "name") ?? $"캡처_{Store.Stamp()}.png", ".png"));
                    await File.WriteAllBytesAsync(output, body.ToArray());
                    Store.AddRecent("capture", output);
                    return new JsonObject { ["output"] = output };
                }
            case "beginFrames":
                {
                    var id = Guid.NewGuid().ToString("N")[..10];
                    var dir = Path.Combine(Store.WorkDir, "frames-" + id); Directory.CreateDirectory(dir); frames[id] = dir;
                    return new JsonObject { ["id"] = id };
                }
            case "putFrame":
                {
                    var id = S(a, "id"); int index = (int)D(a, "index", -1);
                    if (id == null || !frames.TryGetValue(id, out var dir) || index < 0 || index > 100000 || body.Count < 8) throw new BridgeError("프레임 데이터가 올바르지 않습니다.");
                    await File.WriteAllBytesAsync(Path.Combine(dir, $"f_{index:D5}.png"), body.ToArray());
                    return true;
                }
            case "endFrames": { var id = S(a, "id"); if (id != null && frames.Remove(id, out var dir)) { try { Directory.Delete(dir, true); } catch { } } return true; }
            case "exportGifFfmpeg": return await ExportGif(a);
            case "cropVideo": return await CropVideo(a);
            case "ffmpegInfo":
                {
                    var exe = FfmpegService.Find();
                    return new JsonObject { ["ok"] = exe != null, ["where"] = FfmpegService.Where(), ["path"] = exe ?? "" };
                }
            case "update": return await Updates.Handle(S(a, "act"), a?["auto"] is JsonValue av && av.TryGetValue<bool>(out var auto) ? auto : null, S(a, "proxy"), form);
            case "pickFfmpeg":
                {
                    var p = Dialogs.OpenFile(form, "ffmpeg.exe|ffmpeg.exe|실행 파일|*.exe");
                    if (!string.IsNullOrEmpty(p)) { Store.S.ffmpegPath = p; Store.Save(); }
                    return await App.Readiness();
                }
            case "log": Log.Info($"{form.Page}: {S(a, "msg")}"); return true;
        }
        throw new BridgeError("알 수 없는 요청: " + method);
    }

    CancellationTokenSource NewJob(string id)
    {
        if (jobs.TryGetValue(id, out var old)) { try { old.Cancel(); } catch { } }
        var c = new CancellationTokenSource(); jobs[id] = c; return c;
    }

    // ---- 원본 main.cjs의 저장 자리 정하기: 영상 저장 폴더가 있으면 겹치지 않는 이름으로, 없으면 저장 대화상자 ----
    string ResolveMp4Output(string filename)
    {
        var folder = Store.Folders()["video"];
        var safe = PathGuard.SafeName(filename, ".mp4");
        if (!string.IsNullOrEmpty(folder))
        {
            if (!Directory.Exists(folder)) throw new BridgeError("영상 저장 폴더가 존재하지 않습니다. 앱 설정 > 저장 폴더에서 다시 지정하세요.");
            return Store.UniquePath(folder, safe);
        }
        return Dialogs.SaveFile(form, safe, "MP4|*.mp4");
    }

    async Task<JsonNode> SaveMp4WithAudio(JsonNode a, ArraySegment<byte> videoBytes)
    {
        var sourcePath = S(a, "sourcePath"); double begin = D(a, "start"), finish = D(a, "end"), rate = D(a, "speed");
        if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) throw new BridgeError("원본 영상 경로를 찾지 못했습니다. 영상을 다시 불러와 주세요.");
        if (!(begin >= 0) || !(finish > begin) || finish - begin > 86400) throw new BridgeError("영상 구간이 올바르지 않습니다.");
        if (!(rate >= 0.25 && rate <= 4)) throw new BridgeError("영상 배속이 올바르지 않습니다.");
        if (videoBytes.Count < 1024) throw new BridgeError("녹화 영상 데이터가 없습니다.");
        var output = ResolveMp4Output(S(a, "filename") ?? "GIF_Studio_영상.mp4");
        if (output == null) return new JsonObject { ["cancelled"] = true };
        PathGuard.NoOverwrite(output, sourcePath);
        var tmp = Path.Combine(Path.GetTempPath(), "capstudio-auto-mp4-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(tmp);
        var silent = Path.Combine(tmp, "video.mp4");
        try
        {
            using var busy = Busy.Enter("MP4 오디오 합성");
            await File.WriteAllBytesAsync(silent, videoBytes.ToArray());
            var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", silent, "-ss", Num(begin), "-t", Num(finish - begin), "-i", sourcePath,
                "-map", "0:v:0", "-map", "1:a:0?", "-c:v", "copy", "-af", "atempo=" + Num(rate), "-c:a", "aac", "-b:a", "192k",
                "-shortest", "-movflags", "+faststart", Path.Combine(tmp, "out.mp4") }, Progress);
            if (!r.Ok) throw new BridgeError("FFmpeg 자동 합성 실패: " + FfmpegService.Tail(r.Detail, 1200));
            File.Move(Path.Combine(tmp, "out.mp4"), output, true);
            Store.AddRecent("video", output);
            return new JsonObject { ["ok"] = true, ["output"] = output, ["size"] = new FileInfo(output).Length };
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    async Task<JsonNode> SaveAllMp4WithAudio(JsonNode a, ArraySegment<byte> videoBytes)
    {
        if (a?["segments"] is not JsonArray segs || segs.Count == 0 || segs.Count > 100) throw new BridgeError("씬 목록이 올바르지 않습니다.");
        if (videoBytes.Count < 1024) throw new BridgeError("녹화 영상 데이터가 없습니다.");
        var checkedSegs = new List<(string src, double start, double end, double speed, double duration)>();
        for (int i = 0; i < segs.Count; i++)
        {
            var seg = segs[i]; var src = S(seg, "sourcePath"); double start = D(seg, "start"), end = D(seg, "end"), speed = D(seg, "speed");
            if (string.IsNullOrEmpty(src) || !File.Exists(src)) throw new BridgeError($"씬 {i + 1}: 원본 파일을 찾지 못했습니다.");
            if (!(start >= 0) || !(end > start) || end - start > 86400) throw new BridgeError($"씬 {i + 1}: 구간 설정 오류");
            if (!(speed >= 0.25 && speed <= 4)) throw new BridgeError($"씬 {i + 1}: 배속 설정 오류");
            checkedSegs.Add((src, start, end, speed, (end - start) / speed));
        }
        var output = ResolveMp4Output(S(a, "filename") ?? "GIF_Studio_전체씬.mp4");
        if (output == null) return new JsonObject { ["cancelled"] = true };
        foreach (var s in checkedSegs) PathGuard.NoOverwrite(output, s.src);
        var tmp = Path.Combine(Path.GetTempPath(), "capstudio-all-mp4-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(tmp);
        try
        {
            using var busy = Busy.Enter("전체 씬 MP4 합성");
            var silent = Path.Combine(tmp, "video.mp4"); await File.WriteAllBytesAsync(silent, videoBytes.ToArray());
            var audioFiles = new List<string>();
            for (int i = 0; i < checkedSegs.Count; i++)
            {
                var seg = checkedSegs[i]; var audioFile = Path.Combine(tmp, $"scene-{i}.wav");
                // 소리 없는 원본 씬도 타임라인 길이를 지켜야 하므로 무음으로 채운다
                RunResult r;
                if (await FfmpegService.HasAudio(seg.src))
                    r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-ss", Num(seg.start), "-t", Num(seg.end - seg.start), "-i", seg.src,
                        "-map", "0:a:0", "-vn", "-af", $"atempo={Num(seg.speed)},apad,atrim=duration={seg.duration.ToString("F6", CultureInfo.InvariantCulture)},asetpts=N/SR/TB",
                        "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", audioFile }, Progress);
                else
                    r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                        "-t", Num(seg.duration), "-c:a", "pcm_s16le", audioFile }, Progress);
                if (!r.Ok) throw new BridgeError($"씬 {i + 1} 오디오 처리 실패: " + FfmpegService.Tail(r.Detail, 700));
                audioFiles.Add(audioFile);
            }
            var combined = Path.Combine(tmp, "combined.m4a");
            var audioArgs = new List<string> { "-hide_banner", "-y" };
            foreach (var p in audioFiles) { audioArgs.Add("-i"); audioArgs.Add(p); }
            var filter = string.Concat(audioFiles.Select((_, i) => $"[{i}:a:0]")) + $"concat=n={audioFiles.Count}:v=0:a=1[a]";
            audioArgs.AddRange(new[] { "-filter_complex", filter, "-map", "[a]", "-c:a", "aac", "-b:a", "192k", combined });
            var joined = await FfmpegService.RunAsync(audioArgs, Progress);
            if (!joined.Ok) throw new BridgeError("전체 씬 오디오 연결 실패: " + FfmpegService.Tail(joined.Detail));
            var final = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", silent, "-i", combined, "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "copy", "-c:a", "copy", "-shortest", "-movflags", "+faststart", Path.Combine(tmp, "out.mp4") }, Progress);
            if (!final.Ok) throw new BridgeError("전체 씬 MP4 합성 실패: " + FfmpegService.Tail(final.Detail));
            File.Move(Path.Combine(tmp, "out.mp4"), output, true);
            Store.AddRecent("video", output);
            return new JsonObject { ["ok"] = true, ["output"] = output, ["size"] = new FileInfo(output).Length };
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    // ---- FFmpeg 2-pass GIF ----
    async Task<JsonNode> ExportGif(JsonNode a)
    {
        var id = S(a, "id") ?? "gif"; var cts = NewJob(id);
        try
        {
            var job = new GifJob
            {
                Start = D(a, "start", 0), End = D(a, "end", 0), Speed = D(a, "speed", 1), Width = (int)D(a, "width", 640), Fps = (int)D(a, "fps", 15),
                Dither = S(a, "dither") ?? "sierra2_4a", Loop = B(a, "loop", true), TargetMb = D(a, "targetMb", 0),
            };
            var framesId = S(a, "framesId");
            if (framesId != null)
            {
                if (!frames.TryGetValue(framesId, out var dir)) throw new BridgeError("프레임 묶음을 찾지 못했습니다.");
                job.FramesPattern = Path.Combine(dir, "f_%05d.png");
            }
            else
            {
                job.Source = S(a, "sourcePath");
                if (string.IsNullOrEmpty(job.Source) || !File.Exists(job.Source)) throw new BridgeError("원본 영상 경로를 찾지 못했습니다.");
                if (a?["crop"] is JsonArray c && c.Count == 4) job.Crop = c.Select(x => (int)Math.Round(x.GetValue<double>())).ToArray();
            }
            var name = PathGuard.SafeName(S(a, "outputName") ?? $"CapStudio_{Store.Stamp()}.gif", ".gif");
            job.Output = Store.UniquePath(Store.GifFolder(), name);
            if (job.Source != null) PathGuard.NoOverwrite(job.Output, job.Source);
            var r = await FfmpegService.ExportGifAsync(job, (label, p) => Emit(new JsonObject { ["t"] = "gifProgress", ["id"] = id, ["label"] = label, ["p"] = p }), cts.Token);
            Store.AddRecent("gif", r.Output);
            return new JsonObject { ["output"] = r.Output, ["url"] = form.MediaUrl(r.Output), ["name"] = Path.GetFileName(r.Output), ["size"] = r.Size, ["width"] = r.Width, ["fps"] = r.Fps, ["tries"] = r.Tries, ["overTarget"] = r.OverTarget, ["seconds"] = Math.Round(r.Seconds, 2) };
        }
        finally { jobs.Remove(id); if (S(a, "framesId") is { } fid && frames.Remove(fid, out var d)) { try { Directory.Delete(d, true); } catch { } } }
    }

    // ---- 영상 영역 자르기: 원본에서 고른 영역만 남긴 새 영상을 작업 폴더에 만든다(원본은 그대로) ----
    async Task<JsonNode> CropVideo(JsonNode a)
    {
        var src = S(a, "sourcePath");
        if (string.IsNullOrEmpty(src) || !File.Exists(src)) throw new BridgeError("원본 영상 경로를 찾지 못했습니다.");
        if (a?["crop"] is not JsonArray c || c.Count != 4) throw new BridgeError("자르기 영역이 올바르지 않습니다.");
        var r = c.Select(x => (int)Math.Round(x.GetValue<double>())).ToArray();
        var even = Coords.Even(new Rectangle(r[0], r[1], r[2], r[3]));
        if (even.X < 0 || even.Y < 0 || even.Width < 16 || even.Height < 16) throw new BridgeError("자르기 영역이 너무 작습니다.");
        var id = S(a, "id") ?? "crop"; var cts = NewJob(id);
        var dir = Path.Combine(Store.WorkDir, "crop-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        var output = Path.Combine(dir, Path.GetFileNameWithoutExtension(src) + "_crop.mp4");
        try
        {
            using var busy = Busy.Enter("영상 영역 자르기");
            double total = 0;
            var run = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", src, "-vf", $"crop={even.Width}:{even.Height}:{even.X}:{even.Y}",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output }, line =>
                {
                    var d = System.Text.RegularExpressions.Regex.Match(line, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
                    if (d.Success) total = int.Parse(d.Groups[1].Value) * 3600 + int.Parse(d.Groups[2].Value) * 60 + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
                    var m = System.Text.RegularExpressions.Regex.Match(line, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                    if (m.Success && total > 0)
                    {
                        double t = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                        Emit(new JsonObject { ["t"] = "cropProgress", ["id"] = id, ["p"] = Math.Min(1, t / total) });
                    }
                }, cancel: cts.Token);
            if (run.Cancelled) throw new OperationCanceledException();
            if (!run.Ok) throw new BridgeError("영상 자르기 실패: " + FfmpegService.Tail(run.Detail));
            Program.TempDirs.Add(dir);
            return new JsonObject { ["path"] = output, ["url"] = form.MediaUrl(output), ["name"] = Path.GetFileName(output), ["width"] = even.Width, ["height"] = even.Height };
        }
        catch { try { Directory.Delete(dir, true); } catch { } throw; }
        finally { jobs.Remove(id); }
    }
}

/// <summary>클립보드. 잠겨 있으면 몇 번 다시 시도한다</summary>
static class Clip
{
    static void Try(Action a)
    {
        for (int i = 0; ; i++)
        {
            try { a(); return; }
            catch (System.Runtime.InteropServices.ExternalException) when (i < 8) { Thread.Sleep(40); }
        }
    }
    /// <summary>시험 중에는 사용자 클립보드를 건드리지 않고 마지막 요청만 적어 둔다(실제 복사는 clipboard 시험만)</summary>
    public static bool Dry;
    public static string Last = "";
    public static void SetImage(Image img) { Last = $"image:{img.Width}x{img.Height}"; if (!Dry) Try(() => Clipboard.SetImage(img)); }
    /// <summary>그림과 함께 원본 PNG도 넣는다("PNG" 형식). 투명한 자리는 PNG를 읽는 프로그램에서 그대로 비고, 비트맵만 읽는 프로그램에는 흰 바탕으로 간다</summary>
    public static void SetImage(Bitmap img, byte[] png)
    {
        Last = $"image:{img.Width}x{img.Height}"; if (Dry) return;
        var d = PngData(img, png, out var flat); using (flat) Try(() => Clipboard.SetDataObject(d, true));
    }
    public static DataObject PngData(Bitmap img, byte[] png, out Bitmap flat)
    {
        flat = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flat)) { g.Clear(Color.White); g.DrawImage(img, new Rectangle(Point.Empty, img.Size)); }
        var d = new DataObject(); d.SetImage(flat); d.SetData("PNG", false, new MemoryStream(png)); return d;
    }
    public static void SetText(string t) { Last = "text:" + t; if (!Dry) Try(() => { if (string.IsNullOrEmpty(t)) Clipboard.Clear(); else Clipboard.SetText(t); }); }
    /// <summary>파일 자체를 복사한다(CF_HDROP). 메신저·문서에 Ctrl+V로 바로 첨부된다</summary>
    public static void SetFile(string file) { Last = "file:" + file; if (!Dry) Try(() => { var c = new StringCollection { file }; Clipboard.SetFileDropList(c); }); }
}

static class Imaging
{
    public static Bitmap FromBytes(ArraySegment<byte> bytes)
    {
        if (bytes.Count < 8) throw new BridgeError("그림 데이터가 없습니다.");
        using var ms = new MemoryStream(bytes.Array, bytes.Offset, bytes.Count);
        using var img = Image.FromStream(ms);
        return new Bitmap(img); // 스트림과 끊긴 사본
    }
    public static byte[] ToPng(Bitmap bmp) { using var ms = new MemoryStream(); bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); }
    public static void SavePng(Bitmap bmp, string file) => bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
}
