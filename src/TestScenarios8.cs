using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 8(2026-12-23 Head 항목 736): 앱 설정·오디오 합성이 새 창 없이 편집기 창 안에서 바뀌고, 다녀와도 편집하던 내용이 그대로인지
static partial class TestRunner
{
    // 편집 상태 한 벌: 씬 목록·씬별 설정·지금 편집 값·재생 위치·고른 탭·실행 취소 가능 여부·자르기 상자·미리보기 크기
    const string EditState = """
        JSON.stringify({ scenes: scenes.map(s => [s.file.name, s.title, s.settings]), active: activeScene, now: captureProject(+$('start').value, +$('end').value), t: Math.round(v.currentTime * 100) / 100, pane: csLayout.pane(),
          undo: !$('undoEdit').disabled, redo: !$('redoEdit').disabled, name: $('projectName').value, crop: capStudioExt.cropState(), src: v.currentSrc, thumbs: document.querySelectorAll('.thumb').length, out: $('gifOutputName').value, fit: csLayout.state().fit })
        """;
    static Task<JsonNode> Ed(EditorForm f, string js) => JsIn(f, null, js);
    static Task<bool> NavClick(EditorForm f, string tab) { Scope.Remove(f); return RealClick(f, $".side .nav[data-tab={tab}]"); }
    /// <summary>안쪽 화면이 실제로 크게 보이고 편집 화면은 가려졌는지</summary>
    static async Task<bool> Shown(EditorForm f, string view)
    {
        for (int i = 0; i < 200; i++)
        {
            var ok = B(await Ed(f, $"(() => {{ try {{ const b = document.getElementById('{(view == "mux" ? "csMux" : "csSettings")}'), r = b.getBoundingClientRect(), w = b.firstChild.contentWindow; return b.classList.contains('active') && r.width > 600 && r.height > 500 && !!w.csPage && w.document.readyState === 'complete' && getComputedStyle(document.getElementById('editor')).display === 'none'; }} catch (e) {{ return false; }} }})()"));
            if (ok && f.Tab == view) return true; await Wait(40);
        }
        return false;
    }
    static async Task KeyIn(EditorForm f, string key, string code, int vk, int mods)
    {
        foreach (var t in new[] { "rawKeyDown", "keyUp" }) await Cdp(f, "Input.dispatchKeyEvent", new JsonObject { ["type"] = t, ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = mods });
        await Wait(150);
    }
    static async Task ClickIn(EditorForm f, string view, string sel)
    {
        var r = await JsIn(f, view, $"(() => {{ const e = document.querySelector({Q(sel)}); e.scrollIntoView({{ block: 'center' }}); const b = e.getBoundingClientRect(), o = frameElement.getBoundingClientRect(); return [o.left + b.left + b.width / 2, o.top + b.top + b.height / 2]; }})()");
        foreach (var t in new[] { "mousePressed", "mouseReleased" }) await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = t, ["x"] = r[0].GetValue<double>(), ["y"] = r[1].GetValue<double>(), ["button"] = "left", ["clickCount"] = 1 });
        await Wait(250);
    }

    static async Task InlineViews()
    {
        UseTestFolders();
        int forms() => Application.OpenForms.OfType<EditorForm>().Count();
        var f = await OpenReady("editor"); await Ed(f, More); int most = 0;
        var watch = new System.Windows.Forms.Timer { Interval = 15 }; watch.Tick += (s, e) => most = Math.Max(most, forms()); watch.Start();
        Check("처음 열면 영상 편집 화면, 안쪽 화면은 아직 안 만듦", f.Tab == "editor" && Dn(await Ed(f, "document.querySelectorAll('iframe').length")) == 0 && f.Text == EditorForm.TitleOf("editor"), $"{f.Tab} {f.Text}");
        var nav = Sn(await Ed(f, "[...document.querySelectorAll('.side .nav')].map(b => b.textContent.trim()).join(',')"));
        Check("왼쪽 메뉴 이름·차례 그대로", nav == "영상 편집,프로젝트,히스토리,편집기 설정,캡처·녹화,오디오 합성,앱 설정", nav);

        // ---- 편집 상태 만들기: 씬 2개 · 구간 · 색 보정 · 회전 · 배속 · 글자 · 재생 위치 · 고른 탭 · 실행 취소 기록 ----
        var clip = await MakeClip("inline.mp4", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=8", "-f", "lavfi", "-i", "sine=f=500:d=8");
        await LoadSample(f, clip);
        await Ed(f, "(async () => { duplicateScene(0); await WT(300); selectScene(1); await __until(() => activeScene === 1 && v.readyState >= 2, 8000); await WT(300); S('start', '1.5'); S('end', '6'); S('brightness', '130'); S('overlayText', '편집 중 글자'); K('rotate'); await WT(100); S('speed', '1.5'); $('projectName').value = '하던 일'; $('gifOutputName').value = '이름'; csLayout.select('text'); v.currentTime = 3.2; await __until(() => Math.abs(v.currentTime - 3.2) < .05 && !v.seeking, 5000); await WT(3600); })()");
        var before = Sn(await Ed(f, EditState)); Note("editState", before.Length > 900 ? before[..900] : before);
        var editShot = File.ReadAllBytes(await Shot(f, "inline-editor-before"));
        Check("시험 조건: 편집 상태가 실제로 채워짐", before.Contains("편집 중 글자") && before.Contains("\"undo\":true") && before.Contains("\"active\":1") && before.Contains("\"t\":3.2"), before.Length);
        async Task Same(string when)
        {
            await Until(() => f.Tab == "editor", 5000); await Wait(500); var now = Sn(await Ed(f, EditState)); int d = 0; while (d < now.Length && d < before.Length && now[d] == before[d]) d++;
            Check($"편집 상태 그대로: {when}", now == before, now == before ? $"{now.Length}자 일치" : $"다른 곳 {before[Math.Max(0, d - 40)..Math.Min(before.Length, d + 60)]} → {now[Math.Max(0, d - 40)..Math.Min(now.Length, d + 60)]}");
        }

        // ---- 메뉴를 실제 마우스로 누름: 앱 설정 → 오디오 합성 → 영상 편집 ----
        int opened = Calls("openWindow");
        await NavClick(f, "csSettings"); bool s1 = await Shown(f, "settings"); await Wait(700); await Shot(f, "inline-settings");
        Check("앱 설정: 같은 창 안에서 바뀜(새 창 0)", s1 && forms() == 1 && Calls("openWindow") == opened && f.Text == "CapStudio · 앱 설정" && Sn(await Ed(f, "document.querySelector('.side .nav.active').textContent.trim()")) == "앱 설정", $"{s1} 창 {forms()} {f.Text}");
        var sec = Sn(await JsIn(f, "settings", "[...document.querySelectorAll('.sec h2')].map(h => h.textContent).join(',') + '|' + document.querySelectorAll('#readyRows tr').length + '|' + document.querySelectorAll('#hkRows .row').length + '|' + document.querySelectorAll('#folderRows .row').length + '|' + ['updCheck', 'updAuto', 'updProxy', 'updFile', 'autoStart', 'dataOpen', 'ffPick', 'recheck'].every(i => !!document.getElementById(i))"));
        Check("앱 설정: 구역 6개·준비 상태 4줄·단축키 6줄·폴더 3줄·업데이트 줄 전부 있음", sec == "준비 상태,단축키,캡처·녹화,저장 폴더,FFmpeg,프로그램|4|6|3|true", sec);
        await NavClick(f, "csMux"); bool m1 = await Shown(f, "mux"); await Wait(300); await Shot(f, "inline-mux");
        Check("오디오 합성: 같은 창 안에서 바뀜(새 창 0)", m1 && forms() == 1 && f.Text == "CapStudio · 오디오 합성", $"{m1} 창 {forms()} {f.Text}");
        await NavClick(f, "editor"); await Same("앱 설정과 오디오 합성을 다녀옴");
        await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = 1, ["y"] = 1 }); await Wait(400);
        var px = PixelDiff(editShot, File.ReadAllBytes(await Shot(f, "inline-editor-after")));
        Check("돌아온 편집 화면 그림이 떠나기 전과 같음(다른 픽셀 0.5% 이하)", px <= 0.5, $"{px:0.000}%");

        // ---- 실제 키 입력: 단축키 칸이 안쪽 화면에서 키를 받고, 입력 대기 중에 떠나면 전역 단축키가 돌아옴 ----
        await NavClick(f, "csSettings"); await Shown(f, "settings"); await Wait(500);
        await ClickIn(f, "settings", "#hkRows .row:nth-child(5) .hk"); bool held = App.Tray.HotkeysSuspended;
        await KeyIn(f, "&", "Digit7", 0x37, 2 | 8); bool hk = await Until(() => Store.S.Hotkey("full") == "Ctrl+Shift+7", 3000);
        Check("앱 설정 단축키: 실제 키 입력으로 저장", held && hk && !App.Tray.HotkeysSuspended, $"멈춤 {held} 저장 {Store.S.Hotkey("full")}");
        await ClickIn(f, "settings", "#hkRows .row:nth-child(6) .hk"); bool held2 = App.Tray.HotkeysSuspended; await NavClick(f, "csMux"); bool back = await Until(() => !App.Tray.HotkeysSuspended, 3000);
        Check("단축키 입력 대기 중에 다른 화면으로 가면 전역 단축키가 돌아옴", held2 && back, $"{held2} {back}");
        await Ed(f, "document.querySelector('.side .nav.active').focus()"); await KeyIn(f, "z", "KeyZ", 0x5A, 2); await KeyIn(f, "s", "KeyS", 0x53, 2);
        Check("앱 설정·오디오 합성이 보일 때 Ctrl+S가 화면을 안 바꿈", f.Tab == "mux", f.Tab);
        await NavClick(f, "editor"); await Same("단축키 입력·Ctrl+Z·Ctrl+S 뒤");

        // ---- 오디오 합성: 합성하는 동안 편집 화면으로 갔다 와도 이어지고 고른 파일·기록이 남음 ----
        var tone = await MakeClip("inline-tone.mp4", "-f", "lavfi", "-i", "color=gray:s=320x180:r=30:d=8", "-f", "lavfi", "-i", "sine=f=900:d=8"); var muxOut = Path.Combine(Store.VideoFolder(), "inline-mux.mp4");
        foreach (var a in new[] { clip, tone, muxOut }) Dialogs.TestAnswers.Enqueue(a);
        await NavClick(f, "csMux"); await Shown(f, "mux"); await JsIn(f, "mux", Prep);
        await JsIn(f, "mux", "(async () => { const S = csPage.state; for (const [b, ok] of [['videoBtn', () => S().video], ['audioBtn', () => S().audio && S().audio.peaks], ['saveBtn', () => S().out]]) { document.getElementById(b).click(); await __until(ok, 8000); } document.getElementById('run').click(); })()");
        await NavClick(f, "editor"); await Same("합성 중에 돌아옴"); await NavClick(f, "csMux"); await Shown(f, "mux");
        var mx = await JsIn(f, "mux", "(async () => { const log = document.getElementById('log'); await __until(() => /완료: |실패: |오류: /.test(log.textContent) && !csPage.state().running, 60000); const s = csPage.state(); return { ok: /완료: /.test(log.textContent), video: s.video.path, out: s.result, show: document.getElementById('doneFold').classList.contains('on'), lines: log.textContent.length }; })()");
        Check("오디오 합성: 화면을 오가도 끝까지 되고 고른 파일·작업 기록이 남음", B(mx["ok"]) && File.Exists(muxOut) && PathGuard.Same(Sn(mx["video"]), clip) && PathGuard.Same(Sn(mx["out"]), muxOut) && B(mx["show"]) && Dn(mx["lines"]) >= 300, mx);

        // ---- 프로그램 쪽에서 열기(트레이·실행 창): 열려 있으면 그 창의 화면만 바꿈 ----
        App.Tray.Icon.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().First(x => x.Text == "앱 설정").PerformClick(); bool t1 = await Shown(f, "settings");
        bool Gone() => App.Tray.Launcher is null or { IsDisposed: true };
        var la = await OpenReady("launcher"); await Js(la, "document.querySelector('#openEditor').click()"); bool t2 = await Until(() => f.Tab == "editor", 5000); bool laGone = await Until(Gone, 3000);
        la = await OpenReady("launcher"); await Js(la, "document.querySelector('#openSettings').click()"); bool t3 = await Shown(f, "settings"); await Until(Gone, 3000);
        Check("트레이 '앱 설정'·실행 창 '앱 설정'·'편집기 열기'가 열려 있는 창의 화면을 바꿈", t1 && t2 && t3 && laGone && forms() == 1 && ReferenceEquals(App.Find("editor"), f), $"{t1} {t2} {t3} 창 {forms()}");
        await NavClick(f, "projects"); await Until(() => f.Tab == "projects", 3000); App.OpenWindow("editor", null); await Wait(300); Check("프로젝트를 보고 있을 때 '편집기 열기'는 보던 화면을 안 바꿈", f.Tab == "projects", f.Tab);
        await NavClick(f, "editor"); await Same("트레이·실행 창으로 오감");

        // ---- X로 닫기 전에 묻는 때: 지금 화면에 안 보이는 작업이 있을 때 ----
        await Until(() => f.Work == EditorForm.EditWork + " · " + EditorForm.MuxWork, 3000); var w0 = f.Work; var c1 = f.CloseAsk(); await NavClick(f, "csSettings"); await Shown(f, "settings"); var c2 = f.CloseAsk();
        await JsIn(f, "mux", "csPage.clear()"); await Until(() => f.Work == EditorForm.EditWork, 3000); var c3 = f.CloseAsk();
        await NavClick(f, "csMux"); await Shown(f, "mux"); var c4 = f.CloseAsk(); await NavClick(f, "editor"); await Until(() => f.Tab == "editor", 3000); var c5 = f.CloseAsk();
        Check("X로 닫기: 안 보이는 작업(앱 설정·합성 화면에서 편집 중인 영상, 편집 화면에서 합성 작업)이 있으면 묻고, 보이는 작업뿐이면 전처럼 안 물음",
            c1 != null && c1.Contains(EditorForm.MuxWork) && c2 != null && c2.Contains(EditorForm.EditWork) && c3 != null && c3.Contains(EditorForm.EditWork) && c4 != null && c5 == null, $"{w0} | {c1 != null} {c2 != null} {c3 != null} {c4 != null} {c5 == null}");
        string asked = null; await NavClick(f, "csSettings"); await Shown(f, "settings"); EditorForm.TestAsk = t => { asked = t; return false; }; f.Close(); await Wait(400); EditorForm.TestAsk = null;
        Check("앱 설정에서 X → [아니요]: 창과 편집 내용이 남음", asked == c3 && !f.IsDisposed && ReferenceEquals(App.Find("editor"), f), asked); await NavClick(f, "editor"); await Same("닫기를 취소한 뒤");

        // ---- 안쪽 화면에 초점이 있을 때 프로그램 쪽에서 편집 화면으로 → 단축키가 바로 들음 ----
        await NavClick(f, "csSettings"); await Shown(f, "settings"); await ClickIn(f, "settings", "#updProxy"); bool inFrame = Sn(await Ed(f, "document.activeElement.tagName")) == "IFRAME";
        App.OpenWindow("editor", null); await Until(() => f.Tab == "editor", 3000); await Wait(200); await KeyIn(f, " ", "Space", 0x20, 0); bool plays = B(await Ed(f, "__until(() => !v.paused, 3000)")); await Ed(f, "(async () => { v.pause(); v.currentTime = 3.2; await __until(() => Math.abs(v.currentTime - 3.2) < .05 && !v.seeking, 5000); })()");
        Check("앱 설정 입력 칸에 초점이 있다가 편집 화면으로 돌아와도 Space 재생이 바로 됨", inFrame && plays, $"{inFrame} {plays}"); await Same("초점 옮김 뒤");

        // ---- 프로젝트 백업을 가져오는 동안도 끄면 잃는 작업 ----
        await Ed(f, "void $('projectBackupFile').onchange({ target: { value: '', files: [{ text: () => new Promise(r => setTimeout(() => r('{}'), 900)) }] } })"); bool imp = await Until(() => f.Work != null && f.Work.Contains("프로젝트 가져오는 중"), 800); bool impEnd = await Until(() => f.Work == EditorForm.EditWork, 3000);
        Check("프로젝트 백업을 가져오는 동안 작업 있음으로 알리고 끝나면 사라짐", imp && impEnd, $"{imp} {impEnd} {f.Work}");

        // ---- 앱 설정에서 바꾼 것이 편집기에 바로 보임 ----
        var gifTo = Path.Combine(Store.DataDir, "gif-new"); Directory.CreateDirectory(gifTo); Dialogs.TestAnswers.Enqueue(gifTo);
        await NavClick(f, "csSettings"); await Shown(f, "settings"); await JsIn(f, "settings", "document.querySelectorAll('#folderRows .row')[1].querySelector('[data-act=pick]').click()"); await Until(() => PathGuard.Same(Store.Folders()["gif"], gifTo), 5000); await Wait(300);
        await NavClick(f, "editor"); await Wait(400); var gifSeen = Sn(await Ed(f, "$('gifExportFolder').value")); Check("앱 설정에서 바꾼 GIF 폴더가 편집기 설정에 바로 보임", PathGuard.Same(gifSeen, gifTo), gifSeen);
        Store.SetFolder("gif", Path.Combine(Store.DataDir, "gif-other")); await NavClick(f, "csSettings"); await Shown(f, "settings");
        bool fresh = B(await JsIn(f, "settings", "(async () => { for (let i = 0; i < 40; i++) { if (/gif-other/.test(document.querySelector('#folderRows').textContent)) return true; await new Promise(r => setTimeout(r, 100)); } return false; })()"));
        Check("앱 설정을 다시 보면 값을 새로 읽음", fresh, fresh); UseTestFolders();

        // ---- 재생 중 이동 → 멈춤 · 내보내는 중 이동 → 끝까지 저장 ----
        await NavClick(f, "editor"); await Ed(f, "v.play()"); await Wait(500); await NavClick(f, "csSettings"); await Shown(f, "settings"); double p1 = Dn(await Ed(f, "v.currentTime")); await Wait(500); var p2 = await Ed(f, "({ t: v.currentTime, paused: v.paused })");
        Check("재생 중에 다른 화면으로 가면 멈추고 위치를 지킴", B(p2["paused"]) && Math.Abs(Dn(p2["t"]) - p1) < .01 && p1 > 3.2, $"{p1:F2} {p2.ToJsonString()}");
        await NavClick(f, "editor"); var had = Files(Store.VideoFolder()); int al = (int)Dn(await Ed(f, "__alerts.length")); await Ed(f, "(async () => { K('exportMp4'); await __until(() => busy, 6000); })()"); await Wait(300);
        // 내보내는 동안 왼쪽 메뉴는 원본이 전부 막는다(프로젝트·히스토리와 같음). 트레이로 열면 화면은 바뀌고 내보내기는 계속된다
        await NavClick(f, "csSettings"); await Wait(200); bool kept = f.Tab == "editor"; App.OpenWindow("settings", null); bool during = await Shown(f, "settings") && B(await Ed(f, "busy")); await Shot(f, "inline-export-settings");
        await NavClick(f, "editor"); bool home = await Until(() => f.Tab == "editor", 3000) && B(await Ed(f, "busy && document.getElementById('editor').classList.contains('active')")); await NavClick(f, "projects"); await Wait(200); home &= f.Tab == "editor"; bool done = B(await Ed(f, "__until(() => !busy, 90000)")); await Wait(300);
        var made = Added(had, Store.VideoFolder()); double secs = made == null ? 0 : await Recorder.DurationOf(made);
        Check("MP4 내보내는 중: 메뉴는 막힘, 트레이로 앱 설정을 봤다가 [영상 편집]으로 돌아올 수 있고 끝까지 저장(4.5초 구간, 1.5배속 = 3초)", kept && during && home && done && made != null && Math.Abs(secs - 3) < .5 && Dn(await Ed(f, "__alerts.length")) == al, $"막힘 {kept} 중 {during} 돌아옴 {home} 끝 {done} {secs:F2}초 {made}");
        var muxLog = Sn(await JsIn(f, "mux", "document.getElementById('log').textContent")); Check("편집기 MP4 저장 진행 줄이 오디오 합성 기록에 안 섞임", muxLog.Contains("inline-mux.mp4") && !muxLog.Contains("capstudio-auto-mp4"), muxLog.Length);

        // ---- 앱 설정을 보는 중에 녹화가 끝나면 편집 화면으로 돌아와 새 씬이 들어옴 ----
        var rec = Path.Combine(Store.WorkDir, "rec-inline.mp4"); File.Copy(clip, rec, true); Store.S.afterRecord = "editor"; App.AfterRecord("mp4", rec, false, new Size(640, 360));
        bool rv = B(await Ed(f, "__until(() => file && /^녹화_/.test(file.name) && document.getElementById('editor').classList.contains('active'), 15000)")); await Wait(300);
        Check("앱 설정을 보는 중 녹화가 끝나면 편집 화면에 새 씬으로 들어옴(창 1개)", rv && forms() == 1 && f.Tab == "editor" && Dn(await Ed(f, "scenes.length")) == 3 && f.Work == "편집 중인 영상 있음", $"{rv} 창 {forms()} {f.Tab} {f.Work}");

        // ---- 빠르게 여러 번 바꾸기 · 바깥 주소 이동 막기 · 좁은 창 ----
        for (int i = 0; i < 12; i++) await Ed(f, $"document.querySelector('.side .nav[data-tab={new[] { "csSettings", "csMux", "editor", "projects" }[i % 4]}]').click()");
        await NavClick(f, "csMux"); await Shown(f, "mux");
        Check("빠르게 12번 바꿔도 안쪽 화면은 하나씩, 보이는 화면도 하나", Dn(await Ed(f, "document.querySelectorAll('iframe').length")) == 2 && Dn(await Ed(f, "document.querySelectorAll('.section.active').length")) == 1 && Dn(await Ed(f, "document.querySelectorAll('.nav.active').length")) == 1);
        await Ed(f, "document.querySelector('#csMux iframe').contentWindow.location.href = 'https://example.invalid/'"); await Wait(500);
        Check("안쪽 화면도 우리 주소 밖으로 이동 못 함(파일을 끌어다 놓은 때와 같은 길)", B(await JsIn(f, "mux", "!!window.csPage && !!document.getElementById('run')")));
        f.Size = f.MinimumSize; await Wait(500);
        foreach (var (tab, view) in new[] { ("csMux", "mux"), ("csSettings", "settings") })
        {
            await NavClick(f, tab); await Shown(f, view); await Wait(400); await Shot(f, "inline-narrow-" + view);
            var o = await JsIn(f, view, "({ w: innerWidth, over: document.documentElement.scrollWidth - innerWidth, cut: [...document.querySelectorAll('button,input,select')].filter(e => e.getClientRects().length && e.getBoundingClientRect().right > innerWidth + 1).length })");
            Check($"좁은 창(최소 크기) {view}: 가로 넘침·잘린 단추 0", Dn(o["over"]) <= 0 && Dn(o["cut"]) == 0, o);
        }
        watch.Stop(); Check("시험 내내 통합 창은 하나(실행 창을 잠깐 연 것 말고 새 창 0)", most <= 2 && forms() == 1, $"최대 {most}"); f.Close(); await Until(() => App.Find("editor") == null, 5000);

        // ---- 닫혀 있을 때 바로 앱 설정·오디오 합성으로 열기: 편집 화면이 먼저 보이지 않음 ----
        const string Sampler = """
            window.__iv = { frames: 0, wrong: 0 };
            if (window.parent === window) (function tick() { const b = document.body, e = document.getElementById('editor'); if (b && e) { __iv.frames++; if (getComputedStyle(b).opacity !== '0' && getComputedStyle(e).display !== 'none') __iv.wrong++; } requestAnimationFrame(tick); })();
            """;
        foreach (var name in new[] { "settings", "mux", "settings", "mux" })
        {
            var g = App.OpenWindow(name, null); EditorForm.TestSlowed = 0; EditorForm.TestSlowFile = "editor-layout.js";
            g.View.CoreWebView2InitializationCompleted += (s, e) => { if (e.IsSuccess) _ = g.View.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(Sampler); };
            bool up = await Until(() => g.Ready, 30000) && await Shown(g, name); await Wait(400); EditorForm.TestSlowFile = null; var r = await Ed(g, "window.__iv");
            Check($"닫힌 상태에서 바로 {name}: 편집 화면이 보인 프레임 0", up && Dn(r["frames"]) >= 5 && Dn(r["wrong"]) == 0 && EditorForm.TestSlowed == 1 && g.Text == EditorForm.TitleOf(name) && forms() == 1 && g.CloseAsk() == null, $"{up} {r.ToJsonString()} {g.Text}");
            g.Close(); await Until(() => App.Find("editor") == null, 5000); await Wait(700);
        }
        // 첫 실행에서 편집 화면까지 봤으면 닫아도 실행 창을 안 띄움
        var fr = App.OpenFirstRun(); await Until(() => fr.Ready, 15000); bool frShown = await Shown(fr, "settings"); await Wait(400); /* 첫 프레임 전의 입력은 브라우저가 버린다 */ await NavClick(fr, "editor"); bool frLeft = await Until(() => fr.LeftSettings, 3000); await Shot(fr, "inline-first"); fr.Close(); await Wait(800);
        Check("첫 실행: 편집 화면으로 옮겨 쓴 뒤 닫으면 실행 창을 안 띄움", frLeft && Gone(), $"{frShown} {frLeft} {fr.Tab} {Gone()}");
    }

    /// <summary>두 화면 그림에서 눈에 띄게 다른 픽셀 비율(%)</summary>
    static double PixelDiff(byte[] a, byte[] b)
    {
        using var x = new Bitmap(new MemoryStream(a)); using var y = new Bitmap(new MemoryStream(b)); if (x.Size != y.Size) return 100; int n = 0, tot = 0;
        for (int j = 0; j < x.Height; j += 2) for (int i = 0; i < x.Width; i += 2) { tot++; var p = x.GetPixel(i, j); var q = y.GetPixel(i, j); if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 30) n++; }
        return n * 100.0 / tot;
    }
}
