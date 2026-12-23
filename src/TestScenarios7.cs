using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 7(2026-12-23 Head 항목 706, 전 기능 점검): 그때까지 시험이 없던 조작을 채운다
//  edexport = 프리셋 · 파일 이름 · 저장 폴더 · 영상 옵션 · 취소 / edproject = 프로젝트 백업 · 히스토리 복원 · 씬 추가 · 끌어놓기 · 한글 조합 입력
//  appmore = 트레이 메뉴 · 단축키 6종 · 핀 조작 · 알림 창 캡처 제외 · 첫 실행 · 설정의 직접 지정 칸
static partial class TestRunner
{
    // 화면 도우미: S(id, 값) = 고르고 알림(숨은 창은 초점 이벤트가 안 와서 focusin을 직접 보냄), K(id) = 누르기, W(ms) = 기다림
    const string More = """
        (() => { window.S = (id, val) => { const e = $(id); e.focus(); e.dispatchEvent(new FocusEvent('focusin', { bubbles: true })); if (e.type === 'checkbox') e.checked = val; else e.value = val; for (const t of ['input', 'change']) e.dispatchEvent(new Event(t, { bubbles: true })); };
          window.K = id => $(id).click(); window.WT = ms => new Promise(r => setTimeout(r, ms)); window.lastAlert = () => window.__alerts[window.__alerts.length - 1] || '';
          window.prompt = () => window.__name; return 1; })()
        """;
    static string DownDir => Path.Combine(Store.DataDir, "downloads");
    static async Task<string> Downloaded(string pattern, Func<Task> act)
    {
        Directory.CreateDirectory(DownDir); var before = Directory.GetFiles(DownDir, pattern).ToHashSet(); await act(); string got = null;
        await Until(() => (got = Directory.GetFiles(DownDir, pattern).FirstOrDefault(x => !before.Contains(x) && new FileInfo(x).Length > 0)) != null, 15000); await Wait(200); return got;
    }
    static async Task<string> MakeClip(string name, params string[] src)
    {
        var o = Path.Combine(Store.DataDir, name);
        var r = await FfmpegService.RunAsync(new[] { "-hide_banner", "-y" }.Concat(src).Concat(new[] { "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", o }).ToArray(), timeoutMs: 60000);
        if (!r.Ok) throw new Exception("시험 영상 만들기 실패: " + FfmpegService.Tail(r.Detail, 300)); return o;
    }
    static HashSet<string> Files(string dir) => Directory.GetFiles(dir).ToHashSet();
    static string Added(HashSet<string> before, string dir) => Directory.GetFiles(dir).FirstOrDefault(x => !before.Contains(x));

    static async Task EdExport()
    {
        UseTestFolders(); var gifDir = Store.GifFolder(); var vidDir = Store.VideoFolder();
        var ed = await OpenReady("editor"); Check("시험 영상 열기", await LoadSample(ed)); await Js(ed, More);

        // ---- 멈춘 화면(정지 화면 녹화)·움직이는 화면을 MP4·WebM으로 ----
        var still = await MakeClip("still.mp4", "-f", "lavfi", "-i", "color=black:s=640x360:r=30:d=2", "-f", "lavfi", "-i", "sine=frequency=500:duration=2");
        var move = await MakeClip("move.mp4", "-f", "lavfi", "-i", "testsrc=s=640x360:r=30:d=2", "-f", "lavfi", "-i", "sine=frequency=500:duration=2");
        foreach (var (label, clip) in new[] { ("움직이는 2초 영상", move), ("멈춘 2초 영상", still) })
        {
            await LoadSample(ed, clip); await Js(ed, $"__until(() => file && file.name === {Q(Path.GetFileName(clip))} && v.duration > 1.5, 10000)"); await Wait(400);
            foreach (var (fmt, btn) in new[] { ("mp4", "exportMp4"), ("webm", "exportWebm") })
            {
                var b0 = Files(vidDir); var r = await Js(ed, $"(async () => {{ const n = __alerts.length; K('{btn}'); const done = await __cycle(60000); return {{ done, alerts: __alerts.slice(n) }}; }})()");
                var o = Added(b0, vidDir); double d = o == null ? 0 : await Recorder.DurationOf(o);
                Check($"{label} → {fmt.ToUpperInvariant()} 내보내기", B(r["done"]) && r["alerts"].AsArray().Count == 0 && o != null && (fmt == "webm" || Math.Abs(d - 2) < 0.5), $"{Path.GetFileName(o)} {d:F2}초 {r["alerts"].ToJsonString()}");
            }
        }

        await LoadSample(ed); await Js(ed, "__until(() => v.duration > 9, 10000)"); await Js(ed, "S('start', '1'); S('end', '3')");
        // ---- 대비·채도 · 재생 위치 막대 · 시작 손잡이 · 씬 설정 저장 ----
        var a = await Js(ed, """
            (async () => { S('contrast', '150'); await WT(50); S('saturation', '40'); const f = editFilter(), pv = v.style.filter; await WT(100); K('saveSceneState'); const m2 = scenes[activeScene].settings.contrast, msg = $('sceneStatus').textContent;
              $('undoEdit').click(); await WT(200); const u = $('saturation').value; $('redoEdit').click(); await WT(200); const r = $('saturation').value; S('contrast', '100'); S('saturation', '100');
              $('seek').value = 500; $('seek').dispatchEvent(new Event('input', { bubbles: true })); await WT(400); const t = v.currentTime; $('rangeStart').value = 200; $('rangeStart').dispatchEvent(new Event('input', { bubbles: true })); const s = $('start').value; S('start', '1');
              return { f, pv, m2, msg, u, r, t, s }; })()
            """);
        Check("대비·채도: 미리보기 필터·씬 설정 저장·실행 취소/다시 실행", Sn(a["f"]).Contains("contrast(150%) saturate(40%)") && Sn(a["pv"]).Contains("contrast(150%)") && Sn(a["m2"]) == "150" && Sn(a["msg"]).Contains("반영") && Sn(a["u"]) == "100" && Sn(a["r"]) == "40", a);
        Check("재생 위치 막대·시작 구간 손잡이", Math.Abs(Dn(a["t"]) - 5) < 0.1 && Sn(a["s"]) == "2.00", a);

        // ---- 출력 프리셋(GIF·영상): 저장 · 같은 이름 거절 · 바꾼 뒤 불러오기 · 이름 변경 · JSON 내보내기 · 삭제 · 가져오기 · 잘못된 파일 거절 ----
        foreach (var kind in new[] { "gif", "video" })
        {
            string fps = kind == "gif" ? "fps" : "videoFps", width = kind == "gif" ? "width" : "videoWidth", tab = kind + "Tab";
            var p = await Js(ed, $$"""
                (async () => { K('{{tab}}'); S('{{fps}}', '12'); S('{{width}}', '640'); __name = '시험 프리셋'; K('{{kind}}PresetSave'); const n1 = readPresets()['{{kind}}'].length; K('{{kind}}PresetSave'); const dup = lastAlert(), n2 = readPresets()['{{kind}}'].length;
                  const id = readPresets()['{{kind}}'][0].id; S('{{fps}}', '24'); S('{{width}}', '320'); S('{{kind}}PresetSelect', id); K('{{kind}}PresetLoad'); const got = $('{{fps}}').value + '/' + $('{{width}}').value;
                  __name = '바꾼 이름'; K('{{kind}}PresetRename'); const nm = readPresets()['{{kind}}'][0].name + '/' + $('{{kind}}PresetSelect').selectedOptions[0].textContent; return { n1, dup, n2, got, nm }; })()
                """);
            Check($"{kind} 프리셋: 저장 · 같은 이름 거절 · 불러오기 · 이름 변경", Dn(p["n1"]) == 1 && Dn(p["n2"]) == 1 && Sn(p["dup"]).Contains("같은 이름") && Sn(p["got"]) == "12/640" && Sn(p["nm"]) == "바꾼 이름/바꾼 이름", p);
            var json = await Downloaded($"GIF_Studio_{kind}_presets*.json", () => Js(ed, $"K('{kind}PresetExport'); 0"));
            var del = await Js(ed, $"(() => {{ K('{kind}PresetDelete'); return readPresets()['{kind}'].length; }})()");
            var badFile = Path.Combine(Store.DataDir, "bad.json"); File.WriteAllText(badFile, "{ \"format\": \"x\" }");
            await SetFiles(ed, $"#{kind}PresetFile", badFile); await Wait(500); var rej = Sn(await Js(ed, "lastAlert()"));
            if (json != null) await SetFiles(ed, $"#{kind}PresetFile", json); await Wait(500);
            var back = await Js(ed, $"readPresets()['{kind}'].map(x => x.name + '/' + x.settings.fps).join()");
            Check($"{kind} 프리셋: JSON 내보내기 → 삭제 → 다른 파일 거절 → 가져오기", json != null && Dn(del) == 0 && rej.Contains("일치하는") && Sn(back) == "바꾼 이름/12", $"{json} {del} [{rej}] {back}");
        }

        // ---- 파일 이름 · 날짜 끄기 · 디더 · 최대 프레임 · 초기화 ----
        var gifs = Files(gifDir);
        var g1 = await Js(ed, "(async () => { K('gifTab'); S('width', '320'); S('fps', '10'); S('gifOutputName', '내 파일:이름?'); S('gifOutputTimestamp', false); const pv = $('gifFilenamePreviewText').textContent; S('gifDither', 'none'); K('convert'); const done = await __cycle(60000); return { pv, done, out: capStudioExt.state().lastOutput, ff: capStudioExt.state().useFfmpeg }; })()");
        var g2 = await Js(ed, "(async () => { K('closeConvertDialog'); S('gifDither', 'floyd'); K('convert'); const done = await __cycle(60000); K('closeConvertDialog'); return { done, out: capStudioExt.state().lastOutput }; })()");
        string o1 = Sn(g1["out"]), o2 = Sn(g2["out"]);
        Check("GIF 파일 이름: 못 쓰는 글자 바꿈 · 날짜 끔 · 미리보기와 같음 · 두 번째는 번호", Sn(g1["pv"]).Contains("내 파일_이름_.gif") && Path.GetFileName(o1) == "내 파일_이름_.gif" && Path.GetFileName(o2) == "내 파일_이름_ (1).gif", $"{g1["pv"]} → {o1} / {o2}");
        Check("GIF 디더 선택이 결과에 반영(없음 ≠ 부드럽게)", File.Exists(o1) && File.Exists(o2) && !File.ReadAllBytes(o1).AsSpan().SequenceEqual(File.ReadAllBytes(o2)), $"{(File.Exists(o1) ? new FileInfo(o1).Length : 0)}B / {(File.Exists(o2) ? new FileInfo(o2).Length : 0)}B");
        var lim = await Js(ed, "(async () => { S('maxframes', '150'); S('start', '0'); S('end', '10'); S('fps', '30'); const est = $('gifEstimateText').textContent; K('convert'); await WT(500); const r = { est, busy, msg: $('message').textContent + ' ' + $('status').textContent }; S('fps', '10'); S('start', '1'); S('end', '3'); return r; })()");
        Check("최대 프레임 제한을 넘으면 변환 안 하고 안내", !B(lim["busy"]) && Sn(lim["msg"]).Contains("150") && Sn(lim["est"]).Contains("초과"), lim);
        var rs = await Js(ed, "(() => { S('loop', false); K('resetGifOutput'); const g = [$('fps').value, $('width').value, $('maxframes').value, $('loop').checked].join(); K('videoTab'); S('videoFps', '50'); S('videoWidth', '1920'); S('videoBitrate', '12000000'); K('resetVideoOutput'); return { g, v: [$('videoFps').value, $('videoWidth').value, $('videoBitrate').value].join() }; })()");
        Check("출력 설정 기본값 복원(GIF·영상)", Sn(rs["g"]) == "15,480,300,true" && Sn(rs["v"]) == "30,480,4000000", rs);

        // ---- 영상 옵션: 이름 · 소리 빼기/넣기 · 비트레이트 · 취소 ----
        var b1 = Files(vidDir); await Js(ed, "(async () => { S('videoOutputName', '영상 이름'); S('videoOutputTimestamp', false); S('audioMp4', false); K('exportMp4'); return await __cycle(60000); })()");
        var v1 = Added(b1, vidDir); var s1 = v1 == null ? "" : await StreamsOf(v1);
        Check("MP4: 정한 이름 그대로 · 소리 끄면 소리 트랙 없음", Path.GetFileName(v1) == "영상 이름.mp4" && s1.Contains("Video:") && !s1.Contains("Audio:"), $"{v1} {s1}");
        b1 = Files(vidDir); await Js(ed, "(async () => { S('audioMp4', true); S('audioWebm', true); K('exportWebm'); return await __cycle(60000); })()"); var v2 = Added(b1, vidDir); var s2 = v2 == null ? "" : await StreamsOf(v2);
        Check("WebM: 원본 소리 포함", Path.GetFileName(v2) == "영상 이름.webm" && s2.Contains("Audio: opus"), $"{v2} {s2}");
        var sizes = new List<long>();
        foreach (var rate in new[] { "2000000", "12000000" }) { b1 = Files(vidDir); await Js(ed, $"(async () => {{ S('audioWebm', false); S('videoWidth', '1280'); S('videoBitrate', '{rate}'); K('exportWebm'); return await __cycle(60000); }})()"); var x = Added(b1, vidDir); sizes.Add(x == null ? 0 : new FileInfo(x).Length); }
        Check("비트레이트가 파일 크기에 반영(2 < 12 Mbps)", sizes[0] > 0 && sizes[1] > sizes[0] * 1.2, string.Join(" / ", sizes));
        b1 = Files(vidDir);
        var c1 = await Js(ed, "(async () => { S('end', '9'); K('exportWebm'); await WT(900); const on = busy && getComputedStyle($('cancelWebm')).display !== 'none'; K('cancelWebm'); const ok = await __until(() => !busy, 8000); return { on, ok, msg: $('message').textContent }; })()");
        Check("선택 씬 영상 출력 취소: 파일 안 만듦", B(c1["on"]) && B(c1["ok"]) && Sn(c1["msg"]).Contains("취소") && Added(b1, vidDir) == null, c1);
        var c2 = await Js(ed, "(async () => { K('exportAllWebm'); await WT(1200); const on = busy && getComputedStyle($('cancelAllWebm')).display !== 'none'; K('cancelAllWebm'); const ok = await __until(() => !busy, 8000); S('end', '3'); return { on, ok, prog: $('allWebmProgress').textContent, msg: $('message').textContent }; })()");
        Check("전체 씬 영상 출력 취소: 파일 안 만듦", B(c2["on"]) && B(c2["ok"]) && Added(b1, vidDir) == null, c2);

        // ---- 영상 히스토리: 거르기 · 새로고침 · 열기 · 폴더 · 기록 삭제 ----
        var h = await Js(ed, """
            (async () => { document.querySelector('[data-tab=history]').click(); K('historyVideoTab'); const all = readVideoHistory().length, rows = () => document.querySelectorAll('#videoHistoryList .history-item').length; S('videoHistoryFilter', 'mp4'); const mp4 = rows(); S('videoHistoryFilter', 'webm'); const webm = rows(); S('videoHistoryFilter', 'all'); K('refreshVideoHistory'); const tot = rows();
              const btn = [...document.querySelector('#videoHistoryList .history-item').querySelectorAll('button')]; btn[0].click(); btn[1].click(); await WT(300); btn[2].click(); const left = readVideoHistory().length; document.querySelector('[data-tab=editor]').click(); return { all, mp4, webm, tot, left, names: btn.map(b => b.textContent).join() }; })()
            """);
        Check("영상 히스토리: 형식 거르기·새로고침·파일/폴더 열기·기록 삭제", Dn(h["mp4"]) >= 2 && Dn(h["webm"]) >= 3 && Dn(h["mp4"]) + Dn(h["webm"]) == Dn(h["all"]) && Dn(h["tot"]) == Dn(h["all"]) && Dn(h["left"]) == Dn(h["all"]) - 1 && Calls("openExportFile") >= 1 && Calls("showOutput") >= 1, h);

        // ---- 편집기 설정 탭의 저장 폴더 · 저장 폴더 미지정이면 저장 대화 상자 ----
        var nd = Path.Combine(Store.DataDir, "out", "새 GIF"); Directory.CreateDirectory(nd); Dialogs.TestAnswers.Enqueue(nd); Dialogs.TestAnswers.Enqueue(nd);
        var fo = await Js(ed, "(async () => { K('pickGifExportFolder'); await WT(500); const g = $('gifExportFolder').value; K('pickVideoExportFolder'); await WT(500); const w = $('videoExportFolder').value; K('clearGifExportFolder'); await WT(500); const g2 = $('gifExportFolder').value; K('clearVideoExportFolder'); await WT(500); return { g, w, g2, w2: $('videoExportFolder').value }; })()");
        Check("편집기 설정: 저장 폴더 찾아보기·해제", PathGuard.Same(Sn(fo["g"]), nd) && PathGuard.Same(Sn(fo["w"]), nd) && Sn(fo["g2"]) == "" && Sn(fo["w2"]) == "", fo);
        var asked = Path.Combine(nd, "물어본 이름.mp4"); Dialogs.TestAnswers.Enqueue(asked);
        await Js(ed, "(async () => { S('videoWidth', '480'); K('exportMp4'); return await __cycle(60000); })()");
        Check("영상 저장 폴더 미지정 MP4: 저장 대화 상자가 준 자리에 저장", File.Exists(asked) && (await StreamsOf(asked)).Contains("Audio:"), asked);
        var no = await Js(ed, "(async () => { const n = __alerts.length; K('exportMp4'); const done = await __cycle(60000); return { done, msg: $('message').textContent, alerts: __alerts.length - n }; })()");
        Check("저장 대화 상자 취소: 오류 없이 취소 안내", B(no["done"]) && Sn(no["msg"]).Contains("취소") && Dn(no["alerts"]) == 0, no);
        ed.Close();
    }

    static async Task EdProject()
    {
        UseTestFolders(); var gifDir = Store.GifFolder(); var vidDir = Store.VideoFolder(); var move = await MakeClip("second.mp4", "-f", "lavfi", "-i", "testsrc=s=640x360:r=30:d=3", "-f", "lavfi", "-i", "sine=frequency=500:duration=3");
        var ed = await OpenReady("editor"); await Js(ed, More); await Cdp(ed, "Page.setInterceptFileChooserDialog", new JsonObject { ["enabled"] = true });

        // ---- 끌어놓기: 실제 끌어놓기 입력으로 영상 열기(경로까지) · 영상이 아닌 파일 거절 · 씬 추가 ----
        var at = await Js(ed, "(() => { const r = $('drop').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; })()");
        async Task Drop(string f) { foreach (var t in new[] { "dragEnter", "dragOver", "drop" }) await Cdp(ed, "Input.dispatchDragEvent", new JsonObject { ["type"] = t, ["x"] = Dn(at[0]), ["y"] = Dn(at[1]), ["data"] = new JsonObject { ["items"] = new JsonArray(), ["files"] = new JsonArray(f), ["dragOperationsMask"] = 1 } }); }
        await Drop(Sample); var dr = await Js(ed, "(async () => { const ok = await __until(() => file && v.duration > 9 && gifStudioDesktop.sourcePath(file), 15000); return { ok, name: file && file.name, path: file ? gifStudioDesktop.sourcePath(file) : '', scenes: scenes.length }; })()");
        Check("영상 끌어다 놓기: 열림 + 실제 경로 앎", B(dr["ok"]) && PathGuard.Same(Sn(dr["path"]), Sample) && Dn(dr["scenes"]) == 1, dr);
        var txt = Path.Combine(Store.DataDir, "글.txt"); File.WriteAllText(txt, "x"); await Drop(txt); await Wait(600);
        Check("영상이 아닌 파일 끌어놓기: 편집 내용 유지", Sn(await Js(ed, "file.name + '/' + scenes.length + '/' + location.host")) == Path.GetFileName(Sample) + "/1/app.capstudio.local");
        await SetFiles(ed, "#sceneFiles", move); await Wait(900);
        var sc = await Js(ed, "({ n: scenes.length, names: scenes.map(s => s.file.name).join(), msg: $('sceneStatus').textContent })"); Check("영상으로 씬 추가", Dn(sc["n"]) == 2 && Sn(sc["names"]).EndsWith("second.mp4"), sc);

        // ---- 전체 씬 미리보기 위치 막대 · 이전/다음 씬 ----
        var all = await Js(ed, "(async () => { S('start', '1'); S('end', '3'); K('playAll'); await __until(() => allPreview && !allPreviewChanging, 8000); $('allSeek').value = 800; $('allSeek').dispatchEvent(new Event('change', { bubbles: true })); await __until(() => allPreviewIndex === 1 && !allPreviewChanging, 8000); const i1 = allPreviewIndex, t1 = v.currentTime; K('allPrevScene'); await __until(() => allPreviewIndex === 0 && !allPreviewChanging, 8000); const i2 = allPreviewIndex; K('allNextScene'); await __until(() => allPreviewIndex === 1 && !allPreviewChanging, 8000); const i3 = allPreviewIndex; K('stopAll'); await WT(700); return { i1, t1, i2, i3, off: !allPreview, active: activeScene }; })()");
        Check("전체 씬 미리보기: 위치 막대로 씬 넘어감 · 이전/다음 씬 · 종료하면 원래 씬", Dn(all["i1"]) == 1 && Math.Abs(Dn(all["t1"]) - 2) < 0.6 && Dn(all["i2"]) == 0 && Dn(all["i3"]) == 1 && B(all["off"]) && Dn(all["active"]) == 0, all);

        // ---- 한글 조합 입력: 조합 중간 글자가 남지 않고 완성 글자만 ----
        async Task Ime(EditorForm f, params string[][] syl) { foreach (var steps in syl) { foreach (var s in steps) await Cdp(f, "Input.imeSetComposition", new JsonObject { ["text"] = s, ["selectionStart"] = s.Length, ["selectionEnd"] = s.Length }); await Cdp(f, "Input.insertText", new JsonObject { ["text"] = steps[^1] }); } await Wait(150); }
        string[][] hangul = { new[] { "ㅎ", "하", "한" }, new[] { "ㄱ", "그", "글" } };
        await Js(ed, "csLayout.select('text'); $('overlayText').value = ''; $('overlayText').focus(); 0"); await Ime(ed, hangul); await Js(ed, "$('overlayText').dispatchEvent(new Event('change', { bubbles: true })); 0");
        var im = await Js(ed, "({ v: $('overlayText').value, cfg: getAllTextConfigs()[0].text })"); Check("편집기 텍스트 칸: 한글 조합 입력", Sn(im["v"]) == "한글" && Sn(im["cfg"]) == "한글", im);
        // 글자를 미리보기 위에서 끌어 옮기기
        await Js(ed, "S('textStart', '0'); S('textEnd', '9'); S('textX', '50'); S('textY', '50'); 0"); await Wait(300);
        var tp = await Js(ed, "(() => { const r = $('textPreview').getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; })()"); double px(double k) => Dn(tp[0]) + Dn(tp[2]) * k; double py(double k) => Dn(tp[1]) + Dn(tp[3]) * k;
        await Mouse(ed, "mousePressed", px(.5), py(.5)); await Cdp(ed, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = px(.3), ["y"] = py(.2), ["button"] = "left", ["buttons"] = 1 }); await Mouse(ed, "mouseReleased", px(.3), py(.2)); await Wait(200);
        var td = await Js(ed, "[+$('textX').value, +$('textY').value]"); Check("미리보기에서 글자 끌어 옮기기(30%, 20%)", Math.Abs(Dn(td[0]) - 30) <= 1 && Math.Abs(Dn(td[1]) - 20) <= 1, td);

        // ---- 프로젝트: 영상 포함 저장 · 검색 · 정렬 · 백업 내보내기(고른 것·전체) · 가져오기 · 이어 편집 · 복제 · 이름 변경 · 삭제 ----
        var pr = await Js(ed, """
            (async () => { const save = async (n, keep) => { $('projectName').value = n; $('projectOriginal').checked = keep; $('projectStatus').textContent = ''; K('saveProject'); await __until(() => /완료|실패|않/.test($('projectStatus').textContent), 20000); return $('projectStatus').textContent; };
              const a = await save('나 프로젝트', true), b = await save('가 프로젝트', false); K('refreshProjects'); await WT(400); const names = () => [...document.querySelectorAll('#projectList .history-item strong')].map(x => x.textContent).join();
              S('projectSort', 'nameAsc'); await WT(300); const asc = names(); S('projectSort', 'nameDesc'); await WT(300); const desc = names(); S('projectSearch', '나 프'); await WT(300); const found = names(); S('projectSearch', '없는 이름'); await WT(300); const none = $('projectList').textContent; S('projectSearch', ''); await WT(300); return { a, b, asc, desc, found, none }; })()
            """);
        Check("프로젝트: 저장(영상 포함·미포함) · 이름 정렬 · 검색", Sn(pr["a"]).Contains("완료") && Sn(pr["b"]).Contains("완료") && Sn(pr["asc"]) == "가 프로젝트,나 프로젝트" && Sn(pr["desc"]) == "나 프로젝트,가 프로젝트" && Sn(pr["found"]) == "나 프로젝트" && Sn(pr["none"]).Contains("없습니다"), pr);
        var none = Sn(await Js(ed, "(async () => { K('exportSelectedProjects'); await WT(500); return lastAlert(); })()"));
        var one = await Downloaded("GIF_Studio_선택*.json", () => Js(ed, "(() => { [...document.querySelectorAll('#projectList .history-item')].find(r => /나 프로젝트/.test(r.textContent)).querySelector('.project-backup-choice').checked = true; K('exportSelectedProjects'); return 1; })()"));
        var both = await Downloaded("GIF_Studio_전체*.json", () => Js(ed, "K('exportAllProjects'); 0"));
        int Count(string f) => f == null ? -1 : JsonNode.Parse(File.ReadAllText(f))["projects"].AsArray().Count;
        await Until(() => { try { return Count(both) == 2; } catch { return false; } }, 5000);
        Check("프로젝트 백업 내보내기: 고른 것 1개 · 전체 2개 · 안 고르면 안내", none.Contains("선택") && Count(one) == 1 && Count(both) == 2, $"[{none}] {Count(one)} {Count(both)}");
        var bad = Path.Combine(Store.DataDir, "bad.json"); File.WriteAllText(bad, "{}"); await SetFiles(ed, "#projectBackupFile", bad); await Wait(500); var rej = Sn(await Js(ed, "$('projectStatus').textContent"));
        await Js(ed, "(async () => { for (const p of await projectTransaction('readonly', s => s.getAll())) await projectTransaction('readwrite', s => s.delete(p.id)); await renderProjects(); })()");
        await SetFiles(ed, "#projectBackupFile", one ?? bad);
        var bk = await Js(ed, "(async () => { await __until(() => /가져왔/.test($('projectStatus').textContent), 20000); const p = (await projectTransaction('readonly', s => s.getAll())); return { n: p.length, t: p[0] && p[0].title, blobs: p[0] && p[0].sceneBlobs.map(b => b.size).join(), st: $('projectStatus').textContent }; })()");
        Check("프로젝트 백업 가져오기: 다른 파일 거절 · 지운 프로젝트가 영상까지 돌아옴", rej.Contains("실패") && Dn(bk["n"]) == 1 && Sn(bk["t"]) == "나 프로젝트" && Sn(bk["blobs"]) == $"{new FileInfo(Sample).Length},{new FileInfo(move).Length}", $"[{rej}] {bk.ToJsonString()}");
        ed.Close(); await Until(() => EditorForm.Open.Count == 0, 5000); await Wait(1200); ed = await OpenReady("editor"); await Js(ed, More); await Cdp(ed, "Page.setInterceptFileChooserDialog", new JsonObject { ["enabled"] = true });
        var op = await Js(ed, """
            (async () => { await renderProjects(); const row = () => document.querySelector('#projectList .history-item'), btn = t => [...row().querySelectorAll('button')].find(b => (b.textContent + b.title).includes(t)); btn('이어 편집').click();
              await __until(() => scenes.length === 2 && file && v.readyState >= 1 && $('start').value === '1.00' || $('start').value === '1', 15000); await WT(500); const r = { n: scenes.length, start: +$('start').value, end: +$('end').value, text: getAllTextConfigs()[0].text, x: +$('textX').value, path: gifStudioDesktop.sourcePath(file) }; return r; })()
            """);
        Check("창을 다시 연 뒤 이어 편집: 씬 2개 · 구간 · 글자·자리 복원", Dn(op["n"]) == 2 && Dn(op["start"]) == 1 && Dn(op["end"]) == 3 && Sn(op["text"]) == "한글" && Dn(op["x"]) == 30, op);
        var ov = Files(vidDir); await Js(ed, "(async () => { K('videoTab'); K('exportMp4'); return await __cycle(60000); })()"); var rv = Added(ov, vidDir); var rst = rv == null ? "" : await StreamsOf(rv);
        Check("되살린 프로젝트에서 MP4 내보내기(원본 경로가 없어도 소리 포함)", rst.Contains("Video:") && rst.Contains("Audio:") && Calls("prepareRestoredSource") >= 1, $"{rst} {await Js(ed, "__alerts.join()")}");
        var mg = await Js(ed, """
            (async () => { document.querySelector('[data-tab=projects]').click(); await renderProjects(); const row = i => document.querySelectorAll('#projectList .history-item')[i], btn = (r, t) => [...r.querySelectorAll('button')].find(b => (b.textContent + b.title).includes(t));
              btn(row(0), '복제').click(); await __until(() => document.querySelectorAll('#projectList .history-item').length === 2, 8000); const n2 = document.querySelectorAll('#projectList .history-item').length;
              btn(row(0), '이름 변경').click(); const f = document.querySelector('.project-rename-input'); f.value = '새 이름'; f.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true })); await __until(() => /변경했습니다/.test($('projectStatus').textContent), 8000); const names = [...document.querySelectorAll('#projectList strong')].map(x => x.textContent);
              btn(row(0), '삭제').click(); await __until(() => document.querySelectorAll('#projectList .history-item').length === 1, 8000); const left = document.querySelectorAll('#projectList .history-item').length; document.querySelector('[data-tab=editor]').click(); return { n2, names, left }; })()
            """);
        Check("프로젝트 복제·이름 변경·삭제", Dn(mg["n2"]) == 2 && mg["names"].AsArray().Any(x => Sn(x) == "새 이름") && Dn(mg["left"]) == 1, mg);

        // ---- GIF 히스토리: 편집 영상 저장 켬 → 바로 다시 편집 / 끔 → 원본을 다시 고르면 복원, 다른 파일은 거절 ----
        await LoadSample(ed); await Js(ed, "(async () => { S('start', '2'); S('end', '3'); K('gifTab'); S('width', '320'); S('fps', '10'); $('saveOriginal').checked = true; K('convert'); await __cycle(60000); K('closeConvertDialog'); S('start', '4'); S('end', '5'); $('saveOriginal').checked = false; K('convert'); await __cycle(60000); K('closeConvertDialog'); })()");
        var hi = await Js(ed, "(async () => { const h = history.slice().sort((a, b) => a.id - b.id); await restoreProject(h[0]); await __until(() => +$('start').value === 2 && v.readyState >= 1, 10000); const a = +$('start').value + '-' + +$('end').value; const n = __alerts.length; restoreProject(h[1]); await WT(300); return { n: h.length, orig: h.map(x => !!x.originalBlob).join(), a, ask: __alerts.slice(n).join() }; })()");
        await SetFiles(ed, "#restoreFile", move); await Wait(500); var wrong = Sn(await Js(ed, "lastAlert()"));
        await Js(ed, "(() => { const h = history.slice().sort((a, b) => a.id - b.id); restoreProject(h[1]); })()"); await SetFiles(ed, "#restoreFile", Sample); await Js(ed, "__until(() => +$('start').value === 4 && v.readyState >= 1, 10000)");
        var hr = await Js(ed, "+$('start').value + '-' + +$('end').value");
        Check("GIF 히스토리 다시 편집: 저장한 영상으로 바로 · 없으면 원본 다시 고르기 · 다른 파일 거절", Dn(hi["n"]) == 2 && Sn(hi["orig"]) == "true,false" && Sn(hi["a"]) == "2-3" && Sn(hi["ask"]).Contains("원본 파일을 다시") && wrong.Contains("다릅니다") && Sn(hr) == "4-5", $"{hi.ToJsonString()} [{wrong}] {hr}");
        ed.Close();

        // ---- 캡처 편집 창: 글자 도구에 한글 조합 입력(조합 중 Enter로 끝나지 않음) ----
        var img = Path.Combine(Store.DataDir, "history", "cap-ime.png"); Directory.CreateDirectory(Path.GetDirectoryName(img)); using (var b = PatternForm.Make(700, 400)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        var an = await OpenReady("annotate", img); await Js(an, "(async () => { await annotateTest.ready; annotateTest.setTool('text'); })()"); var c = await Js(an, "annotateTest.screen(200, 150)");
        await Mouse(an, "mousePressed", Dn(c[0]), Dn(c[1])); await Mouse(an, "mouseReleased", Dn(c[0]), Dn(c[1])); await Wait(200); await Ime(an, hangul);
        var typed = Sn(await Js(an, "document.querySelector('textarea') ? document.querySelector('textarea').value : '칸 없음'")); await Key(an, "Escape", "Escape", 27); await Wait(200);
        await Js(an, "annotateTest.undo(); annotateTest.redo(); 0"); var st = await Js(an, "annotateTest.state()");
        Check("캡처 편집 글자 도구: 화면 누르고 한글 조합 입력", typed == "한글", $"{typed} {st?.ToJsonString()}"); an.Close();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    /// <summary>브라우저 프로세스까지 새로 켠 편집기에서 첫 동작으로 MP4를 내보내기. 인코더를 처음 쓸 때만 나는 고장이라 한 번마다 프로세스가 내려가기를 기다린다</summary>
    static async Task FirstMp4()
    {
        UseTestFolders(); var vidDir = Store.VideoFolder();
        var move = await MakeClip("first.mp4", "-f", "lavfi", "-i", "testsrc=s=1920x1080:r=30:d=2", "-f", "lavfi", "-i", "sine=frequency=500:duration=2");
        foreach (var (width, btn, label) in new[] { ("480", "exportMp4", "선택 씬"), ("1280", "exportMp4", "선택 씬"), ("1920", "exportMp4", "선택 씬"), ("480", "exportAllMp4", "전체 씬"), ("1920", "exportAllMp4", "전체 씬") })
        {
            var ed = await OpenReady("editor"); int browser = (int)ed.View.CoreWebView2.BrowserProcessId; await Js(ed, More); await LoadSample(ed, move); await Js(ed, "__until(() => v.duration > 1.5, 10000)");
            var b0 = Files(vidDir); var r = await Js(ed, $"(async () => {{ S('videoWidth', '{width}'); const n = __alerts.length; K('{btn}'); const done = await __cycle(60000); return {{ done, warm: capStudioExt.state().mp4Warm, alerts: __alerts.slice(n) }}; }})()");
            var o = Added(b0, vidDir); double d = o == null ? 0 : await Recorder.DurationOf(o); var st = o == null ? "" : await StreamsOf(o);
            Check($"새로 켠 뒤 첫 MP4: {label} 너비 {width}", B(r["done"]) && r["alerts"].AsArray().Count == 0 && Math.Abs(d - 2) < 0.5 && st.Contains($" {width}x"), $"{d:F2}초 {r.ToJsonString()}");
            ed.Close(); await Until(() => { try { using var p = Process.GetProcessById(browser); return p.HasExited; } catch (ArgumentException) { return true; } }, 12000);
        }
    }

    /// <summary>창을 전부 닫자마자 다른 창을 열기 되풀이: 화면 부품(WebView2)이 내려가는 중에 다시 켜져도 창이 떠야 한다</summary>
    static async Task Reopen()
    {
        UseTestFolders(); var img = Path.Combine(Store.DataDir, "history", "cap-re.png"); Directory.CreateDirectory(Path.GetDirectoryName(img)); using (var b = PatternForm.Make(300, 200)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        var bad = new List<string>(); var ms = new List<string>(); int n = 0;
        foreach (var early in new[] { true, false })
            foreach (var gap in new[] { 0, 100, 250, 500, 900, 1400 })
                foreach (var page in new[] { "settings", "annotate" })
                {
                    var a = App.OpenWindow("launcher", null); if (early) await Wait(60); else await Until(() => a.Ready, 15000); a.Close(); await Wait(gap);
                    var sw = Stopwatch.StartNew(); var f = App.OpenWindow(page, page == "annotate" ? img : null); bool ok = await Until(() => f.Ready || f.IsDisposed, 20000) && f.Ready; n++;
                    ms.Add($"{sw.ElapsedMilliseconds}"); if (!ok) bad.Add($"{page} {(early ? "뜨기 전 닫음" : "뜬 뒤 닫음")} {gap}ms"); if (!f.IsDisposed) f.Close(); await Wait(150);
                }
        Note("openMs", string.Join(" ", ms)); Note("viewRetries", EditorForm.ViewRetries);
        Check($"창을 닫자마자 다른 창 열기 {n}번 전부 뜸", bad.Count == 0, string.Join(" · ", bad));
    }

    static async Task AppMore()
    {
        UseTestFolders(); Store.S.afterCapture = "popup"; Store.S.readinessDone = true; Store.Save();
        using var back = PatternForm.Make(SystemInformation.VirtualScreen.Width, SystemInformation.VirtualScreen.Height); var vs = SystemInformation.VirtualScreen;
        CaptureOverlay.TestGrab = r => back.Clone(new Rectangle(r.X - vs.X, r.Y - vs.Y, r.Width, r.Height), back.PixelFormat); // 이 시험은 화면 복사가 아니라 '무엇이 열리는가'를 본다
        string kind = null, path = null; App.Finished += (k, p) => { kind = k; path = p; };
        async Task<string> Now(string id)
        {
            // 눌린 뒤 무엇이 열렸는지: 오버레이 모드 · 캡처 결과. kind는 누르기 전에 비운다(전체 화면은 누르는 순간 끝남)
            await Until(() => Overlay() != null || kind != null, 2500); await Wait(120); var ov = Overlay(); var r = ov != null ? "오버레이 " + ov.Mode : kind ?? "없음"; ov?.Cancel(); Toast.CloseCurrent(); await Wait(200); return r;
        }
        // ---- 단축키 6종: Windows가 보내는 WM_HOTKEY를 그대로 보내 무엇이 열리는지 ----
        Store.S.lastRegion = new[] { vs.X + 50, vs.Y + 60, 200, 100 }; var got = new List<string>();
        for (int i = 1; i <= Settings.HotkeyDefs.Length; i++) { kind = null; W.PostMessage(App.Tray.HotkeyHandle, 0x0312, new IntPtr(i), IntPtr.Zero); got.Add(Settings.HotkeyDefs[i - 1].id + "=" + await Now("")); }
        Check("단축키 6종이 맡은 동작을 엶(WM_HOTKEY)", string.Join(" · ", got.OrderBy(x => x)) == "full=capture · gif=오버레이 record · last=capture · mp4=오버레이 record · region=오버레이 region · window=오버레이 window", string.Join(" · ", got));

        // ---- 트레이 메뉴: 항목 전부 눌러 봄(종료 제외) ----
        var menu = App.Tray.Icon.ContextMenuStrip; var items = menu.Items.OfType<ToolStripMenuItem>().ToList(); var res = new List<string>();
        foreach (var it in items.Take(7)) { kind = null; it.PerformClick(); res.Add(it.Text + "=" + await Now("")); }
        Check("트레이 메뉴 캡처 5종·녹화 2종", string.Join(" · ", res) == "영역 캡처=오버레이 region · 창 캡처=오버레이 window · 전체 화면 캡처=capture · 직전 영역 캡처=capture · 고정 크기 캡처=오버레이 fixed · GIF 녹화=오버레이 record · MP4 녹화=오버레이 record", string.Join(" · ", res));
        var wins = new List<string>();
        foreach (var (text, page) in new[] { ("영상·GIF 편집기", "editor"), ("실행 창", "launcher"), ("앱 설정", "settings") }) { items.First(x => x.Text == text).PerformClick(); bool ok = await Until(() => EditorForm.Open.Count == 1 && EditorForm.Open.Any(f => (f.Tab ?? f.Page) == page && f.Ready), 15000); wins.Add(page + "=" + ok); foreach (var f in EditorForm.Open.ToArray()) f.Close(); await Wait(400); }
        Check("트레이 메뉴 창 3종 · 버전 줄 · 종료 항목 있음", wins.All(x => x.EndsWith("True")) && items.Any(x => x.Text == "버전 " + Program.Version && !x.Enabled) && items[^1].Text == "종료", string.Join(" · ", wins));
        App.ToggleLauncher(); bool tOpen = App.Tray.Launcher is { IsDisposed: false }; App.ToggleLauncher(); await Wait(200); Check("트레이 왼쪽 누르기: 실행 창 열고 다시 누르면 닫힘", tOpen && App.Tray.Launcher is null or { IsDisposed: true });

        // ---- 알림 창: 다음 캡처·녹화에 안 찍히게 화면 캡처 제외 ----
        App.StartCapture("full", 0); await Wait(300); uint aff = 0; bool affOk = Toast.Current != null && GetWindowDisplayAffinity(Toast.Current.Handle, out aff);
        Check("캡처 알림 창이 화면 캡처에서 빠짐(연속 캡처에 안 찍힘)", affOk && aff == 0x11, $"{affOk} 0x{aff:X}"); Toast.CloseCurrent();

        // ---- 핀: 휠 확대 · Ctrl+C/S · 끌기 · 더블클릭 편집 · 오른쪽 메뉴 · Esc ----
        const System.Reflection.BindingFlags NP = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        App.Pin(PatternForm.Make(300, 200), null); var pin = PinForm.Open.Last(); void Call(string m, object arg) => typeof(PinForm).GetMethod(m, NP).Invoke(pin, new[] { arg });
        Call("OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, 150, 100, 120)); double z1 = pin.Zoom; Call("OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, 150, 100, -120)); double z2 = pin.Zoom;
        var loc = pin.Location; Call("OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0)); Call("OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 60, 40, 0)); Call("OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 60, 40, 0)); var moved = new Size(pin.Left - loc.X, pin.Top - loc.Y);
        Clip.Last = ""; Call("OnKeyDown", new KeyEventArgs(Keys.Control | Keys.C)); var copied = Clip.Last; int shots = Directory.GetFiles(Store.CaptureFolder(), "*.png").Length; Call("OnKeyDown", new KeyEventArgs(Keys.Control | Keys.S)); int shots2 = Directory.GetFiles(Store.CaptureFolder(), "*.png").Length;
        Check("핀: 휠 확대·축소 · 끌어 옮기기 · Ctrl+C · Ctrl+S", Math.Abs(z1 - 1.1) < .001 && Math.Abs(z2 - 1) < .001 && moved == new Size(50, 30) && copied == "image:300x200" && shots2 == shots + 1, $"{z1} {z2} {moved} {copied} {shots}→{shots2}");
        pin.SetZoom(3, new Point(5, 5)); foreach (ToolStripItem it in pin.ContextMenuStrip.Items) if (it.Text == "원래 크기") it.PerformClick(); double z3 = pin.Zoom; var mt = string.Join(",", pin.ContextMenuStrip.Items.Cast<ToolStripItem>().Select(x => x.Text));
        Call("OnMouseDoubleClick", new MouseEventArgs(MouseButtons.Left, 2, 5, 5, 0)); bool edit = await Until(() => App.Find("annotate") is { Ready: true }, 15000); App.Find("annotate")?.Close();
        Call("OnKeyDown", new KeyEventArgs(Keys.Escape)); await Wait(200);
        Check("핀: 오른쪽 메뉴(원래 크기) · 두 번 누르면 편집 창 · Esc 닫기", z3 == 1 && mt == "복사,저장,편집,원래 크기,닫기" && edit && PinForm.Open.Count == 0, $"{z3} {mt} {edit} {PinForm.Open.Count}"); Toast.CloseCurrent();

        // ---- 처음 켠 PC: 설정(준비 상태)부터, 닫으면 실행 창 ----
        var first = App.OpenFirstRun(); await Until(() => first.Ready, 15000); bool noLauncher = App.Tray.Launcher is null or { IsDisposed: true }; first.Close(); bool after = await Until(() => App.Tray.Launcher is { IsDisposed: false, Ready: true }, 15000);
        Check("첫 실행: 준비 상태 창 → 닫으면 실행 창", first.Tab == "settings" && noLauncher && after, $"{noLauncher} {after}"); App.Tray.Launcher?.Close();

        // ---- 설정: FFmpeg 직접 지정 · 업데이트 줄 ----
        var se = await OpenReady("settings"); var exe = FfmpegService.Find(); Dialogs.TestAnswers.Enqueue(exe); await Js(se, "document.getElementById('ffPick').click()"); await Until(() => Store.S.ffmpegPath != "", 5000); await Wait(700);
        var ffw = Sn(await Js(se, "document.getElementById('ffWhere').textContent")); Check("설정: FFmpeg 직접 지정", PathGuard.Same(Store.S.ffmpegPath, exe) && PathGuard.Same(FfmpegService.Find(), exe), $"{Store.S.ffmpegPath} [{ffw}]"); Store.S.ffmpegPath = "";
        var us = await Js(se, "(() => { const q = s => document.querySelector(s); return { state: q('#updState').textContent, go: q('#updGo').hidden, check: q('#updCheck').disabled, file: q('#updFile').disabled, tips: [...document.querySelectorAll('#sec-program .info')].every(e => e.dataset.tip) }; })()");
        Check("설정: 개발본이면 업데이트 상태만 보이고 버튼은 꺼짐", Sn(us["state"]) == "개발본 · 업데이트 미지원" && B(us["go"]) && B(us["check"]) && B(us["file"]) && B(us["tips"]), us); se.Close();

        // ---- 오디오 합성 창: 시작 위치(초)·배속이 결과 소리에 반영 ----
        var clip = await MakeClip("mux.mp4", "-f", "lavfi", "-i", "color=gray:s=320x180:r=30:d=3", "-f", "lavfi", "-i", "aevalsrc='if(lt(t,2),0,0.5*sin(2*PI*600*t))':d=6"); var tone = await MakeClip("tone.m4a", "-f", "lavfi", "-i", "aevalsrc='if(lt(t,2),0,0.5*sin(2*PI*600*t))':d=6");
        var mo = Path.Combine(Store.VideoFolder(), "mux-offset.mp4"); var mu = await OpenReady("mux"); Dialogs.TestAnswers.Enqueue(clip); Dialogs.TestAnswers.Enqueue(tone); Dialogs.TestAnswers.Enqueue(mo);
        await Js(mu, "(async () => { for (const b of ['videoBtn', 'audioBtn', 'saveBtn']) { document.getElementById(b).click(); await new Promise(r => setTimeout(r, 400)); } document.getElementById('offset').value = '1'; document.getElementById('run').click(); await __until(() => /완료: |실패: |오류: /.test(document.getElementById('log').textContent), 30000); })()");
        double on = -1; if (File.Exists(mo)) { var pcm = Path.Combine(Store.WorkDir, "mux.bin"); await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", mo, "-vn", "-ac", "1", "-ar", "8000", "-f", "s16le", pcm }); var b = File.ReadAllBytes(pcm); for (int i = 0; i + 1 < b.Length; i += 2) if (Math.Abs((int)BitConverter.ToInt16(b, i)) > 3000) { on = i / 16000.0; break; } }
        Check("오디오 합성: 시작 위치 1초 → 2초에 나던 소리가 1초에 남", Math.Abs(on - 1) < 0.1, $"{on:F2}초"); mu.Close();
        CaptureOverlay.TestGrab = null;
    }
}
