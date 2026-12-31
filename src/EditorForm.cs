using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CapStudio;

/// <summary>WebView2 화면 창 하나(통합 창·편집(캡처 그림)·런처). 통합 창(editor)은 영상 편집·프로젝트·히스토리·편집기 설정과 오디오 합성(mux)·앱 설정(settings)을 한 창 안에서 바꿔 보인다.
/// 화면 파일은 https://app.capstudio.local/ 로 연다.
/// 창을 전부 닫으면 WebView2 프로세스가 내려가 트레이 대기 메모리가 작아진다</summary>
class EditorForm : Form
{
    public const string Host = "app.capstudio.local";
    public readonly string Page;
    public WebView2 View { get; private set; } = NewView();
    static WebView2 NewView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x12, 0x12, 0x12) };
    public readonly Bridge Bridge;
    public JsonObject InitData = new();
    public bool Ready;                       // 화면이 떠서 메시지를 받을 수 있음
    public event Action PageReady;
    public Action<string> OnPageEvent;       // 화면이 보낸 알림(시험·창 사이 연결용)
    readonly List<string> pending = new();   // 화면이 뜨기 전에 온 메시지
    // ---- 통합 창(editor)만: 지금 보이는 화면과 저장하지 않은 작업 ----
    public string Tab;                       // editor · projects · history · about · mux · settings
    public string Work;                      // 끄면 잃는 작업의 이름(편집 중인 영상, 오디오 합성). 없으면 null
    public bool LeftSettings;                // 앱 설정 말고 다른 화면도 봤음(첫 실행에서 닫을 때 실행 창을 열지 정함)
    public static string TitleOf(string tab) => "CapStudio · " + (tab == "mux" ? "오디오 합성" : tab == "settings" ? "앱 설정" : "영상·GIF 편집기");
    // ---- 편집 창(annotate)만: 자동 복사(Clip.Auto) ----
    public uint ClipSeq, ClipTyped; public int ClipEdit;  // 마지막 편집 때의 클립보드 번호와 편집 순서
    readonly Dictionary<int, TaskCompletionSource> flushes = new(); int flushNo; bool flushed;
    readonly Dictionary<string, string> media = new();
    static Task<CoreWebView2Environment> envTask;
    public static readonly List<EditorForm> Open = new();
    public static readonly Color PageColor = Color.FromArgb(0x12, 0x12, 0x12);
    protected override bool ShowWithoutActivation => Program.TestMode;

    public EditorForm(string page, JsonObject init = null)
    {
        Page = page; if (init != null) InitData = init;
        Bridge = new Bridge(this);
        BackColor = PageColor; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }
        Controls.Add(View);
        HandleCreated += (s, e) => W.DarkTitle(Handle);
        Load += async (s, e) => await Init();
        Deactivate += (s, e) => { if (Page == "annotate" && !closed) _ = FlushClip(0); }; // 다른 프로그램으로 가는 순간: 아직 안 넣은 편집이 있으면 화면이 바로 넣는다
        FormClosing += (s, e) =>
        {
            if (Page == "annotate" && Ready && !flushed && !App.Quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; _ = FlushAndClose(); return; }
            if (e.CloseReason == CloseReason.UserClosing && !App.Quitting && CloseAsk() is { } ask
                && !(Program.TestMode ? TestAsk?.Invoke(ask) ?? true : MessageBox.Show(this, ask, "CapStudio", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)) e.Cancel = true;
        };
        FormClosed += (s, e) =>
        {
            closed = true; Open.Remove(this); Bridge.Dispose();
            if (Page == "editor" && App.Tray is { HotkeysSuspended: true }) App.Tray.SuspendHotkeys(false);
            // 화면 부품이 켜지는 도중에 치우면 주인 없는 브라우저 프로세스가 몇 초 남아 바로 다시 여는 창이 6초 늦거나 실패한다.
            // 창에서 떼어만 두고, 다 켜진 뒤 Init이 치운다
            if (starting && !App.Quitting) Controls.Remove(View); else try { View.Dispose(); } catch { }
            if (Open.Count == 0) { envTask = null; App.IdleSoon(); }
        };
        Open.Add(this);
    }

    /// <summary>편집 창에 아직 클립보드에 안 넣은 편집이 있으면 바로 넣게 하고 기다린다. ms가 0이면 알리기만 한다</summary>
    public async Task FlushClip(int ms)
    {
        if (Page != "annotate" || !Ready || closed) return;
        int id = ++flushNo; var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); if (ms > 0) flushes[id] = done;
        Post(new JsonObject { ["t"] = "clipFlush", ["id"] = id });
        if (ms > 0 && await Task.WhenAny(done.Task, Task.Delay(ms)) != done.Task) Log.Info("자동 복사를 기다리다 넘어감");
        flushes.Remove(id);
    }
    bool closing;
    async Task FlushAndClose()
    {
        if (closing) return; closing = true;
        try { await FlushClip(FlushWait); } finally { flushed = true; Close(); }
    }
    public const int FlushWait = 3000; // 창을 닫거나 끌 때 마지막 편집을 넣기까지 기다리는 시간

    public static Func<string, bool> TestAsk; // 시험용: 확인 창 대신 답함(없으면 닫음)
    /// <summary>창을 닫기 전에 물을 글. 물을 일이 없으면 null</summary>
    public string CloseAsk()
    {
        if (Page != "editor") return null;
        if (Busy.IsBusy) return "진행 중인 작업이 있습니다. 창을 닫을까요?";
        // 앱 설정을 닫는다고 생각하고 X를 누르면 안 보이는 편집 내용까지 사라진다. 지금 화면에 안 보이는 작업이 있을 때만 묻는다
        string here = Tab == "mux" ? MuxWork : Tab == "settings" ? null : EditWork;
        return Work == null || Work == here ? null : $"창을 닫으면 이 작업도 함께 닫힙니다: {Work}\n저장하지 않은 내용은 사라집니다. 닫을까요?";
    }
    public const string EditWork = "편집 중인 영상 있음", MuxWork = "오디오 합성 작업 있음"; // ui/capstudio-ext.js reportWork와 같은 글

    public static Size Dp(Size s, int dpi) => new(Coords.Scale(s.Width, dpi), Coords.Scale(s.Height, dpi));
    /// <summary>창 자리: 시험이면 --monitor로 고른 모니터, 아니면 마우스가 있는 모니터의 가운데</summary>
    public void PlaceCenter(Size logical)
    {
        var scr = App.TargetScreen();
        var wa = scr.WorkingArea; int dpi = W.DpiAt(new Point(wa.X + wa.Width / 2, wa.Y + wa.Height / 2));
        var px = Dp(logical, dpi);
        int w = Math.Min(px.Width, wa.Width - 40), h = Math.Min(px.Height, wa.Height - 40);
        Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
    }

    static Task<CoreWebView2Environment> Env()
    {
        return envTask ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.DataDir, "webview"),
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required" });
    }

    bool closed, starting;
    /// <summary>화면 부품을 켠다. 먼저 닫은 창의 브라우저 프로세스가 내려가는 중이면 실패할 수 있어(0x80080005) 새로 만들어 세 번까지 켠다</summary>
    async Task StartView()
    {
        starting = true;
        try
        {
            for (int i = 1; ; i++)
            {
                try { await View.EnsureCoreWebView2Async(await Env()); return; }
                catch (Exception e) when (e is not WebView2RuntimeNotFoundException && i < 3 && !closed && !IsDisposed && !App.Quitting)
                {
                    Log.Info($"{Page}: 화면 부품 다시 켬 {i} (0x{e.HResult:X8})"); ViewRetries++; envTask = null;
                    var old = View; Controls.Remove(old); try { old.Dispose(); } catch { }
                    View = NewView(); Controls.Add(View); await Task.Delay(300); if (closed) return;
                }
            }
        }
        finally { starting = false; }
    }

    async Task Init()
    {
        try
        {
            await StartView();
            if (closed) { Log.Info($"{Page}: 준비 전에 닫힘"); View.Dispose(); return; }
            var cw = View.CoreWebView2;
            cw.Settings.AreDefaultContextMenusEnabled = Program.Dev; cw.Settings.AreDevToolsEnabled = Program.Dev || Program.TestMode;
            cw.Settings.IsZoomControlEnabled = false; cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.AreBrowserAcceleratorKeysEnabled = Program.Dev; cw.Settings.IsPasswordAutosaveEnabled = false; cw.Settings.IsGeneralAutofillEnabled = false;
            // 화면 파일·브리지·등록한 파일을 모두 이 주소 하나로 직접 내준다(가상 호스트 매핑을 쓰면 브리지 요청이 프로그램까지 오지 않는다)
            cw.AddWebResourceRequestedFilter($"https://{Host}/*", CoreWebView2WebResourceContext.All);
            cw.WebResourceRequested += OnResource;
            cw.WebMessageReceived += OnMessage;
            cw.NewWindowRequested += (s, e) => { e.Handled = true; };
            // 우리 화면 주소 밖으로는 이동하지 않는다(창에 파일을 끌어다 놓으면 그 파일로 넘어가 편집 내용이 사라지고 남의 스크립트가 브리지를 부를 수 있다)
            cw.NavigationStarting += (s, e) => { if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; BlockedNavigations++; Log.Info($"{Page}: 화면 이동 막음"); } };
            cw.FrameNavigationStarting += (s, e) => { if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; BlockedNavigations++; Log.Info($"{Page}: 안쪽 화면 이동 막음"); } };
            cw.ProcessFailed += (s, e) => Log.Info($"{Page}: 화면 프로세스 실패 {e.ProcessFailedKind}");
            // 파일을 이어서 받을 때 브라우저가 띄우는 '여러 파일 다운로드' 확인에 막히지 않게 우리 화면만 허용한다
            cw.PermissionRequested += (s, e) => { if (e.PermissionKind == CoreWebView2PermissionKind.MultipleAutomaticDownloads && e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) { e.State = CoreWebView2PermissionState.Allow; Log.Info($"{Page}: 이어 받기 허용"); } };
            // 내려받기(저장 폴더를 정하지 않은 GIF·영상, 프로젝트 백업): 저장 대화상자 대신 다운로드 폴더로 바로 받는다
            cw.DownloadStarting += (s, e) => { e.Handled = true;
                if (Program.TestMode) { var td = Path.Combine(Store.DataDir, "downloads"); Directory.CreateDirectory(td); e.ResultFilePath = Path.Combine(td, Path.GetFileName(e.ResultFilePath)); } // 시험은 사용자의 다운로드 폴더를 쓰지 않는다
                Log.Info($"{Page}: 내려받기 {e.ResultFilePath}"); Bridge.Emit(new JsonObject { ["t"] = "download", ["path"] = e.ResultFilePath }); };
            cw.Navigate($"https://{Host}/{Page}.html{(Tab is "mux" or "settings" ? "#" + Tab : "")}"); // 첫 화면은 주소로 넘겨 편집 화면이 먼저 보이지 않게 한다
        }
        catch (Exception e)
        {
            // 화면이 준비되기 전에 창을 닫으면(런처를 빨리 여닫을 때) 생기는 오류는 알리지 않는다
            if (IsDisposed || Disposing || !IsHandleCreated || closed) { Log.Info($"{Page}: 준비 전에 닫힘"); try { View.Dispose(); } catch { } return; }
            Log.Error("화면 부품", e);
            if (!Program.TestMode) MessageBox.Show(this, (e is WebView2RuntimeNotFoundException ? "WebView2 런타임을 찾지 못했습니다. 설치.cmd를 다시 실행하면 자동으로 설치합니다.\n" : "화면을 켜지 못했습니다. 잠시 뒤 다시 열어 주세요.\n") + e.Message, "CapStudio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    public static int ViewRetries;        // 시험용: 화면 부품을 다시 켠 횟수
    public static int BlockedNavigations; // 시험용: 우리 주소 밖 이동을 막은 횟수

    public static string TestSlowFile; public static int TestSlowed; // 시험용(--test일 때만): 이 화면 파일을 0.4초 늦게 내줘 느린 PC를 흉내

    void OnMessage(object s, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var j = JsonNode.Parse(e.WebMessageAsJson) as JsonObject; var t = (string)j?["t"];
            if (t == "ready")
            {
                Ready = true;
                foreach (var m in pending) View.CoreWebView2.PostWebMessageAsJson(m);
                pending.Clear(); PageReady?.Invoke();
            }
            else if (t == "files")
            {
                // 끌어다 놓거나 고른 파일의 실제 경로(화면 쪽은 파일 내용만 알고 경로를 모른다)
                var paths = new JsonArray();
                foreach (var o in e.AdditionalObjects) paths.Add(o is CoreWebView2File f ? f.Path : "");
                Post(new JsonObject { ["t"] = "filePaths", ["id"] = j["id"]?.GetValue<int>() ?? 0, ["paths"] = paths });
            }
            else if (t == "view" && Page == "editor") OnTab((string)j["name"]);
            else if (t == "work" && Page == "editor") Work = (string)j["name"];
            else if (t == "typed" && Page == "annotate") Clip.Typed(this);
            else if (t == "edit" && Page == "annotate") Clip.Edited(this, j["late"]?.GetValue<bool>() == true);
            else if (t == "clipFlushed") { if (flushes.TryGetValue(j["id"]?.GetValue<int>() ?? 0, out var w)) w.TrySetResult(); }
            else if (t == "event") OnPageEvent?.Invoke((string)j["name"]);
        }
        catch (Exception ex) { Log.Error("화면 메시지", ex); }
    }

    void OnTab(string tab)
    {
        Tab = tab; Text = TitleOf(tab);
        if (tab == "settings") Updates.Auto(); else LeftSettings = true;
    }
    /// <summary>통합 창의 화면을 바꾼다. editor는 오디오 합성·앱 설정에서만 돌아온다(프로젝트·히스토리를 보고 있으면 그대로 둠)</summary>
    public void ShowTab(string tab) => Post(new JsonObject { ["t"] = "showView", ["name"] = tab });

    /// <summary>화면으로 알림을 보낸다. 화면이 아직 안 떴으면 뜬 뒤에 보낸다</summary>
    public void Post(JsonObject msg)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => Post(msg)); } catch { } return; }
        var json = msg.ToJsonString();
        if (!Ready) { pending.Add(json); return; }
        try { View.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
    }

    /// <summary>파일을 화면이 읽을 주소로 등록한다(등록한 파일만 읽힌다)</summary>
    public string MediaUrl(string file)
    {
        var token = Guid.NewGuid().ToString("N")[..16];
        media[token] = file;
        return $"https://{Host}/__media/{token}/{Uri.EscapeDataString(Path.GetFileName(file))}";
    }

    public static int RangeRequests; // 시험용: 부분 요청 수
    const int RangeMax = 4 << 20;
    /// <summary>"bytes=처음-끝"·"bytes=처음-"·"bytes=-뒤에서" 한 구간만. 한 번에 RangeMax까지. 파일 밖이거나 못 읽으면 null</summary>
    public static (long from, long to)? ParseRange(string h, long size)
    {
        var m = System.Text.RegularExpressions.Regex.Match(h ?? "", @"^\s*bytes=(\d{0,18})-(\d{0,18})\s*(?:,|$)"); if (!m.Success || size <= 0) return null;
        string a = m.Groups[1].Value, b = m.Groups[2].Value; if (a == "" && b == "") return null;
        long from = a == "" ? Math.Max(0, size - long.Parse(b)) : long.Parse(a), to = a == "" || b == "" ? size - 1 : Math.Min(size - 1, long.Parse(b));
        return from > to || from >= size ? null : (from, Math.Min(to, from + RangeMax - 1));
    }

    async void OnResource(object s, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = View.CoreWebView2.Environment;
        CoreWebView2WebResourceResponse Text(int code, string body, string type = "application/json; charset=utf-8")
            => env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)), code, code == 200 ? "OK" : "Error", $"Content-Type: {type}\nCache-Control: no-store");
        Uri uri; try { uri = new Uri(e.Request.Uri); } catch { return; }
        var path = uri.AbsolutePath;
        if (path.StartsWith("/__media/"))
        {
            var parts = path.Split('/');
            if (parts.Length >= 3 && media.TryGetValue(parts[2], out var file) && File.Exists(file))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                var type = ext switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".mp4" => "video/mp4", ".webm" => "video/webm", ".mkv" => "video/x-matroska", ".mov" => "video/quicktime",
                    ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".m4a" => "audio/mp4", ".aac" => "audio/aac", ".ogg" => "audio/ogg", ".flac" => "audio/flac", _ => "application/octet-stream" };
                string range = null; try { if (e.Request.Headers.Contains("Range")) range = e.Request.Headers.GetHeader("Range"); } catch { }
                // 화면 부품은 응답을 재생 속도와 상관없이 통째로 먼저 읽는다. 영상·소리의 부분 요청(Range)은 4MB씩만 줘서 큰 파일도 바로 그 자리로 이동하게 한다
                var part = range == null ? null : e.GetDeferral();
                try
                {
                    var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (range == null) e.Response = env.CreateWebResourceResponse(fs, 200, "OK", $"Content-Type: {type}\nAccept-Ranges: bytes\nCache-Control: no-store");
                    else using (fs)
                        {
                            RangeRequests++;
                            if (ParseRange(range, fs.Length) is not var (from, to)) e.Response = env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{fs.Length}\nCache-Control: no-store");
                            else
                            {
                                var buf = new byte[to - from + 1]; fs.Position = from; int got = await fs.ReadAtLeastAsync(buf, buf.Length, false);
                                e.Response = env.CreateWebResourceResponse(new MemoryStream(buf, 0, got), 206, "Partial Content", $"Content-Type: {type}\nAccept-Ranges: bytes\nContent-Range: bytes {from}-{from + got - 1}/{fs.Length}\nContent-Length: {got}\nCache-Control: no-store");
                            }
                        }
                }
                catch (Exception ex) { try { e.Response = Text(500, ex.Message, "text/plain; charset=utf-8"); } catch { } }
                finally { part?.Complete(); }
            }
            else e.Response = Text(404, "not found", "text/plain; charset=utf-8");
            return;
        }
        if (!path.StartsWith("/__bridge/"))
        {
            // 화면 파일: ui 폴더 안의 파일만
            var rel = Uri.UnescapeDataString(path.TrimStart('/')).Replace('/', Path.DirectorySeparatorChar);
            var file = Path.Combine(Store.UiDir, rel.Length == 0 ? "launcher.html" : rel);
            if (!PathGuard.Inside(Store.UiDir, file) || !File.Exists(file)) { e.Response = Text(404, "not found", "text/plain; charset=utf-8"); return; }
            var type = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8",
                ".png" => "image/png", ".svg" => "image/svg+xml", ".json" => "application/json; charset=utf-8", ".woff2" => "font/woff2", ".ttf" => "font/ttf", ".txt" => "text/plain; charset=utf-8", _ => "application/octet-stream"
            };
            CoreWebView2Deferral slow = null;
            if (Program.TestMode && TestSlowFile != null && Path.GetFileName(file) == TestSlowFile) { slow = e.GetDeferral(); TestSlowed++; await Task.Delay(400); }
            try { e.Response = env.CreateWebResourceResponse(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), 200, "OK", $"Content-Type: {type}\nCache-Control: no-store"); }
            catch (Exception ex) { e.Response = Text(500, ex.Message, "text/plain; charset=utf-8"); }
            finally { slow?.Complete(); }
            return;
        }
        // 브리지는 우리 화면이 보낸 POST만 받는다
        string origin = null; try { if (e.Request.Headers.Contains("Origin")) origin = e.Request.Headers.GetHeader("Origin"); } catch { }
        if (e.Request.Method != "POST" || !string.Equals(origin, $"https://{Host}", StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"{Page}: 브리지 요청 거절(출처 {origin ?? "없음"}, {e.Request.Method})");
            e.Response = Text(403, "forbidden", "text/plain; charset=utf-8"); return;
        }
        var deferral = e.GetDeferral();
        try
        {
            var method = path["/__bridge/".Length..];
            byte[] raw = Array.Empty<byte>();
            if (e.Request.Content != null) { using var ms = new MemoryStream(); e.Request.Content.CopyTo(ms); raw = ms.ToArray(); }
            // 본문: [4바이트 길이][JSON 인자][나머지는 파일 내용]
            JsonNode meta = null; ArraySegment<byte> body = default;
            if (raw.Length >= 4)
            {
                int n = BitConverter.ToInt32(raw, 0);
                if (n < 0 || n > raw.Length - 4) throw new Exception("잘못된 요청");
                if (n > 0) meta = JsonNode.Parse(Encoding.UTF8.GetString(raw, 4, n));
                body = new ArraySegment<byte>(raw, 4 + n, raw.Length - 4 - n);
            }
            JsonNode value;
            try
            {
                // 파일 선택 같은 모달 창이 WebView2 콜백 안에서 뜨지 않게 메시지 루프로 한 번 돌아갔다가 처리한다
                await Task.Yield();
                value = await Bridge.Handle(method, meta, body);
                e.Response = Text(200, new JsonObject { ["ok"] = true, ["value"] = value }.ToJsonString());
            }
            catch (OperationCanceledException) { e.Response = Text(200, new JsonObject { ["ok"] = false, ["error"] = "취소했습니다.", ["cancelled"] = true }.ToJsonString()); }
            catch (Exception ex)
            {
                if (ex is not BridgeError) Log.Error("브리지 " + method, ex);
                e.Response = Text(200, new JsonObject { ["ok"] = false, ["error"] = ex.Message }.ToJsonString());
            }
        }
        catch (Exception ex) { try { e.Response = Text(200, new JsonObject { ["ok"] = false, ["error"] = ex.Message }.ToJsonString()); } catch { } }
        finally { deferral.Complete(); }
    }

    /// <summary>화면에서 스크립트를 돌리고 결과(JSON)를 받는다. 시험·창 사이 연결용</summary>
    public async Task<JsonNode> Eval(string js)
    {
        var r = await View.CoreWebView2.ExecuteScriptAsync(js);
        return r == null ? null : JsonNode.Parse(r);
    }
}

/// <summary>화면에 그대로 보여 줄 안내성 오류(기록에 스택을 남기지 않는다)</summary>
class BridgeError : Exception { public BridgeError(string m) : base(m) { } }
