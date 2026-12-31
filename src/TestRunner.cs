using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Nodes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CapStudio;

/// <summary>시험 실행기: CapStudio.exe --data 폴더 --monitor 2 --test 시나리오 결과파일
/// 창은 포커스를 뺏지 않고 뜨고, 대화 상자는 Dialogs.TestAnswers의 답을 쓰고, 클립보드는 적어 두기만 한다(clipboard 시험 제외).
/// 결과는 JSON 파일로 남긴다. 시나리오 본문은 TestScenarios.cs</summary>
static partial class TestRunner
{
    public static int ExitCode = 1;
    static readonly JsonObject result = new();
    static readonly JsonArray checks = new();
    static bool allOk = true;
    static string outFile;
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Root => Path.GetDirectoryName(Path.GetFullPath(outFile));
    public static string Sample => Environment.GetEnvironmentVariable("CAPSTUDIO_TEST_SAMPLE") ?? Path.Combine(Root, "sample-1080p-10s.mp4");
    static string ShotDir { get { var d = Path.Combine(Root, "shots"); Directory.CreateDirectory(d); return d; } }

    public static void Start(string name, string output)
    {
        outFile = output; Clip.Dry = name is not ("clipboard" or "autoclip");
        App.Tray.Ui.BeginInvoke(async () =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                result["scenario"] = name; result["version"] = Program.Version;
                await Run(name);
            }
            catch (Exception e) { allOk = false; result["error"] = e.ToString(); Log.Error("시험 " + name, e); }
            result["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
            result["checks"] = checks; result["ok"] = allOk; ExitCode = allOk ? 0 : 1;
            try { File.WriteAllText(outFile, result.ToJsonString(Pretty)); } catch { }
            App.Quit();
        });
    }

    static Task Run(string name) => name switch
    {
        "boot" => Boot(),
        "regress" => Regress(),
        "ext" => Ext(),
        "nofFmpeg" => NoFfmpeg(),
        "ffdownload" => FfDownload(),
        "ui" => UiAudit(),
        "layout" => Layout(),
        "firstpaint" => FirstPaint(),
        "overlay" => OverlayDrag(),
        "erasecrop" => EraseCrop(),
        "edexport" => EdExport(),
        "edproject" => EdProject(),
        "appmore" => AppMore(),
        "reopen" => Reopen(),
        "firstmp4" => FirstMp4(),
        "playstop" => PlayStop(),
        "inline" => InlineViews(),
        "mux" => MuxView(),
        "muxout" => MuxOut(),
        "capture" => CaptureCoords(),
        "record" => RecordAv(),
        "flows" => Flows(),
        "hotkey" => HotkeyFlow(),
        "clipboard" => ClipboardReal(),
        "autoclip" => AutoClip(),
        "folders" => FolderButtons(),
        "recapture" => Recapture(),
        "panzoom" => PanZoom(),
        "giffloat" => GifFloatTest(),
        "watermark" => WatermarkTest(),
        "idle" => IdleMemory(),
        "unit" => Unit(),
        "dialog" => RealDialog(),
        "update" => UpdateFlow(),
        _ => throw new Exception("모르는 시험: " + name),
    };

    // ---------- 도우미 ----------
    public static void Check(string name, bool pass, object detail = null)
    {
        checks.Add(new JsonObject { ["name"] = name, ["pass"] = pass, ["detail"] = detail switch { null => null, JsonNode n => n.DeepClone(), _ => JsonValue.Create(detail.ToString()) } });
        if (!pass) allOk = false;
        Log.Info($"시험 {(pass ? "통과" : "실패")}: {name} {detail}");
    }
    public static void Note(string key, object value) => result[key] = value switch { null => null, JsonNode n => n.DeepClone(), double d => Math.Round(d, 3), int i => i, long l => l, bool b => b, _ => value.ToString() };
    public static Task Wait(int ms) => Task.Delay(ms);
    public static async Task<bool> Until(Func<bool> cond, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs) { if (cond()) return true; await Task.Delay(40); }
        return cond();
    }
    public static string Q(string s) => JsonSerializer.Serialize(s);

    /// <summary>화면에서 스크립트를 돌리고 값(Promise면 끝난 값)을 받는다</summary>
    public static Task<JsonNode> Js(EditorForm f, string expr) => JsIn(f, Scope.TryGetValue(f, out var view) ? view : null, expr);
    // 통합 창을 앱 설정·오디오 합성으로 열었으면(OpenReady) 스크립트를 그 안쪽 화면(iframe)에서 돌린다
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EditorForm, string> Scope = new();
    const string Doc = "document.getElementById('{0}').firstChild.contentWindow";
    static string FrameOf(string view) => Doc.Replace("{0}", view == "mux" ? "csMux" : "csSettings");
    /// <summary>view: null이면 창의 바깥 화면(편집기), mux·settings면 그 안쪽 화면</summary>
    public static async Task<JsonNode> JsIn(EditorForm f, string view, string expr)
    {
        if (view != null) expr = $"{FrameOf(view)}.eval({Q(expr)})";
        var payload = new JsonObject { ["expression"] = expr, ["awaitPromise"] = true, ["returnByValue"] = true, ["userGesture"] = true };
        var raw = await f.View.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", payload.ToJsonString());
        var j = JsonNode.Parse(raw);
        if (j["exceptionDetails"] is JsonNode ex) throw new Exception("JS: " + (ex["exception"]?["description"]?.ToString() ?? ex["text"]?.ToString()) + " ← " + (expr.Length > 160 ? expr[..160] : expr));
        return j["result"]?["value"];
    }
    static async Task<JsonNode> Cdp(EditorForm f, string method, JsonObject args = null)
        => JsonNode.Parse(await f.View.CoreWebView2.CallDevToolsProtocolMethodAsync(method, (args ?? new JsonObject()).ToJsonString()));

    // 화면 준비: 확인 창·알림 창이 시험을 멈추지 않게 하고, 기다림 도우미를 넣는다
    const string Prep = """
        (() => { window.confirm = () => true; window.__alerts = []; window.alert = m => { window.__alerts.push(String(m)); }; window.prompt = (m, d) => d;
          window.__until = async (fn, ms) => { const t = Date.now(); while (Date.now() - t < (ms || 30000)) { try { if (await fn()) return true; } catch (e) { } await new Promise(r => setTimeout(r, 80)); } return false; };
          window.__cycle = async (ms) => { await window.__until(() => busy, 6000); return await window.__until(() => !busy, ms || 180000); };
          return true; })()
        """;
    public static async Task<EditorForm> OpenReady(string page, string file = null)
    {
        var f = App.OpenWindow(page, file);
        if (!await Until(() => f.Ready, 30000)) throw new Exception(page + " 화면이 준비되지 않음");
        Scope.Remove(f);
        if (page is "mux" or "settings")
        {
            bool up = false; for (int i = 0; i < 300 && !up; i++) { up = f.Tab == page && (await JsIn(f, null, $"(() => {{ try {{ const w = {FrameOf(page)}; return !!w.csPage && w.document.readyState === 'complete'; }} catch (e) {{ return false; }} }})()"))?.GetValue<bool>() == true; if (!up) await Wait(50); }
            if (!up) throw new Exception(page + " 안쪽 화면이 준비되지 않음");
            Scope.Add(f, page);
        }
        await Js(f, Prep);
        return f;
    }
    /// <summary>파일 선택 칸에 실제 파일을 넣는다(사용자가 고른 것과 같은 경로로 change가 난다)</summary>
    static async Task SetFiles(EditorForm f, string selector, params string[] files)
    {
        var doc = await Cdp(f, "DOM.getDocument");
        var node = await Cdp(f, "DOM.querySelector", new JsonObject { ["nodeId"] = doc["root"]["nodeId"].GetValue<int>(), ["selector"] = selector });
        var arr = new JsonArray(); foreach (var x in files) arr.Add(x);
        await Cdp(f, "DOM.setFileInputFiles", new JsonObject { ["nodeId"] = node["nodeId"].GetValue<int>(), ["files"] = arr });
    }
    static async Task<bool> LoadSample(EditorForm f, string file = null)
    {
        await SetFiles(f, "#file", file ?? Sample);
        var ok = await Js(f, "__until(() => !!file && v.readyState >= 1 && Number.isFinite(v.duration) && !!window.gifStudioDesktop.sourcePath(file) && !!$('fileInfo').textContent, 30000)");
        await Wait(300);
        return ok?.GetValue<bool>() == true;
    }
    static async Task<string> Shot(EditorForm f, string name)
    {
        try
        {
            var r = await Cdp(f, "Page.captureScreenshot", new JsonObject { ["format"] = "png" });
            var p = Path.Combine(ShotDir, name + ".png"); File.WriteAllBytes(p, Convert.FromBase64String(r["data"].GetValue<string>())); return p;
        }
        catch (Exception e) { Log.Error("화면 그림", e); return null; }
    }
    static (int w, int h, int frames) GifInfo(string file)
    {
        var b = File.ReadAllBytes(file);
        if (b.Length < 13 || b[0] != 'G' || b[1] != 'I' || b[2] != 'F') return (0, 0, 0);
        int frames = 0; for (int i = 13; i < b.Length - 8; i++) if (b[i] == 0x21 && b[i + 1] == 0xF9 && b[i + 2] == 4 && b[i + 7] == 0) frames++;
        return (b[6] | b[7] << 8, b[8] | b[9] << 8, frames);
    }
    static async Task<string> StreamsOf(string file)
    {
        var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-i", file }, timeoutMs: 15000);
        return string.Join(" | ", r.Detail.Split('\n').Where(l => l.Contains("Stream #") || l.Contains("Duration:")).Select(l => l.Trim()));
    }
    static string Newest(string dir, string pattern) => Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles(pattern).OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault()?.FullName : null;

    // 편집기 창이 뜨고 첫 화면이 준비되는지
    static async Task Boot()
    {
        var f = await OpenReady("editor");
        Check("편집기 준비", f.Ready, (await Js(f, "document.title"))?.ToString());
        Check("확장 스크립트 로드", (await Js(f, "typeof window.capStudioExt"))?.ToString() == "object");
        // 새 프로필을 만들자마자(1초 안) 끄면 WebView2가 뒷정리를 6초쯤 한 뒤 스스로 끝난다(2026-12-23 3번 측정). 실행기의 5초 판정과 겹치지 않게 조금 있다가 끈다
        await Wait(4000);
    }

    /// <summary>--pattern x y w h 초: 다른 프로세스로 무늬 창을 띄운다(창 캡처가 남의 창을 잡는지 볼 때)</summary>
    public static int PatternProcess(string[] a, int i)
    {
        ApplicationConfiguration.Initialize();
        var form = new PatternForm(new Rectangle(int.Parse(a[i]), int.Parse(a[i + 1]), int.Parse(a[i + 2]), int.Parse(a[i + 3])));
        var t = new System.Windows.Forms.Timer { Interval = (a.Length > i + 4 ? int.Parse(a[i + 4]) : 30) * 1000 };
        t.Tick += (s, e) => Application.Exit(); t.Start();
        Application.Run(form);
        return 0;
    }
}

/// <summary>픽셀마다 색이 다른 무늬 창. 화면 (x,y)의 색이 자리로 정해져 있어 캡처가 1픽셀이라도 밀리면 드러난다</summary>
class PatternForm : Form
{
    readonly Bitmap bmp;
    public static Color At(int x, int y) => Color.FromArgb(x & 255, y & 255, (((x >> 8) & 15) << 4) | ((y >> 8) & 15));
    public PatternForm(Rectangle r)
    {
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        Text = "CapStudio 시험 무늬"; Bounds = r;
        bmp = Make(r.Width, r.Height);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
    }
    public static unsafe Bitmap Make(int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        for (int y = 0; y < h; y++) { uint* p = (uint*)(d.Scan0 + y * d.Stride); for (int x = 0; x < w; x++) p[x] = (uint)At(x, y).ToArgb(); }
        b.UnlockBits(d); return b;
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_NOACTIVATE; return p; } }
    protected override void OnPaint(PaintEventArgs e) { e.Graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; e.Graphics.DrawImageUnscaled(bmp, 0, 0); }
    /// <summary>캡처한 그림이 화면 자리 (sx,sy)부터의 무늬와 몇 픽셀 다른지. 0이면 1픽셀도 안 밀린 것</summary>
    public static unsafe int Mismatch(Bitmap shot, int sx, int sy)
    {
        int bad = 0; var d = shot.LockBits(new Rectangle(0, 0, shot.Width, shot.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        for (int y = 0; y < shot.Height; y++) { uint* p = (uint*)(d.Scan0 + y * d.Stride); for (int x = 0; x < shot.Width; x++) if ((p[x] & 0xFFFFFF) != ((uint)At(sx + x, sy + y).ToArgb() & 0xFFFFFF)) bad++; }
        shot.UnlockBits(d); return bad;
    }
}

/// <summary>검은 창. 정한 순간에 흰색으로 바뀐다(녹화본에서 화면과 소리가 같은 때 나오는지 볼 때)</summary>
class FlashForm : Form
{
    public FlashForm(Rectangle r)
    {
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black; Bounds = r;
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= W.WS_EX_NOACTIVATE | W.WS_EX_TOOLWINDOW; return p; } }
    public void Set(bool white) { BackColor = white ? Color.White : Color.Black; Refresh(); }
}

/// <summary>아주 작은 1kHz 소리(약 -48dBFS)를 기본 출력 장치로 낸다. On일 때만 소리가 나고 나머지는 무음</summary>
class TestTone : IWaveProvider, IDisposable
{
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    public const int Hz = 3500; // 음악·말소리가 적은 높이(다른 소리가 나는 PC에서도 가려내게)
    public volatile bool On; double phase; readonly WasapiOut output;
    public TestTone() { output = new WasapiOut(AudioClientShareMode.Shared, true, 20); output.Init(this); output.Play(); }
    public int Read(byte[] buffer, int offset, int count)
    {
        int frames = count / 8; var f = new float[frames * 2];
        for (int i = 0; i < frames; i++) { float v = On ? (float)(0.004 * Math.Sin(phase)) : 0f; if (On) phase += 2 * Math.PI * Hz / 48000; f[i * 2] = v; f[i * 2 + 1] = v; }
        Buffer.BlockCopy(f, 0, buffer, offset, frames * 8);
        return frames * 8;
    }
    public void Dispose() { try { output.Stop(); output.Dispose(); } catch { } }
}
