using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CapStudio;

/// <summary>설정(settings.json). 화면에서 바꾸는 값만 둔다. 모르는 키는 버린다</summary>
class Settings
{
    public Dictionary<string, string> hotkeys { get; set; } = new();
    public string afterCapture { get; set; } = "popup";   // popup(복사+팝업) · annotate(편집 창) · save(바로 저장)
    public string afterRecord { get; set; } = "editor";   // editor(편집기) · save(바로 저장)
    public int gifFps { get; set; } = 15;
    public int mp4Fps { get; set; } = 30;
    public bool recordAudio { get; set; } = true;
    public bool recordCursor { get; set; } = true;
    public int fixedW { get; set; } = 1280;
    public int fixedH { get; set; } = 720;
    public string ffmpegPath { get; set; } = "";
    public int[] lastRegion { get; set; }
    public bool readinessDone { get; set; }
    // GIF 플로팅 녹화 설정
    public int[] gifFloatRect { get; set; }
    public bool gifResizeOn { get; set; }
    public int gifResizeW { get; set; } = 480;
    public int gifResizeH { get; set; } = 360;
    public string gifQuality { get; set; } = "high";      // high · medium · low
    public bool gifWatermarkOn { get; set; }
    public WatermarkSettings gifWatermark { get; set; } = new();

    public static readonly (string id, string name, string def)[] HotkeyDefs =
    {
        ("region", "영역 캡처", "Ctrl+Shift+1"),
        ("window", "창 캡처", "Ctrl+Shift+2"),
        ("gif", "GIF 녹화", "Ctrl+Shift+3"),
        ("mp4", "MP4 녹화", "Ctrl+Shift+4"),
        ("full", "전체 화면 캡처", ""),
        ("last", "직전 영역 캡처", ""),
    };
    public string Hotkey(string id) => hotkeys != null && hotkeys.TryGetValue(id, out var v) ? v ?? "" : HotkeyDefs.First(d => d.id == id).def;
    public void Normalize()
    {
        hotkeys ??= new();
        if (afterCapture is not ("popup" or "annotate" or "save")) afterCapture = "popup";
        if (afterRecord is not ("editor" or "save")) afterRecord = "editor";
        gifFps = Math.Clamp(gifFps, 5, 30); mp4Fps = Math.Clamp(mp4Fps, 10, 60);
        fixedW = Math.Clamp(fixedW, 16, 7680); fixedH = Math.Clamp(fixedH, 16, 4320);
        ffmpegPath ??= "";
        if (lastRegion is { Length: not 4 }) lastRegion = null;
        if (gifFloatRect is { Length: not 4 }) gifFloatRect = null;
        gifResizeW = Math.Clamp(gifResizeW, 16, 3840);
        gifResizeH = Math.Clamp(gifResizeH, 16, 3840);
        if (gifQuality is not ("high" or "medium" or "low")) gifQuality = "high";
        gifWatermark ??= new();
        gifWatermark.Normalize();
    }
}

class RecentItem { public string kind { get; set; } public string path { get; set; } public string time { get; set; } }

static class Store
{
    public static string DataDir, AppDir, UiDir, BinDir, WorkDir, LogDir;
    public static Settings S = new();
    public static bool FirstRun;
    static readonly JsonSerializerOptions Jo = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static string SettingsFile => Path.Combine(DataDir, "settings.json");
    static string FoldersFile => Path.Combine(DataDir, "export-folders.json");
    static string RecentFile => Path.Combine(DataDir, "recent.json");
    public static string DefaultData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CapStudio");

    public static void Init(string data)
    {
        DataDir = Path.GetFullPath(data ?? DefaultData);
        AppDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        UiDir = Path.Combine(AppDir, "ui");
        BinDir = Path.Combine(DataDir, "bin");
        WorkDir = Path.Combine(DataDir, "work");
        LogDir = Path.Combine(DataDir, "logs");
        Directory.CreateDirectory(DataDir); Directory.CreateDirectory(LogDir);
        // 작업 폴더를 우리가 새로 만들었거나 비어 있을 때만 표식을 둔다. 표식이 없는 폴더(원래 다른 파일이 있던 work)는 정리하지 않는다
        try { if (!Directory.Exists(WorkDir) || !Directory.EnumerateFileSystemEntries(WorkDir).Any()) { Directory.CreateDirectory(WorkDir); File.WriteAllText(Path.Combine(WorkDir, WorkMark), ""); } } catch { }
        Directory.CreateDirectory(WorkDir);
        FirstRun = !File.Exists(SettingsFile);
        try { if (!FirstRun) S = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? new(); }
        catch (Exception e) { Log.Error("설정 읽기", e); S = new(); }
        S.Normalize();
    }
    public static void Save()
    {
        try { S.Normalize(); WriteAtomic(SettingsFile, JsonSerializer.Serialize(S, Jo)); FirstRun = false; }
        catch (Exception e) { Log.Error("설정 저장", e); }
    }
    static void WriteAtomic(string file, string text)
    {
        var tmp = file + ".tmp"; File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, file, true);
    }

    // ---- 저장 폴더(gif · video · capture). gif·video가 비면 원본 편집기처럼 내려받기로, capture가 비면 사진 폴더 아래 CapStudio ----
    public static readonly string[] FolderKinds = { "gif", "video", "capture" };
    public static Dictionary<string, string> Folders()
    {
        var o = new Dictionary<string, string> { ["gif"] = "", ["video"] = "", ["capture"] = "" };
        try
        {
            if (File.Exists(FoldersFile))
            {
                var j = JsonNode.Parse(File.ReadAllText(FoldersFile)) as JsonObject;
                foreach (var k in FolderKinds) if (j?[k] is JsonValue v && v.TryGetValue<string>(out var s)) o[k] = s ?? "";
            }
        }
        catch { }
        return o;
    }
    public static Dictionary<string, string> SetFolder(string kind, string path)
    {
        var o = Folders(); o[kind] = path ?? ""; ForgetWritable();
        WriteAtomic(FoldersFile, JsonSerializer.Serialize(o, Jo));
        return o;
    }
    // ---- 저장 폴더: 정한 폴더 → 기본 폴더(사진·동영상) → 쓸 수 없으면 앱 데이터 폴더 ----
    // Windows '제어된 폴더 액세스'가 켜진 PC는 사진·동영상 폴더에 쓰지 못한다. 그때도 캡처·녹화가 실패하지 않게 앱 폴더로 대신 저장하고 준비 상태에 알린다.
    static readonly Dictionary<string, (bool ok, long at)> writable = new(StringComparer.OrdinalIgnoreCase);
    public static bool CanWrite(string dir)
    {
        // 결과를 잠깐 기억한다. 막힌 폴더는 다시 두드릴 때마다 Windows 보안 알림이 뜨므로 더 오래(10분) 기억하고, 설정의 [다시 점검]·폴더 변경 때만 새로 본다
        lock (writable) if (writable.TryGetValue(dir, out var c) && Environment.TickCount64 - c.at < (c.ok ? 60000 : 600000)) return c.ok;
        bool ok;
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".capstudio-write-" + Guid.NewGuid().ToString("N")[..6]);
            File.WriteAllText(probe, ""); File.Delete(probe); ok = true;
        }
        catch { ok = false; }
        lock (writable) writable[dir] = (ok, Environment.TickCount64);
        return ok;
    }
    public static void ForgetWritable(string dir) { lock (writable) writable.Remove(dir); }
    public static void ForgetWritable() { lock (writable) writable.Clear(); }
    static string DefaultFolder(string kind)
    {
        // 시험 중에는 사용자의 사진·동영상 폴더를 건드리지 않는다
        if (Program.TestMode) return Path.Combine(DataDir, "default-" + (kind == "capture" ? "pictures" : "videos"));
        return Path.Combine(Environment.GetFolderPath(kind == "capture" ? Environment.SpecialFolder.MyPictures : Environment.SpecialFolder.MyVideos), "CapStudio");
    }
    /// <summary>원하는 저장 폴더(정한 폴더, 없으면 기본 폴더). 쓸 수 있는지는 보지 않는다</summary>
    public static string WantedFolder(string kind)
    {
        var o = Folders(); var f = o.GetValueOrDefault(kind);
        if (string.IsNullOrEmpty(f) && kind == "gif") f = o.GetValueOrDefault("video");
        return string.IsNullOrEmpty(f) ? DefaultFolder(kind) : f;
    }
    /// <summary>실제로 저장할 폴더. 원하는 폴더에 쓸 수 없으면 앱 데이터 폴더 안 saved</summary>
    public static string FolderFor(string kind, out bool fallback)
    {
        var want = WantedFolder(kind); fallback = false;
        if (CanWrite(want)) return want;
        fallback = true;
        var f = Path.Combine(DataDir, "saved", kind); Directory.CreateDirectory(f); return f;
    }
    public static string CaptureFolder() => FolderFor("capture", out _);
    public static string VideoFolder() => FolderFor("video", out _);
    public static string GifFolder() => FolderFor("gif", out _);

    // ---- 최근 캡처·녹화 ----
    public static List<RecentItem> Recent()
    {
        try { if (File.Exists(RecentFile)) return JsonSerializer.Deserialize<List<RecentItem>>(File.ReadAllText(RecentFile)) ?? new(); } catch { }
        return new();
    }
    public static void AddRecent(string kind, string path)
    {
        try
        {
            var l = Recent(); l.RemoveAll(x => string.Equals(x.path, path, StringComparison.OrdinalIgnoreCase));
            l.Insert(0, new RecentItem { kind = kind, path = path, time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
            if (l.Count > 20) l.RemoveRange(20, l.Count - 20);
            WriteAtomic(RecentFile, JsonSerializer.Serialize(l, Jo));
        }
        catch (Exception e) { Log.Error("최근 목록", e); }
    }

    /// <summary>캡처한 그림을 기록 폴더(history)에 PNG로 남기고 경로를 돌려준다. 미니 팝업의 편집·핀·저장이 이 파일을 쓴다. 20개를 넘으면 오래된 것부터 지운다</summary>
    public static string AddHistory(System.Drawing.Bitmap bmp)
    {
        var dir = Path.Combine(DataDir, "history"); Directory.CreateDirectory(dir);
        var file = UniquePath(dir, $"cap-{Stamp()}.png");
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        try
        {
            var old = new DirectoryInfo(dir).GetFiles("cap-*.png").OrderByDescending(f => f.LastWriteTimeUtc).Skip(20);
            foreach (var f in old) { try { f.Delete(); } catch { } }
        }
        catch { }
        return file;
    }

    /// <summary>폴더 안에 겹치지 않는 새 파일 자리를 만든다: 이름.확장자, 이름 (1).확장자 …</summary>
    public static string UniquePath(string folder, string filename)
    {
        string ext = Path.GetExtension(filename), stem = Path.GetFileNameWithoutExtension(filename);
        for (int i = 0; i < 10000; i++)
        {
            var c = Path.Combine(folder, i == 0 ? filename : $"{stem} ({i}){ext}");
            if (!File.Exists(c)) return c;
        }
        throw new Exception("저장 폴더에 같은 이름의 파일이 너무 많습니다.");
    }
    public static string Stamp() => DateTime.Now.ToString("yyyyMMdd_HHmmss");

    /// <summary>실패한 녹화의 임시 파일을 정리 대상(work)에서 꺼내 영상 폴더(안 되면 앱 폴더 saved/video)로 옮긴다. 옮긴 경로, 못 옮겼으면 null</summary>
    public static string KeepRecording(string temp)
    {
        if (string.IsNullOrEmpty(temp) || !File.Exists(temp)) return null;
        foreach (var dir in new[] { VideoFolder(), Path.Combine(DataDir, "saved", "video") })
        {
            try { Directory.CreateDirectory(dir); var o = UniquePath(dir, $"녹화_{Stamp()}.mp4"); File.Move(temp, o); return o; } catch { }
        }
        return null;
    }

    /// <summary>작업 폴더(work)에 남은 지난 임시 파일을 지운다. 하루 넘은 것만</summary>
    const string WorkMark = ".capstudio-work";
    public static void CleanWork()
    {
        try
        {
            if (!File.Exists(Path.Combine(WorkDir, WorkMark))) return;
            foreach (var p in Directory.GetFileSystemEntries(WorkDir))
            {
                try
                {
                    if (Path.GetFileName(p) == WorkMark) continue;
                    if (DateTime.Now - Directory.GetLastWriteTime(p) < TimeSpan.FromHours(24)) continue;
                    if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p);
                }
                catch { }
            }
        }
        catch { }
    }
}

static class Log
{
    public static string Dir => Store.LogDir;
    static readonly object Gate = new();
    static void Write(string level, string msg)
    {
        try
        {
            if (Dir == null) return;
            lock (Gate) File.AppendAllText(Path.Combine(Dir, $"capstudio-{DateTime.Now:yyyyMMdd}.log"), $"{DateTime.Now:HH:mm:ss.fff} {level} {msg}\r\n", Encoding.UTF8);
        }
        catch { }
    }
    public static void Info(string msg) => Write("info", msg);
    public static void Error(string what, Exception e) => Write("FAIL", what + ": " + e.GetType().Name + " " + e.Message + (e.StackTrace == null ? "" : "\r\n" + e.StackTrace));
}
