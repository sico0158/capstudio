using System.Text.Json.Nodes;
using ToolUpdate;

namespace CapStudio;

/// <summary>업데이트(0.2.0): 공용 업데이터(toolupdate)에 이 앱의 값을 주고 화면·트레이와 이어 준다.
/// 바꾸는 것은 프로그램 폴더뿐이라 설정·프로젝트·기록(데이터 폴더)은 그대로 남는다. 다운로드와 다시 시작은 사용자가 버튼을 눌렀을 때만 한다.
/// 모든 메서드는 UI 스레드에서 부른다</summary>
static class Updates
{
    static Updater up; static System.Windows.Forms.Timer poll, daily; static string phase = "idle"; static DateTime? laterAt; static DateTime autoAt;
    /// <summary>파일 교체를 시작해 새 작업을 받지 않는 중</summary>
    public static bool Applying { get; private set; }

    static UpdateOptions Options()
    {
        var o = new UpdateOptions
        {
            Exe = "CapStudio.exe", AppDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), DataDir = Store.DataDir, Version = Program.Version, LogFile = Path.Combine(Store.LogDir, "update.log"),
            MarkFile = ".capstudio-install", ClearEnv = new[] { "DIST_FIRSTRUN" }, RestartArgs = () => Program.RestartArgs(),
            Hold = () => OnUi(Hold), Release = () => OnUi(Release), Busy = Reason,
            Close = () => _ = CloseWhenHeld(),
        };
        // 시험(--test-update)만: 로컬 모의 릴리스 서버
        if (Program.TestUpdate && Environment.GetEnvironmentVariable("CAPSTUDIO_UPDATE_API") is { Length: > 0 } api)
        {
            o.Test = true; o.ApiBase = api.TrimEnd('/'); o.AllowHttp = true;
            o.Hosts = (Environment.GetEnvironmentVariable("CAPSTUDIO_UPDATE_HOSTS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Append(new Uri(api).Host).ToArray();
        }
        return o;
    }
    // 도우미가 프로그램 폴더를 잡은 뒤에 끈다(보통 1초 안). 먼저 끄면 그 사이 다시 켠 앱이 실행 파일을 써서 교체가 취소된다.
    // 기다리는 동안 도우미가 먼저 끝나 적용이 실패로 풀렸으면(Applying false) 끄지 않는다: 그 사이 연 작업을 잃는다
    static async Task CloseWhenHeld()
    {
        await Task.Run(async () => { for (int i = 0; i < 100 && Applying; i++) { try { if (Swapper.Held(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))) return; } catch { return; } await Task.Delay(100); } });
        App.Tray.Ui.BeginInvoke(() => { if (!Applying) return; Log.Info("업데이트 적용을 위해 끔"); App.Quit(true); });
    }
    static T OnUi<T>(Func<T> f) => App.Tray.Ui.InvokeRequired ? (T)App.Tray.Ui.Invoke(f) : f();

    /// <summary>지금 다시 시작하면 안 되는 이유(화면에 그대로 보임). 없으면 null. 저장하지 않은 것이 있을 수 있는 창도 이유가 된다</summary>
    public static string Reason()
    {
        if (Recorder.Current != null) return "녹화 중";
        if (GifFloatSession.Current != null || GifFloatSession.Starting) return "GIF 녹화 준비 중";
        if (RecordReady.Current != null || RecordReady.Starting) return "녹화 준비 중";
        if (App.Capturing) return "캡처 중";
        if (Busy.IsBusy) return "변환 중";
        // 통합 창은 앱 설정에서 [다시 시작]을 누르는 창이기도 하다. 열려 있는 것만으로 막지 않고, 끄면 잃는 작업이 있을 때만 막는다
        if (App.Find("editor") is { } ed && (ed.Work ?? (ed.Ready ? null : "영상·GIF 편집기 여는 중")) is { } work) return work;
        if (App.Find("annotate") != null) return "캡처 편집 창 열림";
        if (App.Find("watermark") != null) return "로고 설정 창 열림";
        if (PinForm.Open.Count > 0) return $"핀 고정 {PinForm.Open.Count}개 열림";
        if (Busy.OtherBusy()) return "다른 CapStudio 작업 중";
        return null;
    }
    /// <summary>파일 교체 직전: 하는 일이 있으면 그 이름, 없으면 새 캡처·녹화·변환·창을 막고 null</summary>
    public static string Hold()
    {
        if (Reason() is { } why) return why;
        if (!Busy.Block(true)) return "변환 중";
        Applying = true; Lock(true); return null;
    }
    public static bool Release() { Busy.Block(false); Applying = false; Lock(false); return true; }
    // 꺼지기까지 1초쯤 사이에 통합 창에서 새 작업을 시작해 잃지 않게 화면 조작을 막는다
    static void Lock(bool on) => App.Find("editor")?.Post(new JsonObject { ["t"] = "applying", ["on"] = on });

    /// <summary>끊긴 교체가 있거나 교체 중이면 true(이번 실행은 끝냄. 도우미가 다시 켠다)</summary>
    public static bool Resume() => Updater.Resume(Options());

    /// <summary>트레이가 뜬 뒤 한 번. 오래 켜 두는 프로그램이라 하루 안에도 가끔 다시 보게 한다(실제 요청은 6시간에 한 번 이하)</summary>
    public static void Start()
    {
        poll = new System.Windows.Forms.Timer { Interval = 700 }; poll.Tick += (s, e) => Watch();
        daily = new System.Windows.Forms.Timer { Interval = 3600_000 }; daily.Tick += (s, e) => Auto(); daily.Start();
        Auto();
    }
    /// <summary>자동 확인. 실행 창·설정을 열 때도 부른다</summary>
    public static void Auto() { try { Renew(); autoAt = DateTime.UtcNow; if (!Program.TestMode) up.StartAuto(); } catch (Exception e) { Log.Error("업데이트 자동 확인", e); } }

    // 업데이터의 [나중에]는 프로그램을 끌 때까지 안내를 숨긴다. 이 프로그램은 며칠씩 켜 두므로 쉬는 때에 새로 만들어 3일 기한만 따르게 한다
    static void Renew()
    {
        if (up != null)
        {
            if ((DateTime.UtcNow - autoAt).Duration() < TimeSpan.FromSeconds(1)) return; // 방금 시작한 자동 확인이 아직 "확인 중"을 세우기 전일 수 있다
            var s = up.Snapshot(); if ((bool)s["checking"]) return;
            var p = (string)s["phase"]; if (p != "idle" && !(p == "ready" && laterAt is { } t && DateTime.Now - t > TimeSpan.FromDays(3))) return;
        }
        up = new Updater(Options()); laterAt = null; phase = "idle";
    }

    /// <summary>트레이 메뉴 줄에 붙일 글. 알릴 것이 없으면 null</summary>
    public static string MenuText()
    {
        if (up == null) return null;
        var s = up.Snapshot();
        return (string)s["phase"] switch { "downloading" => "업데이트 다운로드 중", "verifying" => "업데이트 파일 검사 중", "ready" => $"{s["staged"]} 업데이트 준비됨", "applying" => "업데이트 적용 중", "error" => "업데이트 실패", _ => (bool)s["hasNew"] ? $"새 버전 {s["latest"]}" : null };
    }

    // 다운로드를 시작하고 창을 닫았으면 끝난 것을 알림 띠로 알린다
    static void Watch()
    {
        var s = up.Snapshot(); var now = (string)s["phase"]; bool moving = now is "downloading" or "verifying" or "applying";
        if (!moving) poll.Stop(); // 화면이 먼저 단계를 봤어도(Handle) 여기서 멈춘다
        if (now == phase) { if (!moving) App.IdleSoon(); return; }
        var was = phase; phase = now; if (moving) return;
        App.IdleSoon();
        if (was == "idle" || App.Find("launcher") != null || App.Find("editor") is { Tab: "settings" }) return;
        if (now == "ready") Toast.Say($"{s["staged"]} 업데이트 준비됨"); else if (now == "error") Toast.Say("업데이트 실패 · " + s["error"]);
    }

    /// <summary>화면 요청 하나를 하고 지금 상태를 돌려준다</summary>
    public static async Task<JsonNode> Handle(string act, bool? auto, string proxy, IWin32Window owner)
    {
        if (up == null) Renew();
        try
        {
            switch (act)
            {
                case null: case "": case "state": break;
                case "check": _ = up.Check(proxy); break;
                case "download": up.Download(); break;
                case "cancel": up.Cancel(); break;
                case "later": up.Later(); laterAt = DateTime.Now; break;
                case "ack": up.Ack(); break;
                case "settings": up.Configure(auto, proxy); break;
                case "file":
                    {
                        var zip = Program.TestUpdate ? Environment.GetEnvironmentVariable("CAPSTUDIO_UPDATE_ZIP") : Dialogs.OpenFile(owner, "CapStudio 업데이트 파일|capstudio-*.zip|zip 파일|*.zip");
                        if (!string.IsNullOrEmpty(zip)) up.FromFile(zip);
                        break;
                    }
                case "apply": { var u = up; await Task.Run(u.Apply); break; } // 다시 검사하고 도우미를 복사하는 동안 화면이 멈추지 않게
                default: throw new BridgeError("알 수 없는 업데이트 요청: " + act);
            }
        }
        catch (UpdateError e) { throw new BridgeError(e.Message); }
        var s = up.Snapshot(); phase = (string)s["phase"];
        if (phase is "downloading" or "verifying" or "applying") poll?.Start();
        return s;
    }

    // ---- 0.1.0(업데이트 폴더 방식)에서 넘어온 첫 실행: 그때의 결과 파일과 임시 폴더 ----
    public static string OldResultFile => Path.Combine(Store.DataDir, "update-result.txt");
    public static void CleanOld()
    {
        try { foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "capstudio-update-*")) { try { if (DateTime.Now - Directory.GetLastWriteTime(d) > TimeSpan.FromMinutes(10)) Directory.Delete(d, true); } catch { } } } catch { }
    }
}
