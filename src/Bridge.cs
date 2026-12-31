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
    /// <summary>시스템 폰트 선택 대화상자. 시험에서는 "가족|크기|bold|italic" 형식 답을 받는다</summary>
    public static (string family, int size, bool bold, bool italic)? PickFont(IWin32Window owner, string family, int size, bool bold, bool italic)
    {
        if (Test(out var a))
        {
            if (string.IsNullOrWhiteSpace(a)) return null;
            var p = a.Split('|');
            string f = p.Length > 0 && p[0].Length > 0 ? p[0] : family;
            int sz = p.Length > 1 && int.TryParse(p[1], out var n) ? Math.Clamp(n, 6, 200) : size;
            bool bd = p.Length > 2 ? p[2] == "1" || p[2].Equals("true", StringComparison.OrdinalIgnoreCase) : bold;
            bool it = p.Length > 3 ? p[3] == "1" || p[3].Equals("true", StringComparison.OrdinalIgnoreCase) : italic;
            return (f, sz, bd, it);
        }
        var style = (bold ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);
        Font init = null;
        try { init = new Font(string.IsNullOrWhiteSpace(family) ? Ui.FontName : family, Math.Clamp(size, 6, 200), style, GraphicsUnit.Point); }
        catch { init = new Font(Ui.FontName, Math.Clamp(size, 6, 200), FontStyle.Regular, GraphicsUnit.Point); }
        using (init)
        using (var d = new FontDialog { Font = init, ShowColor = false, ShowEffects = false, MinSize = 6, MaxSize = 200 })
        {
            if (d.ShowDialog(owner) != DialogResult.OK || d.Font == null) return null;
            return (d.Font.FontFamily.Name, Math.Clamp((int)Math.Round(d.Font.SizeInPoints), 6, 200), d.Font.Bold, d.Font.Italic);
        }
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
        restored.Clear(); frames.Clear(); DropPreview();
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
            case "pickAudio": return Dialogs.OpenFile(form, "오디오 또는 원본 영상|" + string.Join(";", MuxService.AudioExts.Select(x => "*" + x)));
            case "chooseOutput": return Dialogs.SaveFile(form, S(a, "name") is { Length: > 0 } outName ? PathGuard.SafeName(outName, ".mp4") : "GIF_Studio_오디오포함.mp4", "MP4|*.mp4", S(a, "dir"));
            case "mux":
                {
                    if (a?["clips"] is JsonArray clips) return await MuxClips(a, clips); // 새 화면(조각·삽입 시점·원본 처리). 아래는 원본 계약(offset·speed) 그대로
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
                    if (r.Ok) Store.AddRecent("video", output);
                    return new JsonObject { ["ok"] = r.Ok, ["detail"] = FfmpegService.Tail(r.Detail, 2500), ["output"] = r.Ok ? output : null };
                }
            case "showOutput":
            case "showInFolder":
                {
                    var file = S(a, "file");
                    if (string.IsNullOrEmpty(file) || (!File.Exists(file) && !Directory.Exists(file))) return false;
                    Explorer.Show(file); return true;
                }
            case "openFolder": // 저장 폴더 열기: 아직 없으면 만들고, 쓸 수 없는 폴더면 대신 저장하는 앱 폴더를 열고 알린다(strict면 오류: 편집기는 대신 저장하지 않음)
                {
                    var kind = S(a, "kind");
                    if (Array.IndexOf(Store.FolderKinds, kind) < 0) throw new BridgeError("잘못된 저장 경로 종류입니다.");
                    Store.ForgetWritable(Store.WantedFolder(kind)); // 그사이 지웠거나 다시 꽂은 드라이브일 수 있어 기억한 결과를 쓰지 않는다
                    var dir = Store.FolderFor(kind, out bool fallback);
                    if (fallback && B(a, "strict")) throw new BridgeError("연결된 폴더를 사용할 수 없습니다.");
                    Explorer.Show(dir); return new JsonObject { ["path"] = dir, ["fallback"] = fallback };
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

            // ================= 오디오 합성 화면(mux.html) =================
            case "mediaInfo":
                {
                    var file = MediaArg(a); var p = await MuxService.Probe(file);
                    return new JsonObject { ["path"] = file, ["name"] = Path.GetFileName(file), ["url"] = form.MediaUrl(file), ["duration"] = p.Duration, ["width"] = p.Width, ["height"] = p.Height, ["hasVideo"] = p.HasVideo, ["hasAudio"] = p.HasAudio, ["exact"] = p.Exact };
                }
            case "mediaPeaks":
                {
                    var file = MediaArg(a); return await Job("peaks-" + (S(a, "slot") ?? "audio"), async stop =>
                    {
                        var sw = Stopwatch.StartNew(); var (peaks, seconds) = await MuxService.Peaks(file, stop);
                        return new JsonObject { ["peaks"] = Convert.ToBase64String(peaks), ["duration"] = seconds, ["ms"] = sw.ElapsedMilliseconds };
                    });
                }
            case "audioPreview":
                {
                    var file = MediaArg(a); return await Job("audio-preview", async stop =>
                    {
                        // 폴더는 일마다 따로 둔다: 취소하면 FFmpeg가 꺼진 뒤에 자기 것을 지운다
                        DropPreview(); var dir = Path.Combine(Store.WorkDir, "mux-" + Guid.NewGuid().ToString("N")[..8]); Program.TempDirs.Add(dir);
                        try { var wav = await MuxService.PreviewWav(file, D(a, "duration", 0), dir, stop); stop.ThrowIfCancellationRequested(); previewDir = dir; return new JsonObject { ["url"] = form.MediaUrl(wav) }; }
                        catch { try { Directory.Delete(dir, true); } catch { } throw; }
                    });
                }
            case "muxTarget": // 저장 위치를 따로 정하지 않았을 때 저장될 자리(영상 저장 폴더)
                {
                    // output: 고른 자리에 이미 저장했으면 그 옆의 겹치지 않는 이름
                    var o = S(a, "output") is { Length: > 0 } want ? Store.UniquePath(Path.GetDirectoryName(want), Path.GetFileName(want)) : MuxTarget(S(a, "video")); return new JsonObject { ["output"] = o, ["folder"] = Path.GetDirectoryName(o), ["name"] = Path.GetFileName(o) };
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
            case "recapture": await App.Recapture(form, B(a, "unsaved")); return true;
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
                    using var bmp = Imaging.FromBytes(body); Clip.SetImage(bmp, body.ToArray()); Clip.Own(form); return true;
                }
            case "autoCopyImage": return await Clip.Auto(form, body);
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
            // ================= 로고·글자 워터마크 설정(watermark.html) =================
            case "getWatermark":
                {
                    var j = Store.S.gifWatermark.ToJson();
                    j["enabled"] = Store.S.gifWatermarkOn;
                    return j;
                }
            case "saveWatermark":
                {
                    var next = WatermarkSettings.FromJson(a, Store.S.gifWatermark);
                    Store.S.gifWatermark = next;
                    if (a?["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var on)) Store.S.gifWatermarkOn = on;
                    Store.Save();
                    GifFloatSession.Current?.OnWatermarkChanged();
                    var res = Store.S.gifWatermark.ToJson();
                    res["enabled"] = Store.S.gifWatermarkOn;
                    return res;
                }
            case "previewWatermark":
                {
                    int w = Math.Clamp((int)D(a, "width", 640), 16, 3840);
                    int h = Math.Clamp((int)D(a, "height", 480), 16, 3840);
                    var draft = WatermarkSettings.FromJson(a?["watermark"] ?? a, Store.S.gifWatermark);
                    var (png, missing, ms) = await Task.Run(() => WatermarkRenderer.RenderPreviewPng(new Size(w, h), draft));
                    return new JsonObject
                    {
                        ["dataUrl"] = "data:image/png;base64," + Convert.ToBase64String(png),
                        ["logoMissing"] = missing,
                        ["renderMs"] = ms,
                    };
                }
            case "pickLogoFile":
                return Dialogs.OpenFile(form, "이미지 파일|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|모든 파일|*.*");
            case "pickWatermarkFont":
                {
                    var picked = Dialogs.PickFont(form,
                        S(a, "fontFamily") ?? Store.S.gifWatermark.fontFamily,
                        (int)D(a, "fontSize", Store.S.gifWatermark.fontSize),
                        B(a, "fontBold", Store.S.gifWatermark.fontBold),
                        B(a, "fontItalic", Store.S.gifWatermark.fontItalic));
                    if (picked == null) return null;
                    return new JsonObject
                    {
                        ["fontFamily"] = picked.Value.family,
                        ["fontSize"] = picked.Value.size,
                        ["fontBold"] = picked.Value.bold,
                        ["fontItalic"] = picked.Value.italic,
                    };
                }
            case "log": Log.Info($"{form.Page}: {S(a, "msg")}"); return true;
        }
        throw new BridgeError("알 수 없는 요청: " + method);
    }

    string previewDir;
    void DropPreview() { if (previewDir == null) return; try { Directory.Delete(previewDir, true); } catch { } previewDir = null; }
    static string MediaArg(JsonNode a)
    {
        var file = S(a, "path");
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) throw new BridgeError("파일을 찾을 수 없습니다.");
        if (!PathGuard.HasExt(file, MuxService.AudioExts)) throw new BridgeError("지원하지 않는 파일 형식입니다.");
        if (FfmpegService.Find() == null) throw new BridgeError("FFmpeg 실행 파일을 찾지 못했습니다.");
        return Path.GetFullPath(file);
    }
    /// <summary>같은 이름의 앞선 일을 취소하고 새로 한다(파일을 연달아 바꿀 때)</summary>
    async Task<JsonNode> Job(string id, Func<CancellationToken, Task<JsonNode>> work)
    {
        var cts = NewJob(id);
        try { return await work(cts.Token); }
        finally { if (jobs.TryGetValue(id, out var now) && now == cts) jobs.Remove(id); }
    }
    static string MuxTarget(string video)
    {
        if (string.IsNullOrEmpty(video)) throw new BridgeError("파일을 선택해 주세요.");
        return Store.UniquePath(Store.VideoFolder(), PathGuard.SafeName(Path.GetFileNameWithoutExtension(video) + "_audio.mp4", ".mp4"));
    }

    /// <summary>오디오 합성: 자른 조각을 정한 시점에 놓고 원본 소리를 섞기·구간 교체·음소거로 처리한다. 인자 { video, clips: [{ audio, start, end, at, volume, fadeIn, fadeOut }], mode, origVolume, output, unique }.
    /// output이 없으면 영상 저장 폴더에, unique면 같은 이름을 덮어쓰지 않고 번호를 붙여 저장한다</summary>
    async Task<JsonNode> MuxClips(JsonNode a, JsonArray clips)
    {
        string video = S(a, "video"), output = S(a, "output");
        if (string.IsNullOrEmpty(video)) throw new BridgeError("파일을 선택해 주세요.");
        var job = new MuxJob { Video = video, Mode = S(a, "mode") ?? "mix", OrigVolume = D(a, "origVolume", 1) };
        foreach (var c in clips) job.Clips.Add(new MuxClip { Path = S(c, "audio"), Start = D(c, "start"), End = D(c, "end"), At = D(c, "at"), Volume = D(c, "volume", 1), FadeIn = D(c, "fadeIn", 0), FadeOut = D(c, "fadeOut", 0) });
        if (!File.Exists(video) || job.Clips.Any(c => !File.Exists(c.Path))) throw new BridgeError("입력 파일을 찾을 수 없습니다.");
        bool asked = !string.IsNullOrEmpty(output);
        if (asked && !PathGuard.HasExt(output, ".mp4")) throw new BridgeError("출력 파일은 MP4여야 합니다.");
        if (asked && !Directory.Exists(Path.GetDirectoryName(output))) throw new BridgeError("저장 폴더가 존재하지 않습니다.");
        if (!asked) output = MuxTarget(video); else if (B(a, "unique")) output = Store.UniquePath(Path.GetDirectoryName(output), Path.GetFileName(output));
        PathGuard.NoOverwrite(output, job.Clips.Select(c => c.Path).Append(video).ToArray());
        return await Job("mux", async stop =>
        {
            using var busy = Busy.Enter("오디오 합성"); var sw = Stopwatch.StartNew();
            var p = await MuxService.Probe(video); if (!p.HasVideo) throw new BridgeError("영상이 없는 파일입니다.");
            job.Duration = p.Duration; job.HasAudio = p.HasAudio; job.Mono = p.Mono; MuxService.Normalize(job);
            foreach (var same in job.Clips.GroupBy(c => c.Path)) { var q = await MuxService.Probe(same.Key); if (!q.HasAudio) throw new BridgeError("소리가 없는 파일입니다."); foreach (var c in same) { c.Mono = q.Mono; c.Exact = q.Exact; } }
            var (r, saved) = await MuxService.Run(job, output, asked && !B(a, "unique"), line => Progress(line, "mux"), stop);
            if (r.Ok) Store.AddRecent("video", saved);
            return new JsonObject { ["ok"] = r.Ok, ["detail"] = FfmpegService.Tail(r.Detail, 2500), ["output"] = r.Ok ? saved : null, ["mode"] = job.Mode, ["duration"] = job.Duration, ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 2) };
        });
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

/// <summary>Windows 탐색기로 폴더 보여 주기</summary>
static class Explorer
{
    public static string Last; // 시험용: 시험 중에는 탐색기를 켜지 않고 적어만 둔다
    /// <summary>폴더는 그 안을 열고, 파일은 그 파일을 선택한 채로 연다</summary>
    public static void Show(string path)
    {
        Last = path; if (Program.TestMode) return;
        Process.Start(new ProcessStartInfo("explorer.exe", (Directory.Exists(path) ? "\"" : "/select,\"") + path + "\"") { UseShellExecute = false });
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
    // ---- 편집 창 자동 복사: 편집 뒤에 다른 곳에서 복사한 것이 있으면 덮지 않는다 ----
    static int edits;
    /// <summary>편집이 하나 끝났을 때의 클립보드 번호를 적어 둔다. 넣을 때 번호가 그대로여야 넣는다. late(창을 벗어나며 확정된 텍스트)는 마지막으로 글자를 친 때의 번호를 쓴다</summary>
    public static void Edited(EditorForm f, bool late = false) { f.ClipSeq = late && f.ClipTyped != 0 ? f.ClipTyped : W.GetClipboardSequenceNumber(); f.ClipEdit = ++edits; }
    public static void Typed(EditorForm f) => f.ClipTyped = W.GetClipboardSequenceNumber();
    /// <summary>이 창이 직접 [복사]했다: 복사하는 사이에 끝낸 이 창의 편집은 이어서 넣어도 된다. 다른 창의 앞선 편집은 덮지 않게 그대로 둔다</summary>
    public static void Own(EditorForm f) { if (!Dry && Mine()) f.ClipSeq = f.ClipTyped = W.GetClipboardSequenceNumber(); }
    public static int AutoSet, AutoSkip; public static double AutoUiMs; public static string LastAuto = ""; // 시험용: 넣은 횟수, 안 덮은 횟수, 화면 스레드를 쓴 시간
    /// <summary>합성한 그림을 넣는다. 그림 풀기는 다른 스레드에서 하고(큰 그림도 창과 키 입력이 안 멈춤), 클립보드에 넣는 것만 화면 스레드에서 한다. 덮으면 안 되는 상황이면 false</summary>
    public static async Task<bool> Auto(EditorForm f, ArraySegment<byte> body)
    {
        if (body.Count < 8) throw new BridgeError("그림 데이터가 없습니다.");
        int no = f.ClipEdit;
        var (d, flat, size) = await Task.Run(() =>
        {
            var png = body.ToArray(); using var img = Image.FromStream(new MemoryStream(png)); var o = PngData(img, png, out var fl, slim: true); return (o, fl, img.Size);
        });
        using (flat)
        {
            LastAuto = $"image:{size.Width}x{size.Height}"; if (Dry) { AutoSet++; return true; }
            for (int i = 0; ; i++)
            {
                uint before = W.GetClipboardSequenceNumber();
                if (before != f.ClipSeq) { AutoSkip++; Log.Info("자동 복사 안 함: 편집 뒤 클립보드가 바뀜"); return false; }
                var sw = System.Diagnostics.Stopwatch.StartNew(); bool ok = false;
                try { Clipboard.SetDataObject(d, true, 0, 0); ok = true; }
                catch (System.Runtime.InteropServices.ExternalException) when (i < 25) { } // 다른 프로그램이 클립보드를 쓰는 중
                catch (System.Runtime.InteropServices.ExternalException) { throw new BridgeError("클립보드 자동 복사 실패"); }
                finally { AutoUiMs = sw.Elapsed.TotalMilliseconds; if (ok || Mine()) Moved(f, no, before, W.GetClipboardSequenceNumber()); }
                if (ok) { AutoSet++; if (Program.TestMode) Log.Info($"자동 복사 들어감 {size.Width}x{size.Height}"); return true; }
                await Task.Delay(40);
            }
        }
    }
    static bool Mine() { W.GetWindowThreadProcessId(W.GetClipboardOwner(), out var pid); return pid == Environment.ProcessId; }
    // 자동 복사가 올린 번호는 '다른 곳에서 복사함'으로 세지 않는다: 이 창과, 이 그림보다 나중에 편집한 다른 편집 창의 번호를 같이 옮긴다
    static void Moved(EditorForm f, int no, uint before, uint after) { foreach (var o in EditorForm.Open) { if (o.ClipSeq == before && (o == f || o.ClipEdit > no)) o.ClipSeq = after; if (o == f && o.ClipTyped == before) o.ClipTyped = after; } }
    /// <summary>slim: .NET 프로그램끼리만 쓰는 중복 형식(System.Drawing.Bitmap)을 빼고 PNG와 비트맵만 넣는다. 그 형식은 그림을 한 번 더 압축해 5120×1440에서 약 0.4초 동안 프로그램을 멈춘다</summary>
    public static DataObject PngData(Image img, byte[] png, out Bitmap flat, bool slim = false)
    {
        flat = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flat)) { g.Clear(Color.White); g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half; g.DrawImage(img, new Rectangle(Point.Empty, img.Size)); }
        var d = new DataObject(); if (slim) d.SetData(DataFormats.Bitmap, false, flat); else d.SetImage(flat); d.SetData("PNG", false, new MemoryStream(png)); return d;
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
