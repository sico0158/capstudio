using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 1: 편집기(원본 기능 무회귀 · 새 기능)
static partial class TestRunner
{
    static bool B(JsonNode n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static double Dn(JsonNode n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : double.NaN;
    static string Sn(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString();
    static int Calls(string m) { lock (Bridge.Calls) return Bridge.Calls.GetValueOrDefault(m); }

    /// <summary>원본 GIF Studio 기능 무회귀: 브리지 16개 메서드 + 기능 7종(영상 열기 · 트림 · 다중 씬 분할·페이드 · 텍스트 · JS GIF · MP4 오디오 합성 · IndexedDB 프로젝트·히스토리)</summary>
    static async Task Regress()
    {
        var sample = Sample;
        Check("시험 영상 있음(소리 포함)", File.Exists(sample) && await FfmpegService.HasAudio(sample), sample);
        string gifDir = Path.Combine(Store.DataDir, "out", "gif"), videoDir = Path.Combine(Store.DataDir, "out", "video");
        Directory.CreateDirectory(gifDir); Directory.CreateDirectory(videoDir);
        var f = await OpenReady("editor");

        // ---- 브리지 16개 ----
        const string names = "probe,getExportFolders,pickExportFolder,clearExportFolder,saveExportFile,sourcePath,prepareRestoredSource,saveMp4WithAudio,saveAllMp4WithAudio,pickVideo,pickAudio,chooseOutput,mux,showOutput,openExportFile,onProgress";
        var missing = Sn(await Js(f, $"'{names}'.split(',').filter(n => typeof window.gifStudioDesktop[n] !== 'function').join(',')"));
        var count = Dn(await Js(f, "Object.keys(window.gifStudioDesktop).length"));
        Check("브리지 메서드 16개 모두 있음", missing == "" && count == 16, $"개수 {count}, 없는 것 [{missing}]");

        var probe = await Js(f, "window.gifStudioDesktop.probe()");
        Check("probe: FFmpeg 연결", B(probe["ok"]) && Sn(probe["detail"]).Contains("ffmpeg version"), Sn(probe["location"]));

        var f0 = await Js(f, "window.gifStudioDesktop.getExportFolders()");
        Check("getExportFolders: 처음엔 비어 있음", Sn(f0["gif"]) == "" && Sn(f0["video"]) == "", f0);
        Dialogs.TestAnswers.Enqueue(gifDir);
        var f1 = await Js(f, "window.gifStudioDesktop.pickExportFolder('gif')");
        Dialogs.TestAnswers.Enqueue(videoDir);
        var f2 = await Js(f, "window.gifStudioDesktop.pickExportFolder('video')");
        Check("pickExportFolder: GIF·영상 폴더 저장", Sn(f1["gif"]) == gifDir && Sn(f2["video"]) == videoDir, f2);
        var f3 = await Js(f, "window.gifStudioDesktop.clearExportFolder('video')");
        Check("clearExportFolder: 영상 폴더 해제", Sn(f3["video"]) == "" && Sn(f3["gif"]) == gifDir, f3);
        Dialogs.TestAnswers.Enqueue(videoDir); await Js(f, "window.gifStudioDesktop.pickExportFolder('video')");
        var bad = Sn(await Js(f, "window.gifStudioDesktop.pickExportFolder('nope').then(() => 'ok', e => e.message)"));
        Check("pickExportFolder: 잘못된 종류 거절", bad.Contains("잘못된"), bad);

        // ---- 1) 영상 열기 ----
        bool loaded = await LoadSample(f);
        var info = await Js(f, "({ w: v.videoWidth, h: v.videoHeight, d: v.duration, scenes: scenes.length, path: window.gifStudioDesktop.sourcePath(file), name: file.name, info: $('fileInfo').textContent, convert: !$('convert').disabled })");
        Check("기능1 영상 열기", loaded && Dn(info["w"]) == 1920 && Dn(info["h"]) == 1080 && Math.Abs(Dn(info["d"]) - 10) < 0.2 && Dn(info["scenes"]) == 1 && B(info["convert"]), info);
        Check("sourcePath: 고른 파일의 실제 경로", PathGuard.Same(Sn(info["path"]), sample), Sn(info["path"]));

        // ---- 2) 트림 ----
        var trim = await Js(f, """
            (async () => { const set = (id, val) => { $(id).value = val; $(id).dispatchEvent(new Event('input', { bubbles: true })); };
              set('start', '1'); set('end', '3'); const a = $('durationInfo').textContent;
              v.currentTime = 1.5; await new Promise(r => v.addEventListener('seeked', r, { once: true })); $('setStart').click(); const b = $('start').value; set('start', '1');
              $('rangeEnd').value = '500'; $('rangeEnd').dispatchEvent(new Event('input', { bubbles: true })); const c = $('end').value; set('end', '3');
              return { a, b, c, track: $('rangeTrack').style.left + '/' + $('rangeTrack').style.right }; })()
            """);
        Check("기능2 트림(시작·끝 입력, 현재 위치→시작, 구간 손잡이)", Sn(trim["a"]).Contains("2.0초") && Sn(trim["b"]) == "1.50" && Sn(trim["c"]) == "5.00" && Sn(trim["track"]) == "10%/70%", trim);

        // ---- 4) 텍스트 ----
        var text = await Js(f, """
            (() => { const vals = { overlayText: '시험 글자', textSize: '40', textColor: '#ff0000', textX: '30', textY: '40', textStart: '1', textEnd: '3', outlineColor: '#00ff00', outlineWidth: '20', textFont: 'malgun', textBackground: 'box', backgroundColor: '#0000ff', backgroundOpacity: '80' };
              for (const k in vals) { const e = $(k); e.value = vals[k]; e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true })); }
              const cfg = getAllTextConfigs()[0];
              const px = t => { const c = document.createElement('canvas'); c.width = 480; c.height = 270; const x = c.getContext('2d'); drawOverlay(x, 480, 270, t, getAllTextConfigs()); const d = x.getImageData(0, 0, 480, 270).data; let n = 0, blue = 0, red = 0; for (let i = 0; i < d.length; i += 4) if (d[i + 3]) { n++; if (d[i + 2] > 150 && d[i] < 80) blue++; if (d[i] > 200 && d[i + 1] < 80 && d[i + 2] < 80) red++; } return { n, blue, red }; };
              $('addLayer').click(); const layers = getAllTextConfigs().length; $('deleteLayer').click();
              return { cfg, inside: px(2), outside: px(5), fonts: $('textFont').options.length, ids: textIds.length, layers, after: getAllTextConfigs().length }; })()
            """);
        var cfg = text["cfg"];
        bool cfgOk = Sn(cfg["text"]) == "시험 글자" && Dn(cfg["size"]) == 40 && Sn(cfg["color"]) == "#ff0000" && Sn(cfg["outlineColor"]) == "#00ff00" && Dn(cfg["outlineWidth"]) == 20 && Sn(cfg["font"]) == "malgun"
            && Sn(cfg["background"]) == "box" && Sn(cfg["backgroundColor"]) == "#0000ff" && Dn(cfg["backgroundOpacity"]) == 80 && Math.Abs(Dn(cfg["x"]) - 0.3) < 1e-6 && Math.Abs(Dn(cfg["y"]) - 0.4) < 1e-6 && Dn(cfg["start"]) == 1 && Dn(cfg["end"]) == 3;
        Check("기능4 텍스트 설정 12종+표시 글자 반영", cfgOk && Dn(text["ids"]) == 13 && Dn(text["fonts"]) == 19, cfg);
        Check("기능4 텍스트 그리기(표시 시간 안에서만, 글자색·배경 박스 반영)", Dn(text["inside"]["n"]) > 500 && Dn(text["inside"]["blue"]) > 100 && Dn(text["inside"]["red"]) > 20 && Dn(text["outside"]["n"]) == 0, text["inside"]);
        Check("기능4 텍스트 레이어 추가·삭제", Dn(text["layers"]) == 2 && Dn(text["after"]) == 1, $"{text["layers"]}→{text["after"]}");

        // ---- 5) JS GIF 변환 (원본 인코더) ----
        var gif = await Js(f, """
            (async () => { $('csGifEngine').value = 'js'; $('csGifEngine').dispatchEvent(new Event('change'));
              for (const [id, val] of [['width', '320'], ['fps', '10']]) { $(id).value = val; $(id).dispatchEvent(new Event('change', { bubbles: true })); }
              $('convert').click(); const done = await __cycle(180000);
              return { done, status: $('status').textContent, msg: $('message').textContent, hist: history.length, db: (await dbReadAll()).length, out: capStudioExt.state().lastOutput, useFf: capStudioExt.state().useFfmpeg, doneRow: getComputedStyle($('csDoneRow')).display }; })()
            """);
        var gifOut = Sn(gif["out"]); var gi = gifOut != null && File.Exists(gifOut) ? GifInfo(gifOut) : (0, 0, 0);
        Check("기능5 JS GIF 변환(원본 인코더) + saveExportFile", B(gif["done"]) && Sn(gif["status"]).StartsWith("완료") && !B(gif["useFf"]) && gi == (320, 180, 20) && PathGuard.Inside(gifDir, gifOut), $"{gif["status"]} · {gifOut} · {gi}");
        Check("기능7 히스토리 기록(IndexedDB)", Dn(gif["hist"]) == 1 && Dn(gif["db"]) == 1, $"화면 {gif["hist"]}건, DB {gif["db"]}건");
        Check("변환 완료 창에 파일 복사·폴더 열기", Sn(gif["doneRow"]) == "flex", Sn(gif["doneRow"]));

        // ---- 3) 다중 씬: 분할 · 복제 · 순서 · 삭제 · 선택 ----
        var split = await Js(f, """
            (async () => { v.currentTime = 2; await new Promise(r => v.addEventListener('seeked', r, { once: true })); $('splitScene').click();
              const a = { n: scenes.length, s0: [scenes[0].settings.start, scenes[0].settings.end], s1: [scenes[1].settings.start, scenes[1].settings.end], same: scenes[0].file === scenes[1].file, title: scenes[1].title };
              duplicateScene(1); const dup = scenes.length; moveScene(2, -1); removeScene(2); const rem = scenes.length;
              selectScene(1); await __until(() => activeScene === 1 && v.readyState >= 1 && $('start').value === '2.00', 10000);
              const b = { active: activeScene, start: $('start').value, end: $('end').value, count: $('sceneCount').textContent, cards: document.querySelectorAll('#sceneList .scene-card').length };
              selectScene(0); await __until(() => activeScene === 0 && $('end').value === '2.00', 10000);
              return { a, dup, rem, b }; })()
            """);
        var sa = split["a"];
        Check("기능3 씬 분할(같은 원본, 구간 1~2 / 2~3)", Dn(sa["n"]) == 2 && B(sa["same"]) && sa["s0"].ToJsonString() == "[1,2]" && sa["s1"].ToJsonString() == "[2,3]", sa);
        Check("기능3 씬 복제·순서 변경·삭제·선택", Dn(split["dup"]) == 3 && Dn(split["rem"]) == 2 && Dn(split["b"]["active"]) == 1 && Sn(split["b"]["start"]) == "2.00" && Sn(split["b"]["end"]) == "3.00" && Dn(split["b"]["cards"]) == 2, split["b"]);

        // ---- 3) 페이드 + 전체 씬 GIF ----
        var all = await Js(f, """
            (async () => { $('sceneTransition').value = 'fade'; $('sceneTransition').dispatchEvent(new Event('change', { bubbles: true })); $('transitionDuration').value = '0.25'; $('transitionDuration').dispatchEvent(new Event('change', { bubbles: true }));
              $('convertAll').click(); const done = await __cycle(240000);
              return { done, status: $('status').textContent, out: capStudioExt.state().lastOutput, hist: history.length }; })()
            """);
        var allOut = Sn(all["out"]); var ai = allOut != null && File.Exists(allOut) ? GifInfo(allOut) : (0, 0, 0);
        Check("기능3 페이드 전환 + 전체 씬 GIF", B(all["done"]) && Sn(all["status"]).StartsWith("완료") && ai.Item1 == 320 && ai.Item3 >= 18 && allOut != gifOut && Dn(all["hist"]) == 2, $"{all["status"]} · {ai}");

        // ---- 6) MP4 오디오 합성(선택 씬·전체 씬) + WebM ----
        var mp4 = await Js(f, """
            (async () => { $('videoTab').click(); $('videoWidth').value = '480'; $('videoWidth').dispatchEvent(new Event('change', { bubbles: true }));
              const can = !$('exportMp4').disabled, support = $('mp4Support').textContent;
              $('exportMp4').click(); const done = await __cycle(120000);
              return { can, support, done, msg: $('message').textContent, prog: $('webmProgress').textContent, alerts: window.__alerts.slice() }; })()
            """);
        var mp4Out = Newest(videoDir, "*.mp4"); var mp4Streams = mp4Out != null ? await StreamsOf(mp4Out) : "";
        Check("기능6 선택 씬 MP4 + 원본 오디오 합성(saveMp4WithAudio)", B(mp4["done"]) && mp4Out != null && mp4Streams.Contains("Video:") && mp4Streams.Contains("Audio:") && Calls("saveMp4WithAudio") == 1, $"{mp4Out} · {mp4Streams} · {mp4["prog"]} · {mp4["alerts"]}");
        var mp4All = await Js(f, "(async () => { $('exportAllMp4').click(); const done = await __cycle(180000); return { done, prog: $('allWebmProgress').textContent, msg: $('message').textContent, alerts: window.__alerts.slice() }; })()");
        var mp4AllOut = Newest(videoDir, "*.mp4"); var allStreams = mp4AllOut != null ? await StreamsOf(mp4AllOut) : "";
        Check("기능6 전체 씬 MP4 + 오디오 합성(saveAllMp4WithAudio)", B(mp4All["done"]) && mp4AllOut != null && mp4AllOut != mp4Out && allStreams.Contains("Audio:") && Calls("saveAllMp4WithAudio") == 1, $"{mp4AllOut} · {allStreams} · {mp4All["prog"]} · {mp4All["alerts"]}");
        var webm = await Js(f, "(async () => { $('exportWebm').click(); const done = await __cycle(120000); return { done, prog: $('webmProgress').textContent }; })()");
        var webmOut = Newest(videoDir, "*.webm");
        Check("선택 씬 WebM 저장(saveExportFile video)", B(webm["done"]) && webmOut != null && new FileInfo(webmOut).Length > 2000, $"{webmOut} · {webm["prog"]}");
        var vh = await Js(f, "readVideoHistory().length");
        Check("영상 히스토리 기록", Dn(vh) >= 3, vh);

        // ---- prepareRestoredSource ----
        var restored = Sn(await Js(f, "window.gifStudioDesktop.prepareRestoredSource({ name: 'a.mov', bytes: new Uint8Array([1, 2, 3, 4]).buffer })"));
        Check("prepareRestoredSource: 임시 원본 만들기", restored != null && restored.EndsWith("source.mov") && File.Exists(restored) && new FileInfo(restored).Length == 4, restored);

        // ---- 7) 프로젝트 저장(IndexedDB) ----
        var proj = await Js(f, """
            (async () => { $('projectName').value = '무회귀 시험'; $('projectOriginal').checked = false; $('saveProject').click();
              await __until(() => /저장/.test($('projectStatus').textContent), 20000);
              const items = await projectTransaction('readonly', s => s.getAll()); await renderProjects();
              return { n: items.length, status: $('projectStatus').textContent, scenes: items[0] && items[0].sceneData && items[0].sceneData.length, list: $('projectList').textContent.slice(0, 80) }; })()
            """);
        Check("기능7 프로젝트 저장(IndexedDB)", Dn(proj["n"]) == 1 && Dn(proj["scenes"]) == 2 && Sn(proj["list"]).Contains("무회귀 시험"), proj);
        await Shot(f, "editor-regress");

        // ---- 창을 닫았다 다시 열어도 프로젝트·히스토리가 남는가 ----
        f.Close(); await Until(() => EditorForm.Open.Count == 0, 5000); await Wait(1500);
        f = await OpenReady("editor");
        var again = await Js(f, "(async () => { await __until(() => history.length >= 2, 15000); const items = await projectTransaction('readonly', s => s.getAll()); return { hist: history.length, db: (await dbReadAll()).length, projects: items.length, folders: await window.gifStudioDesktop.getExportFolders(), rows: document.querySelectorAll('#historyList .history-item').length }; })()");
        Check("기능7 다시 열어도 히스토리·프로젝트·저장 폴더 유지", Dn(again["hist"]) == 2 && Dn(again["db"]) == 2 && Dn(again["projects"]) == 1 && Dn(again["rows"]) == 2 && Sn(again["folders"]["gif"]) == gifDir, again);

        // ---- 오디오 합성 화면(mux.html): pickVideo · pickAudio · chooseOutput · mux · onProgress · showOutput · openExportFile ----
        var m = await OpenReady("mux");
        var muxOut = Path.Combine(videoDir, "mux-out.mp4");
        Dialogs.TestAnswers.Enqueue(mp4Out); Dialogs.TestAnswers.Enqueue(sample); Dialogs.TestAnswers.Enqueue(muxOut);
        var mux = await Js(m, """
            (async () => { const $ = id => document.getElementById(id), S = csPage.state; await __until(() => /연결/.test($('status').textContent), 15000); const st = $('status').textContent;
              $('videoBtn').click(); await __until(() => S().video, 8000);
              $('audioBtn').click(); await __until(() => S().audio && S().audio.peaks, 8000);
              $('saveBtn').click(); await __until(() => S().out, 5000);
              const ready = !$('run').disabled; $('run').click(); await __until(() => /완료: |실패: |오류: /.test($('log').textContent), 90000);
              const log = $('log').textContent, output = S().result;
              return { st, ready, ok: /완료: /.test(log), lines: log.split('\n').length, tail: log.slice(-160), showHidden: !$('doneFold').classList.contains('on'), show: await window.gifStudioDesktop.showOutput(output), open: await window.gifStudioDesktop.openExportFile(output), none: await window.gifStudioDesktop.showOutput('Z:/없는/파일.mp4') }; })()
            """);
        var muxStreams = File.Exists(muxOut) ? await StreamsOf(muxOut) : "";
        Check("오디오 합성 창: pickVideo·pickAudio·chooseOutput·mux", B(mux["ready"]) && B(mux["ok"]) && muxStreams.Contains("Audio:") && Sn(mux["st"]).StartsWith("FFmpeg 연결됨"), $"{mux["tail"]} · {muxStreams}");
        Check("onProgress: 진행 줄 수신", Dn(mux["lines"]) >= 4, $"{mux["lines"]}줄");
        Check("showOutput·openExportFile", B(mux["show"]) && B(mux["open"]) && !B(mux["none"]) && !B(mux["showHidden"]), mux);
        await Shot(m, "mux");

        var called = new JsonObject();
        foreach (var n in names.Split(',')) if (n != "sourcePath" && n != "onProgress") called[n] = Calls(n);
        Note("bridgeCalls", called);
        Check("프로그램 쪽 14개 메서드 모두 실제로 호출됨", called.All(kv => kv.Value.GetValue<int>() > 0), called);
    }

    /// <summary>새 기능: 영역 자르기 · 중간 구간 삭제 · FFmpeg 2-pass GIF(5MB 프리셋) · 프레임 방식 · 파일 복사 · 녹화 영상 받기</summary>
    static async Task Ext()
    {
        var f = await OpenReady("editor");
        string gifDir = Path.Combine(Store.DataDir, "out", "gif"); Directory.CreateDirectory(gifDir); Store.SetFolder("gif", gifDir);
        Check("FFmpeg 사용 가능 표시", B(await Js(f, "__until(() => capStudioExt.state().ffOk, 8000)")), Sn(await Js(f, "$('csFfState').textContent")));

        // ---- 자르기 좌표 계산(회전·반전) ----
        var map = await Js(f, """
            (() => { const m = capStudioExt.mapCrop; return {
              r0: m({ x: .25, y: .25, w: .5, h: .5 }, 0, false, 1920, 1080), flip: m({ x: .1, y: 0, w: .3, h: 1 }, 0, true, 1920, 1080),
              r90: m({ x: 0, y: 0, w: .5, h: .25 }, 90, false, 1920, 1080), r180: m({ x: 0, y: 0, w: .25, h: .5 }, 180, false, 1920, 1080),
              r270: m({ x: 0, y: 0, w: .5, h: .25 }, 270, false, 1920, 1080), r90f: m({ x: 0, y: 0, w: .5, h: .25 }, 90, true, 1920, 1080), odd: m({ x: 0, y: 0, w: .333, h: .333 }, 0, false, 1921, 1081) }; })()
            """);
        Check("자르기 좌표: 회전 0·90·180·270 + 좌우 반전 역변환", map["r0"].ToJsonString() == "[480,270,960,540]" && map["flip"].ToJsonString() == "[1152,0,576,1080]" && map["r90"].ToJsonString() == "[0,540,480,540]"
            && map["r180"].ToJsonString() == "[1440,540,480,540]" && map["r270"].ToJsonString() == "[1440,0,480,540]" && map["r90f"].ToJsonString() == "[1440,540,480,540]" && map["odd"].ToJsonString() == "[0,0,640,360]", map);

        Check("영상 열기", await LoadSample(f));
        // ---- 비율 고정 ----
        var ratio = await Js(f, """
            (async () => { capStudioExt.startCrop(); const on = capStudioExt.cropState().on; const D = $('csCrop').getBoundingClientRect();
              const px = () => { const b = capStudioExt.cropState().box; return (b.w * D.width) / (b.h * D.height); };
              const set = val => { $('csCropRatio').value = val; $('csCropRatio').dispatchEvent(new Event('change')); return px(); };
              const r169 = set('16:9'), r11 = set('1:1'); set('free');
              // 모서리 손잡이를 끌어도 비율이 유지되는가(1:1)
              set('1:1'); const h = $('csCrop').querySelector('[data-h=se]').getBoundingClientRect();
              const ev = (type, x, y, target) => (target || window).dispatchEvent(new PointerEvent(type, { bubbles: true, clientX: x, clientY: y, pointerId: 1 }));
              ev('pointerdown', h.left + 3, h.top + 3, $('csCrop').querySelector('[data-h=se]')); ev('pointermove', h.left - 60, h.top - 20); ev('pointerup', h.left - 60, h.top - 20);
              const dragged = px(), box = capStudioExt.cropState().box, label = $('csCrop').querySelector('.cs-crop-size').textContent;
              $('csCropCancel').click(); return { on, r169, r11, dragged, box, label, off: !capStudioExt.cropState().on, video: [D.width, D.height] }; })()
            """);
        Check("자르기 상자: 자유·16:9·1:1 비율, 손잡이 끌기", B(ratio["on"]) && Math.Abs(Dn(ratio["r169"]) - 16.0 / 9) < 0.01 && Math.Abs(Dn(ratio["r11"]) - 1) < 0.01 && Math.Abs(Dn(ratio["dragged"]) - 1) < 0.01 && B(ratio["off"]), ratio);

        // ---- 실제로 자르기 → 해제 ----
        var sw = Stopwatch.StartNew();
        var crop = await Js(f, """
            (async () => { capStudioExt.startCrop(); capStudioExt.setCropBox({ x: .25, y: .25, w: .5, h: .5 }); const label = $('csCrop').querySelector('.cs-crop-size').textContent;
              const ok = await capStudioExt.applyCrop(); await __until(() => v.videoWidth === 960 && v.readyState >= 1, 20000);
              const a = { ok, label, w: v.videoWidth, h: v.videoHeight, d: v.duration, name: file.name, origin: !!scenes[activeScene].cropOrigin, path: window.gifStudioDesktop.sourcePath(file), scenes: scenes.length, reset: !$('csCropReset').disabled, msg: $('message').textContent };
              $('csCropReset').click(); await __until(() => v.videoWidth === 1920 && v.readyState >= 1, 20000);
              return { a, back: { w: v.videoWidth, h: v.videoHeight, origin: !!scenes[activeScene].cropOrigin, name: file.name } }; })()
            """);
        var ca = crop["a"];
        Check("영역 자르기 적용(1920×1080 → 960×540, 길이 유지, 원본 보관)", B(ca["ok"]) && Dn(ca["w"]) == 960 && Dn(ca["h"]) == 540 && Math.Abs(Dn(ca["d"]) - 10) < 0.2 && B(ca["origin"]) && File.Exists(Sn(ca["path"])) && Dn(ca["scenes"]) == 1 && Sn(ca["label"]) == "960 × 540", ca);
        Note("cropSeconds", sw.Elapsed.TotalSeconds);
        Check("자르기 해제(원본으로 복귀)", Dn(crop["back"]["w"]) == 1920 && !B(crop["back"]["origin"]), crop["back"]);

        // ---- 중간 구간 삭제 ----
        var cut = await Js(f, """
            (async () => { capStudioExt.setCut(6, 3); const info = $('csCutInfo').textContent, band = getComputedStyle(document.querySelector('.cs-cut-band')).display, can = !$('csCutApply').disabled;
              $('csCutApply').click();
              const a = { n: scenes.length, s0: [scenes[0].settings.start, scenes[0].settings.end], s1: [scenes[1].settings.start, scenes[1].settings.end], end: $('end').value, same: scenes[0].file === scenes[1].file, title: [scenes[0].title, scenes[1].title] };
              capStudioExt.setCut(0, 1); const headOk = capStudioExt.applyCut(); const b = { n: scenes.length, start: $('start').value, s0: [scenes[0].settings.start, scenes[0].settings.end] };
              capStudioExt.setCut(2.5, 3.2); const tailOk = capStudioExt.applyCut(); const c = { n: scenes.length, end: $('end').value };
              capStudioExt.setCut(0, 10); const whole = capStudioExt.applyCut(); const msg = $('sceneStatus').textContent;
              return { info, band, can, a, headOk, b, tailOk, c, whole, msg, cleared: $('csCutInfo').textContent }; })()
            """);
        Check("중간 구간 삭제: 3~6초를 빼면 씬이 0~3 / 6~10으로 나뉨", B(cut["can"]) && Sn(cut["band"]) == "block" && Dn(cut["a"]["n"]) == 2 && cut["a"]["s0"].ToJsonString() == "[0,3]" && cut["a"]["s1"].ToJsonString() == "[6,10]" && B(cut["a"]["same"]) && Sn(cut["a"]["end"]) == "3", cut["a"]);
        Check("구간 삭제: 앞·뒤에 붙은 구간은 씬을 나누지 않고 줄임, 전체 삭제는 거절", B(cut["headOk"]) && Dn(cut["b"]["n"]) == 2 && Sn(cut["b"]["start"]) == "1" && B(cut["tailOk"]) && Sn(cut["c"]["end"]) == "2.5" && !B(cut["whole"]), $"{cut["b"]} {cut["c"]} {cut["msg"]}");

        // ---- FFmpeg 2-pass GIF: 10초 1080p → 5MB 프리셋(640px·15fps) ----
        f.Close(); await Until(() => EditorForm.Open.Count == 0, 5000); await Wait(800);
        f = await OpenReady("editor");
        Check("영상 다시 열기", await LoadSample(f) && B(await Js(f, "__until(() => capStudioExt.state().ffOk, 8000)")));
        var pre = await Js(f, "(() => { $('csGifEngine').value = 'ffmpeg'; $('csGifEngine').dispatchEvent(new Event('change')); $('csGifPreset').value = '5'; $('csGifPreset').dispatchEvent(new Event('change')); return { w: $('width').value, fps: $('fps').value, use: capStudioExt.state().useFfmpeg, start: $('start').value, end: $('end').value }; })()");
        Check("5MB 프리셋: 가로 640 · 15fps로 설정", Sn(pre["w"]) == "640" && Sn(pre["fps"]) == "15" && B(pre["use"]) && Sn(pre["end"]) == "10.00", pre);
        sw.Restart();
        var g = await Js(f, "(async () => { $('convert').click(); const done = await __cycle(120000); return { done, status: $('status').textContent, msg: $('message').textContent, out: capStudioExt.state().lastOutput, hist: history.length, row: getComputedStyle($('csDoneRow')).display }; })()");
        double wall = sw.Elapsed.TotalSeconds;
        var gout = Sn(g["out"]); long gsize = gout != null && File.Exists(gout) ? new FileInfo(gout).Length : -1; var gi = gsize > 0 ? GifInfo(gout) : (0, 0, 0);
        Note("gif5mbSeconds", wall); Note("gif5mbBytes", gsize); Note("gif5mbInfo", $"{gi.Item1}x{gi.Item2} {gi.Item3}프레임 · {g["msg"]}");
        Check("FFmpeg GIF 변환 완료(선택 씬 버튼 → FFmpeg 경로)", B(g["done"]) && Sn(g["status"]).StartsWith("완료") && gsize > 0 && Calls("exportGifFfmpeg") == 1 && PathGuard.Inside(gifDir, gout), $"{g["status"]} {g["msg"]}");
        Check("목표: 5MB 이하", gsize > 0 && gsize <= 5 * 1024 * 1024, $"{gsize / 1048576.0:F2}MB");
        Check("목표: 10초 1080p → 5MB GIF 10초 이내", wall <= 10, $"{wall:F2}초");
        Check("FFmpeg GIF도 히스토리에 기록", Dn(g["hist"]) >= 1 && Sn(g["row"]) == "flex", g["hist"]);

        // ---- 파일 복사(CF_HDROP) ----
        var copy = await Js(f, "(async () => { $('csCopyFile').click(); await __until(() => /복사/.test($('status').textContent), 5000); return $('status').textContent; })()");
        Check("변환 뒤 파일 복사", Clip.Last == "file:" + gout && Calls("copyFileToClipboard") == 1, $"{Clip.Last} · {copy}");
        var copyPath = await Js(f, "(async () => { $('csCopyPath').click(); await __until(() => /경로/.test($('status').textContent), 5000); const r = $('csDoneRow'); return { status: $('status').textContent, open: r.classList.contains('cs-open'), transition: getComputedStyle(r).transitionDuration }; })()");
        Check("변환 뒤 경로 복사 · 버튼 줄은 전환으로 펼쳐짐", Clip.Last == "text:" + gout && B(copyPath["open"]) && Sn(copyPath["transition"]).Contains("0.18s"), $"{Clip.Last} · {copyPath}");
        await Shot(f, "editor-gif-done");
        await Js(f, "$('closeConvertDialog').click()");

        // ---- 프레임 방식: 회전 + 글자가 있으면 화면과 같게 그려 넘긴다 ----
        var fr = await Js(f, """
            (async () => { $('csGifPreset').value = ''; $('csGifPreset').dispatchEvent(new Event('change'));
              for (const [id, val] of [['width', '320'], ['fps', '10']]) { $(id).value = val; $(id).dispatchEvent(new Event('change', { bubbles: true })); }
              for (const [id, val] of [['start', '0'], ['end', '2']]) { $(id).value = val; $(id).dispatchEvent(new Event('input', { bubbles: true })); }
              $('rotate').click(); $('overlayText').value = 'CapStudio'; $('overlayText').dispatchEvent(new Event('input', { bubbles: true }));
              $('convert').click(); const done = await __cycle(180000);
              return { done, status: $('status').textContent, msg: $('message').textContent, out: capStudioExt.state().lastOutput, rot: rotation }; })()
            """);
        var fout = Sn(fr["out"]); var fi = fout != null && File.Exists(fout) ? GifInfo(fout) : (0, 0, 0);
        Check("프레임 방식 FFmpeg GIF(90° 회전 + 글자): 320×569, 20프레임", B(fr["done"]) && Sn(fr["status"]).StartsWith("완료") && fi == (320, 569, 20) && Calls("putFrame") == 20 && fout != gout, $"{fr["status"]} · {fi} · putFrame {Calls("putFrame")}");
        Check("프레임 임시 폴더 정리", !Directory.GetDirectories(Store.WorkDir, "frames-*").Any() && !Directory.GetDirectories(Store.WorkDir, "gif-*").Any(), string.Join(",", Directory.GetDirectories(Store.WorkDir).Select(Path.GetFileName)));

        // ---- 변환 취소 ----
        var cancel = await Js(f, """
            (async () => { $('rotate').click(); $('rotate').click(); $('rotate').click(); $('overlayText').value = ''; $('overlayText').dispatchEvent(new Event('input', { bubbles: true }));
              for (const [id, val] of [['width', '1280'], ['fps', '30']]) { $(id).value = val; $(id).dispatchEvent(new Event('change', { bubbles: true })); }
              for (const [id, val] of [['start', '0'], ['end', '10']]) { $(id).value = val; $(id).dispatchEvent(new Event('input', { bubbles: true })); }
              const before = capStudioExt.state().lastOutput;
              $('convert').click(); await __until(() => busy, 5000); await new Promise(r => setTimeout(r, 700)); $('cancel').click();
              const done = await __until(() => !busy, 30000); return { done, status: $('status').textContent, out: capStudioExt.state().lastOutput, rot: rotation, row: getComputedStyle($('csDoneRow')).display }; })()
            """);
        Check("FFmpeg GIF 변환 취소", B(cancel["done"]) && Sn(cancel["status"]).Contains("취소") && Sn(cancel["out"]) == "" && Sn(cancel["row"]) == "none" && !Busy.IsBusy, cancel);

        // ---- 녹화가 끝난 영상 받기(프로그램 → 편집기) ----
        string got = null; f.OnPageEvent = n => got = n;
        var temp = Path.Combine(Store.WorkDir, "rec-test.mp4"); File.Copy(Sample, temp, true);
        f.Post(new JsonObject { ["t"] = "loadVideo", ["url"] = f.MediaUrl(temp), ["name"] = "녹화_시험.mp4", ["path"] = temp, ["kind"] = "gif" });
        await Until(() => got != null, 20000);
        var lv = await Js(f, "(async () => { await __until(() => file && file.name === '녹화_시험.mp4' && v.readyState >= 1, 10000); return { name: file.name, path: window.gifStudioDesktop.sourcePath(file), scenes: scenes.length, gifTab: $('gifTab').getAttribute('aria-selected'), w: v.videoWidth }; })()");
        Check("녹화 영상 받기: 편집기에 새 씬으로 들어옴", got == "videoLoaded" && Sn(lv["name"]) == "녹화_시험.mp4" && PathGuard.Same(Sn(lv["path"]), temp) && Dn(lv["scenes"]) == 2 && Dn(lv["w"]) == 1920, lv);
        var errs = Directory.GetFiles(Log.Dir, "*.log").SelectMany(File.ReadAllLines).Where(l => l.Contains(" FAIL ") || l.Contains("오류 ") || l.Contains("처리 안 된")).ToArray();
        Check("화면 스크립트 오류 0건(기록 파일)", errs.Length == 0, string.Join(" / ", errs.Take(4)));
    }

    /// <summary>FFmpeg가 없는 PC: 원본 인코더로 변환되고, 자르기는 안내만 하고, 앱 전용 폴더 설치(해시 확인)가 된다</summary>
    static async Task NoFfmpeg()
    {
        Check("시험 조건: FFmpeg 못 찾음", FfmpegService.Find() == null, FfmpegService.Where());
        string gifDir = Path.Combine(Store.DataDir, "out", "gif"); Directory.CreateDirectory(gifDir); Store.SetFolder("gif", gifDir);
        var f = await OpenReady("editor");
        await Wait(600);
        var st = await Js(f, "({ s: capStudioExt.state(), text: $('csFfState').textContent, btn: getComputedStyle($('csFfInstall')).display, support: $('mp4Support').textContent })");
        Check("FFmpeg 없음 표시 + 설치 버튼", !B(st["s"]["ffOk"]) && !B(st["s"]["useFfmpeg"]) && Sn(st["text"]).Contains("FFmpeg 없음") && Sn(st["btn"]) != "none", st);
        Check("영상 열기", await LoadSample(f));
        var g = await Js(f, """
            (async () => { for (const [id, val] of [['width', '320'], ['fps', '10']]) { $(id).value = val; $(id).dispatchEvent(new Event('change', { bubbles: true })); }
              for (const [id, val] of [['start', '0'], ['end', '1.5']]) { $(id).value = val; $(id).dispatchEvent(new Event('input', { bubbles: true })); }
              $('convert').click(); const done = await __cycle(120000); const a = { done, status: $('status').textContent, out: capStudioExt.state().lastOutput, engine: $('csGifEngine').value };
              capStudioExt.startCrop(); return { a, crop: capStudioExt.cropState().on, msg: $('message').textContent }; })()
            """);
        var outp = Sn(g["a"]["out"]);
        Check("FFmpeg 없을 때 원본 인코더로 GIF 변환(예비)", B(g["a"]["done"]) && Sn(g["a"]["status"]).StartsWith("완료") && outp != null && File.Exists(outp) && GifInfo(outp) == (320, 180, 15) && Calls("exportGifFfmpeg") == 0, $"{g["a"]} {(outp != null && File.Exists(outp) ? GifInfo(outp) : (0, 0, 0))}");
        Check("FFmpeg 없을 때 영역 자르기는 안내만", !B(g["crop"]) && Sn(g["msg"]).Contains("FFmpeg"), Sn(g["msg"]));

        // ---- 앱 전용 폴더 설치: 해시가 다르면 거절, 맞으면 설치 ----
        var zip = Environment.GetEnvironmentVariable("CAPSTUDIO_TEST_FFZIP"); var sha = Environment.GetEnvironmentVariable("CAPSTUDIO_TEST_FFSHA");
        if (string.IsNullOrEmpty(zip) || !File.Exists(zip)) { Check("설치 시험용 zip 있음", false, zip); return; }
        Environment.SetEnvironmentVariable("CAPSTUDIO_FFMPEG_URL", zip); Environment.SetEnvironmentVariable("CAPSTUDIO_FFMPEG_SHA256", new string('0', 64));
        var badRun = await Js(f, "(async () => { $('csFfInstall').click(); await __until(() => /실패|사용 가능/.test($('csFfState').textContent), 120000); return $('csFfState').textContent; })()");
        Check("해시가 다르면 설치 중단, ffmpeg.exe 안 생김", Sn(badRun).Contains("해시") && !File.Exists(FfmpegService.LocalExe) && !Directory.GetFiles(Store.BinDir).Any(), $"{badRun} · {string.Join(",", Directory.Exists(Store.BinDir) ? Directory.GetFiles(Store.BinDir).Select(Path.GetFileName) : Array.Empty<string>())}");
        Environment.SetEnvironmentVariable("CAPSTUDIO_FFMPEG_SHA256", sha);
        var goodRun = await Js(f, "(async () => { $('csFfInstall').click(); await __until(() => !/실패/.test($('csFfState').textContent), 5000); await __until(() => /실패|사용 가능/.test($('csFfState').textContent), 180000); await new Promise(r => setTimeout(r, 400)); return { text: $('csFfState').textContent, s: capStudioExt.state(), btn: getComputedStyle($('csFfInstall')).display }; })()");
        Check("해시가 맞으면 앱 전용 폴더에 설치", File.Exists(FfmpegService.LocalExe) && PathGuard.Inside(Store.DataDir, FfmpegService.LocalExe) && Sn(goodRun["text"]).Contains("앱 전용 폴더") && B(goodRun["s"]["useFfmpeg"]) && Sn(goodRun["btn"]) == "none" && File.Exists(Path.Combine(Store.BinDir, "FFMPEG-LICENSE.txt")), goodRun);
        Check("설치 뒤 임시 파일 없음 · 작업 중 표시 해제", !Directory.GetFiles(Store.BinDir, "*.part").Any() && !Directory.GetFiles(Store.BinDir, "*.new").Any() && !Busy.IsBusy, string.Join(",", Directory.GetFiles(Store.BinDir).Select(Path.GetFileName)));
        var g2 = await Js(f, "(async () => { $('convert').click(); const done = await __cycle(120000); return { done, status: $('status').textContent, msg: $('message').textContent }; })()");
        Check("설치 직후 FFmpeg 경로로 변환", B(g2["done"]) && Sn(g2["status"]).StartsWith("완료") && Calls("exportGifFfmpeg") == 1, g2);

        // ---- 앱 설정에서 설치를 시작하고 편집 화면으로 돌아온 뒤 끝남: 편집기도 바로 앎(창 초점이 안 바뀌어도) ----
        File.Delete(FfmpegService.LocalExe); await Js(f, "capStudioExt.refreshFf()"); bool gone = !B(await Js(f, "capStudioExt.state().ffOk"));
        App.OpenWindow("settings", null); await Until(() => f.Tab == "settings", 5000); await Wait(800);
        bool began = B(await JsIn(f, "settings", "(async () => { for (let i = 0; i < 80 && !document.querySelector('#ffInstall'); i++) await new Promise(r => setTimeout(r, 100)); const b = document.querySelector('#ffInstall'); if (!b) return false; b.click(); return true; })()"));
        await JsIn(f, null, "document.querySelector('.side .nav[data-tab=editor]').click()"); await Until(() => f.Tab == "editor", 3000); bool early = B(await JsIn(f, null, "capStudioExt.state().ffOk"));
        bool knows = false; for (int i = 0; i < 300 && !knows; i++) { knows = B(await JsIn(f, null, "capStudioExt.state().ffOk")); if (!knows) await Wait(100); }
        Check("앱 설정에서 시작한 FFmpeg 설치가 편집 화면에서 끝나도 편집기가 바로 앎", gone && began && !early && knows && File.Exists(FfmpegService.LocalExe), $"없음 {gone} 시작 {began} 돌아온 때 {early} 끝난 뒤 {knows}");
    }

    /// <summary>실제 주소에서 받아 고정해 둔 해시와 맞는지 확인(네트워크 필요, 약 115MB)</summary>
    static async Task FfDownload()
    {
        Check("시험 조건: FFmpeg 못 찾음", FfmpegService.Find() == null, FfmpegService.Where());
        // 설정 창의 [설치] → 받는 중 [취소]: 진행 줄이 사라지고 받다 만 파일이 남지 않음
        var se = await OpenReady("settings");
        var cx = await Js(se, "(async () => { const q = s => document.querySelector(s); await __until(() => q('#ffInstall'), 8000); q('#ffInstall').click(); const on = await __until(() => !q('#ffProg').hidden && parseInt(q('#ffPct').textContent) >= 1, 20000); const pct = q('#ffPct').textContent; q('#ffCancel').click(); const off = await __until(() => q('#ffProg').hidden, 8000); return { on, pct, off, again: !!q('#ffInstall') && !q('#ffInstall').disabled }; })()");
        await Wait(300); var rest = Directory.Exists(Store.BinDir) ? string.Join(",", Directory.GetFiles(Store.BinDir).Select(Path.GetFileName)) : "";
        Check("FFmpeg 받는 중 취소: 진행 줄 사라짐 · 남은 파일 없음 · 다시 설치 가능", (bool)cx["on"] && (bool)cx["off"] && (bool)cx["again"] && rest == "" && FfmpegService.Find() == null, $"{cx.ToJsonString()} [{rest}]"); se.Close();
        var sw = Stopwatch.StartNew(); string last = ""; double maxP = 0; Exception err = null;
        try { await FfmpegService.InstallAsync((l, p) => { last = l; maxP = Math.Max(maxP, p); }, CancellationToken.None); } catch (Exception e) { err = e; }
        Note("downloadSeconds", sw.Elapsed.TotalSeconds);
        var probe = await FfmpegService.ProbeAsync();
        Check("공식 주소에서 받아 고정 해시(SHA-256) 일치 → 앱 전용 폴더 설치", err == null && File.Exists(FfmpegService.LocalExe) && probe.ok && FfmpegService.Where() == "앱 전용 폴더" && last == "완료" && maxP == 1, err?.Message ?? $"{FfmpegService.VersionOf(probe.detail)} · {new FileInfo(FfmpegService.LocalExe).Length / 1048576}MB · {sw.Elapsed.TotalSeconds:F0}초");
        Check("받은 버전이 고정 버전과 같음", FfmpegService.VersionOf(probe.detail).StartsWith(FfmpegService.DownloadVersion), FfmpegService.VersionOf(probe.detail));
    }
}
