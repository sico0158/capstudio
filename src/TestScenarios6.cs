using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 6(2026-12-22 Head 항목 642): 편집 창 지우개 · 자르기 남기기/지우기 · 투명 PNG 클립보드
static partial class TestRunner
{
    // 화면 안 도우미: 내보낸 그림의 픽셀을 읽고(px), 두 그림에서 다른 픽셀을 센다(diff). orig = 처음 연 그림
    const string EraseJs = """
        (async () => { const T = annotateTest; await T.ready;
          const read = async b => { const m = await createImageBitmap(b), c = document.createElement('canvas'); c.width = m.width; c.height = m.height; const x = c.getContext('2d', { willReadFrequently: true }); x.drawImage(m, 0, 0); return { w: c.width, h: c.height, d: x.getImageData(0, 0, c.width, c.height).data }; };
          window.E = { read, shot: async () => read(await T.exportBlob()),
            at: (p, x, y) => { const i = (Math.round(y) * p.w + Math.round(x)) * 4; return [...p.d.slice(i, i + 4)].join(','); },
            // where(x, y)가 참인 픽셀 가운데 a와 b가 다른 개수
            diff: (a, b, where) => { let n = 0; for (let y = 0; y < a.h; y++) for (let x = 0; x < a.w; x++) { if (where && !where(x, y)) continue; const i = (y * a.w + x) * 4; if (a.d[i] !== b.d[i] || a.d[i + 1] !== b.d[i + 1] || a.d[i + 2] !== b.d[i + 2] || a.d[i + 3] !== b.d[i + 3]) n++; } return n; },
            // 다른 픽셀 가운데 가장 큰 색 차이(0~255). 보조 캔버스를 거친 반투명 가장자리는 반올림으로 1~2 달라질 수 있다
            gap: (a, b, where) => { let m = 0; for (let y = 0; y < a.h; y++) for (let x = 0; x < a.w; x++) { if (where && !where(x, y)) continue; const i = (y * a.w + x) * 4; for (let k = 0; k < 4; k++) m = Math.max(m, Math.abs(a.d[i + k] - b.d[i + k])); } return m; },
            same: (a, b) => a.w === b.w && a.h === b.h && E.diff(a, b) === 0,
            seg: (x, y, a, b) => { const dx = b[0] - a[0], dy = b[1] - a[1], l = dx * dx + dy * dy, t = l ? Math.min(1, Math.max(0, ((x - a[0]) * dx + (y - a[1]) * dy) / l)) : 0; return Math.hypot(x - a[0] - dx * t, y - a[1] - dy * t); },
            reset: () => { while (T.state().canUndo) T.undo(); } };
          E.orig = await E.shot(); return [E.orig.w, E.orig.h].join(','); })()
        """;

    static async Task Mouse(EditorForm f, string type, double x, double y) => await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = type == "mouseMoved" ? "none" : "left", ["buttons"] = type == "mouseReleased" ? 0 : 1, ["clickCount"] = type == "mouseMoved" ? 0 : 1 });
    static async Task Key(EditorForm f, string key, string code, int vk, int modifiers = 0)
    {
        foreach (var t in new[] { "rawKeyDown", "keyUp" }) await Cdp(f, "Input.dispatchKeyEvent", new JsonObject { ["type"] = t, ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = modifiers });
        await Wait(80);
    }
    /// <summary>이미지 좌표로 실제 마우스 끌기. 시작점은 화면 픽셀로 (ox, oy)만큼 어긋나게 잡을 수 있다</summary>
    static async Task DragImg(EditorForm f, double x0, double y0, double x1, double y1, int steps = 6, double ox = 0, double oy = 0)
    {
        var a = await Js(f, $"annotateTest.screen({x0}, {y0})"); var b = await Js(f, $"annotateTest.screen({x1}, {y1})");
        double ax = Dn(a[0]) + ox, ay = Dn(a[1]) + oy, bx = Dn(b[0]) + ox, by = Dn(b[1]) + oy;
        await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = ax, ["y"] = ay, ["button"] = "none" });
        await Mouse(f, "mousePressed", ax, ay);
        for (int i = 1; i <= steps; i++) await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = ax + (bx - ax) * i / steps, ["y"] = ay + (by - ay) * i / steps, ["button"] = "left", ["buttons"] = 1 });
        await Mouse(f, "mouseReleased", bx, by); await Wait(60);
    }

    static async Task EraseCrop()
    {
        UseTestFolders();
        var img = Path.Combine(Store.DataDir, "history", "cap-erase.png"); Directory.CreateDirectory(Path.GetDirectoryName(img));
        using (var b = PatternForm.Make(800, 500)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        var an = await OpenReady("annotate", img);
        Check("그림 800×500 열림", Sn(await Js(an, EraseJs)) == "800,500");

        // ---- 지우개: 원본 보존 · 부분 삭제 ----
        var r = await Js(an, """
            (async () => { const T = annotateTest, O = E.orig; T.setColor('#ff3b30'); T.setWidth(10);
              T.draw('rect', 100, 100, 300, 250); T.draw('pen', 60, 300, 360, 300); T.text(420, 90, '지우개 시험 글자');
              const full = await E.shot(), s = T.state(), a = [100, 60], b = [100, 320]; T.erase(4, a, [100, 200], b); const cut = await E.shot(), R = 12;
              const core = (x, y) => E.seg(x + .5, y + .5, a, b) < R - 1, far = (x, y) => E.seg(x + .5, y + .5, a, b) > R + 1;
              const res = { s, s2: T.state(), hadInk: E.diff(full, O, core), coreDiff: E.diff(cut, O, core), farDiff: E.diff(cut, full, far), farGap: E.gap(cut, full, far), edge: E.at(cut, 299, 180), hole: E.at(cut, 100, 180) === E.at(O, 100, 180), pen: E.at(cut, 200, 300) };
              T.draw('pen', 80, 180, 130, 180); res.later = E.at(await E.shot(), 100, 180); T.undo(); res.back = E.same(await E.shot(), cut);
              T.undo(); res.undo = E.same(await E.shot(), full); T.redo(); res.redo = E.same(await E.shot(), cut); return res; })()
            """);
        Check("지우개: 지운 자리는 원본과 100% 같음(편집 요소 0), 안 지운 자리는 그대로", Dn(r["hadInk"]) > 300 && Dn(r["coreDiff"]) == 0 && Dn(r["farGap"]) <= 2 && B(r["hole"]) && Sn(r["edge"]) == "255,59,48,255" && Sn(r["pen"]) == "255,59,48,255", r);
        Check("지우개: 지운 뒤 그린 선은 안 지워짐 · 실행 취소·다시 실행 픽셀까지 같음", Sn(r["later"]) == "255,59,48,255" && B(r["back"]) && B(r["undo"]) && B(r["redo"]), r);

        // ---- 이동 · 색·두께 변경 · 지운 자리 누르기 ----
        r = await Js(an, """
            (async () => { const T = annotateTest, O = E.orig; E.reset(); T.setColor('#ff3b30'); T.setWidth(10); T.draw('rect', 100, 100, 300, 250); T.erase(6, [200, 100]); const before = await E.shot();
              const holePick = T.pick(200, 100), edgePick = T.pick(150, 100);
              T.move(150, 100, 190, 160); const moved = await E.shot();
              const res = { holePick, edgePick, oldHole: E.at(moved, 200, 100) === E.at(O, 200, 100), newHole: E.at(moved, 240, 160) === E.at(O, 240, 160), ink: E.at(moved, 190, 160), shift: 0 };
              // 옮긴 그림의 도형 자리 = 옮기기 전 도형 자리를 (40,60) 옮긴 것
              const ink = (p, x, y) => { const i = (y * p.w + x) * 4; return Math.max(255 - p.d[i], Math.abs(p.d[i + 1] - 59), Math.abs(p.d[i + 2] - 48)); };
              for (let y = 0; y < 400; y++) for (let x = 0; x < 700; x++) if ((ink(before, x, y) <= 2 && ink(moved, x + 40, y + 60) > 4) || (ink(moved, x + 40, y + 60) <= 2 && ink(before, x, y) > 4)) res.shift++;
              T.pick(190, 160); T.setColor('#0a84ff'); T.setWidth(4); const re = await E.shot(); res.recolor = E.at(re, 190, 160); res.reHole = E.at(re, 240, 160) === E.at(O, 240, 160);
              T.undo(); T.undo(); T.undo(); res.undo = E.same(await E.shot(), before); T.redo(); res.redo = E.same(await E.shot(), moved);
              // 두께 4로 다시 문질러도 첫 획이 남아 있는지: 다른 자리를 지우고 되돌리기
              T.erase(2, [340, 220]); T.undo(); res.again = E.same(await E.shot(), moved); return res; })()
            """);
        Check("지운 자리를 누르면 선택 안 됨 · 남은 자리를 누르면 선택", Dn(r["holePick"]) == -1 && Dn(r["edgePick"]) == 0, r);
        Check("옮기면 지운 자리도 같이 이동(다른 픽셀 0) · 색·두께를 바꿔도 유지 · 실행 취소 일치", B(r["oldHole"]) && B(r["newHole"]) && Sn(r["ink"]) == "255,59,48,255" && Dn(r["shift"]) == 0 && Sn(r["recolor"]) == "10,132,255,255" && B(r["reHole"]) && B(r["undo"]) && B(r["redo"]) && B(r["again"]), r);

        // ---- 전부 지우면 자동 제거 · 번호 다시 매김 · 헛지우기 ----
        r = await Js(an, """
            (async () => { const T = annotateTest; E.reset(); const u0 = T.state().canUndo; T.draw('rect', 50, 50, 400, 300); T.number(500, 100); T.number(560, 100); T.number(620, 100); const full = await E.shot(), s0 = T.state();
              T.erase(10, [200, 170], [260, 200]); const s1 = T.state(); // 사각형 안쪽 빈 곳: 지울 것이 없으니 되돌릴 단계도 안 생김
              T.erase(10, [560, 100]); const s2 = T.state(), p2 = await E.shot(); T.undo(); const s3 = T.state(), back = E.same(await E.shot(), full); T.undo(); const s4 = T.state(); T.redo(); T.redo(); const s5 = T.state(), again = E.same(await E.shot(), p2);
              // 화살촉까지 다 지우기(여러 획) · 형광펜
              E.reset(); T.setWidth(4); T.draw('arrow', 100, 400, 300, 400); T.erase(6, [90, 400], [310, 400]); const s6 = T.state(); T.setWidth(4); T.draw('highlight', 100, 440, 300, 440); T.erase(6, [90, 440], [200, 440]); const s7 = T.state(); T.erase(6, [200, 440], [310, 440]); const s8 = T.state(); const clean = E.same(await E.shot(), E.orig);
              return { u0, n0: s0.numbers.length, same: JSON.stringify(s0) === JSON.stringify({ ...s1, tool: s0.tool }), n2: s2.numbers.length, sh2: s2.shapes, n3: s3.numbers.length, back, n4: s4.numbers.length, n5: s5.numbers.length, again, arrow: s6.shapes, hl1: s7.shapes, hl2: s8.shapes, clean }; })()
            """);
        Check("다 지운 번호는 자동 제거·다시 매김(3→2개), Ctrl+Z로 제자리 복원", Dn(r["n0"]) == 3 && Dn(r["n2"]) == 2 && Dn(r["sh2"]) == 3 && Dn(r["n3"]) == 3 && B(r["back"]) && Dn(r["n4"]) == 2 && Dn(r["n5"]) == 2 && B(r["again"]), r);
        Check("빈 곳을 문지르면 되돌릴 단계가 안 생김 · 화살표·형광펜 전체 삭제 뒤 원본과 같음", B(r["same"]) && Dn(r["arrow"]) == 0 && Dn(r["hl1"]) == 1 && Dn(r["hl2"]) == 0 && B(r["clean"]), r);

        // ---- 모자이크·블러 ----
        r = await Js(an, """
            (async () => { const T = annotateTest, O = E.orig, out = {}; for (const kind of ['mosaic', 'blur']) { E.reset(); T.setWidth(10); T.draw(kind, 100, 100, 400, 300); const full = await E.shot(), inBox = (x, y) => x >= 100 && x < 400 && y >= 100 && y < 300;
                const a = [100, 200], b = [250, 200]; T.erase(6, a, b); const cut = await E.shot(), R = 20, core = (x, y) => E.seg(x + .5, y + .5, a, b) < R - 1, far = (x, y) => E.seg(x + .5, y + .5, a, b) > R + 1;
                const o = { changed: E.diff(full, O, inBox), outside: E.diff(full, O, (x, y) => !inBox(x, y)), core0: E.diff(full, O, (x, y) => inBox(x, y) && core(x, y)), core: E.diff(cut, O, core), far: E.diff(cut, full, far), pick: T.pick(350, 250) };
                T.undo(); o.undo = E.same(await E.shot(), full); T.cropErase(90, 90, 410, 310, 'white'); o.patches = T.state().patches; T.undo(); o.back = T.state().patches; out[kind] = o; }
              // 먼저 쓴 글자는 모자이크에 안 가려짐(모자이크는 그림에만) · 겹친 모자이크 전부 지우면 원본
              E.reset(); T.setColor('#ff3b30'); T.setWidth(10); T.draw('pen', 120, 200, 380, 200); T.draw('mosaic', 100, 100, 400, 300); out.top = E.at(await E.shot(), 250, 200); T.draw('blur', 200, 150, 500, 350); T.undo(); T.redo(); T.erase(10, [90, 200], [510, 200]); T.erase(10, [90, 130], [510, 130]); T.erase(10, [90, 260], [510, 260]); T.erase(10, [90, 320], [510, 320]); T.erase(10, [90, 95], [510, 95]); T.erase(10, [90, 230], [510, 230]); T.erase(10, [90, 165], [510, 165]); T.erase(10, [90, 290], [510, 290]);
              const s = T.state(); out.end = { shapes: s.shapes, patches: s.patches, clean: E.same(await E.shot(), O) }; return out; })()
            """);
        foreach (var k in new[] { "mosaic", "blur" })
        {
            var o = r[k];
            Check($"{(k == "mosaic" ? "모자이크" : "블러")}: 문지른 자리만 원본 복구 · 나머지 유지 · 선택 안 됨 · 실행 취소", Dn(o["changed"]) > 20000 && Dn(o["outside"]) == 0 && Dn(o["core0"]) > 1000 && Dn(o["core"]) == 0 && Dn(o["far"]) == 0 && Dn(o["pick"]) == -1 && B(o["undo"]) && Dn(o["patches"]) == 0 && Dn(o["back"]) == 1, o);
        }
        Check("모자이크 위의 선은 보임 · 겹친 모자이크·블러를 다 지우면 조각 제거, 원본과 같음", Sn(r["top"]) == "255,59,48,255" && Dn(r["end"]["shapes"]) == 0 && Dn(r["end"]["patches"]) == 0 && B(r["end"]["clean"]), r["end"]);

        // ---- 자르기 지우기: 투명·흰색·검정·선택색 ----
        r = await Js(an, """
            (async () => { const T = annotateTest, O = E.orig, inR = (x, y) => x >= 150 && x < 350 && y >= 120 && y < 280, out = {}; E.reset(); T.setColor('#34c759'); T.setWidth(10);
              T.draw('rect', 100, 200, 500, 400); T.number(250, 200); T.number(600, 100); T.draw('mosaic', 300, 100, 420, 180); const full = await E.shot(), s0 = T.state();
              for (const [f, want] of [['none', '0,0,0,0'], ['white', '255,255,255,255'], ['black', '0,0,0,255'], ['color', '52,199,89,255']]) { const s = T.cropErase(150, 120, 350, 280, f), p = await E.shot(); let bad = 0; for (let y = 120; y < 280; y++) for (let x = 150; x < 350; x++) if (E.at(p, x, y) !== want) bad++;
                const o = { bad, outside: E.diff(p, full, (x, y) => !inR(x, y) && !(x > 585 && x < 615 && y > 80 && y < 120)), size: p.w + 'x' + p.h, numbers: s.numbers.length, crop: s.crop, label: E.diff(p, full, (x, y) => x > 585 && x < 615 && y > 80 && y < 120) }; T.undo(); o.undo = E.same(await E.shot(), full); o.n = T.state().numbers.length; T.redo(); o.redo = E.same(await E.shot(), p); T.undo(); out[f] = o; }
              // 비운 자리에 모자이크·블러: 비운 자리는 그대로 투명, 그 밖은 불투명(원본이 비치지 않음)
              E.reset(); T.cropErase(150, 120, 350, 280, 'none'); T.setWidth(6); T.draw('mosaic', 100, 100, 260, 300); T.draw('blur', 260, 100, 420, 300); const m = await E.shot(); let hole = 0, solid = 0, moved = 0; for (let y = 100; y < 300; y++) for (let x = 100; x < 420; x++) { const a = m.d[(y * m.w + x) * 4 + 3]; if (inR(x, y)) hole += a !== 0; else { solid += a !== 255; moved += E.at(m, x, y) !== E.at(O, x, y); } }
              out.patch = { hole, solid, moved }; E.reset(); out.reset = E.same(await E.shot(), O); return out; })()
            """);
        foreach (var (f, name) in new[] { ("none", "투명"), ("white", "흰색"), ("black", "검정"), ("color", "선택색") })
        {
            var o = r[f];
            Check($"자르기 지우기({name}): 선택 영역 전부 그 값 · 바깥 그대로 · 크기 유지 · 안에 든 번호 제거 · 실행 취소 1번", Dn(o["bad"]) == 0 && Dn(o["outside"]) == 0 && Sn(o["size"]) == "800x500" && Dn(o["numbers"]) == 1 && o["crop"] == null && Dn(o["label"]) > 0 && B(o["undo"]) && Dn(o["n"]) == 2 && B(o["redo"]), o);
        }
        Check("비운 자리 위 모자이크·블러: 비운 자리는 투명 그대로, 둘레는 불투명", Dn(r["patch"]["hole"]) == 0 && Dn(r["patch"]["solid"]) == 0 && Dn(r["patch"]["moved"]) > 10000 && B(r["reset"]), r["patch"]);

        // ---- 실제 마우스: 영역 지정 → 8방향 손잡이 → 이동 → 이미지 밖으로 → Enter/Delete/Esc ----
        await Js(an, "annotateTest.setTool('crop')");
        await DragImg(an, 200, 150, 500, 350);
        var st = await Js(an, "annotateTest.state()"); Check("실제 끌기로 영역 지정 300×200", Sn(st["crop"]) == "200,150,300,200", st);
        var bad = new List<string>(); int[] want = { 200, 150, 500, 350 };
        foreach (var (k, hx, hy) in new[] { ("nw", 0, 0), ("n", 1, 0), ("ne", 2, 0), ("e", 2, 1), ("se", 2, 2), ("s", 1, 2), ("sw", 0, 2), ("w", 0, 1) })
        {
            double x = hx == 0 ? want[0] : hx == 2 ? want[2] : (want[0] + want[2]) / 2.0, y = hy == 0 ? want[1] : hy == 2 ? want[3] : (want[1] + want[3]) / 2.0;
            const int dx = 20, dy = 10;
            await DragImg(an, x, y, x + dx, y + dy, 5, 3, -3); // 손잡이 가운데에서 3px 비켜 잡아도 됨
            if (hx == 0) want[0] += dx; if (hx == 2) want[2] += dx; if (hy == 0) want[1] += dy; if (hy == 2) want[3] += dy;
            var got = Sn((await Js(an, "annotateTest.state()"))["crop"]).Split(',').Select(int.Parse).ToArray(); var w = new[] { want[0], want[1], want[2] - want[0], want[3] - want[1] };
            if (got.Zip(w).Any(z => Math.Abs(z.First - z.Second) > 1)) bad.Add($"{k}: {string.Join(",", got)} ≠ {string.Join(",", w)}");
            want = new[] { got[0], got[1], got[0] + got[2], got[1] + got[3] };
        }
        Check("손잡이 8방향 실제 끌기로 크기 조절", bad.Count == 0, bad.Count == 0 ? string.Join(",", want) : string.Join(" / ", bad));
        int cw = want[2] - want[0], ch = want[3] - want[1];
        await DragImg(an, want[0] + 60, want[1] + 50, want[0] + 90, want[1] + 20);
        var mv = Sn((await Js(an, "annotateTest.state()"))["crop"]);
        await DragImg(an, want[0] + 90, want[1] + 20, want[0] + 900, want[1] + 900);
        var edgeBox = Sn((await Js(an, "annotateTest.state()"))["crop"]);
        Check("안쪽 끌기로 이동 · 이미지 밖으로 안 나감(크기 유지)", mv == $"{want[0] + 30},{want[1] - 30},{cw},{ch}" && edgeBox == $"{800 - cw},{500 - ch},{cw},{ch}", $"{mv} → {edgeBox}");
        await DragImg(an, 50, 50, 250, 200); Check("바깥에서 끌면 새 영역", Sn((await Js(an, "annotateTest.state()"))["crop"]) == "50,50,200,150");
        // 끄는 중 Esc: 끌기 전 영역으로
        var hs = await Js(an, "annotateTest.screen(250, 200)"); await Mouse(an, "mousePressed", Dn(hs[0]), Dn(hs[1])); await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(hs[0]) + 60, ["y"] = Dn(hs[1]) + 60, ["button"] = "left", ["buttons"] = 1 });
        var mid = Sn((await Js(an, "annotateTest.state()"))["crop"]); await Key(an, "Escape", "Escape", 27); await Mouse(an, "mouseReleased", Dn(hs[0]) + 60, Dn(hs[1]) + 60);
        var esc1 = Sn((await Js(an, "annotateTest.state()"))["crop"]); await Key(an, "Escape", "Escape", 27); var esc2 = (await Js(an, "annotateTest.state()"))["crop"];
        Check("끄는 중 Esc는 크기 조절만 취소 · 한 번 더 Esc는 영역 취소", mid != "50,50,200,150" && esc1 == "50,50,200,150" && esc2 == null, $"{mid} → {esc1} → {esc2}");

        // ---- 플로팅 바 모양과 자리 ----
        await DragImg(an, 200, 150, 500, 350); await Wait(400); await Shot(an, "crop-bar");
        var au = await Js(an, Audit); Note("audit-crop", au);
        var bar = await Js(an, "(() => { const b = document.getElementById('cropbar'); return { names: [...b.querySelectorAll('.btn')].map(x => x.textContent).join(','), primary: [...b.querySelectorAll('.primary')].map(x => x.textContent).join(','), fills: [...b.querySelectorAll('[data-fill]')].map(x => x.dataset.tt).join(','), on: b.querySelector('[data-fill][aria-pressed=true]').dataset.fill, size: document.getElementById('cropSize').textContent }; })()");
        Check("플로팅 바: 남기기(주요 하나)·지우기·취소, 채움 투명·흰색·검정·선택색, 크기 표시", Sn(bar["names"]) == "남기기,지우기,취소" && Sn(bar["primary"]) == "남기기" && Sn(bar["fills"]) == "투명,흰색,검정,선택색" && Sn(bar["size"]) == "300 × 200", bar);
        Check("플로팅 바 열린 상태: 글자 명암비 4.5:1·아이콘 3:1 미달 0건", Dn(au["failCount"]) == 0 && au["iconFails"].AsArray().Count == 0, $"최저 {au["min"]}:1 · 아이콘 {au["iconMin"]}:1 {au["fails"]?.ToJsonString()} {au["iconFails"].ToJsonString()}");
        await HierCheck(an, "편집 창(자르기 바)", needPrimary: true);
        bool press = await ActiveDiffers(an, "#cropErase") && await ActiveDiffers(an, "#cropKeep"); Check("남기기·지우기 버튼 눌림 모양", press);
        var full0 = an.Size; var where = new List<string>();
        foreach (var size in new[] { full0, an.MinimumSize })
        {
            an.Size = size; await Wait(400);
            foreach (var (a, b, c, d) in new[] { (0, 0, 800, 500), (200, 150, 500, 350), (0, 0, 120, 90), (690, 410, 800, 500), (0, 200, 800, 260), (380, 0, 420, 500), (0, 380, 800, 500), (0, 0, 800, 120) })
            {
                await Js(an, "annotateTest.setTool('rect'); annotateTest.setTool('crop')"); await DragImg(an, a, b, c, d, 3); await Wait(60);
                var q = await Js(an, $$"""
                    (() => { const b = document.getElementById('cropbar').getBoundingClientRect(), s = document.getElementById('stage').getBoundingClientRect(), c = annotateTest.state().crop; if (!c) return '영역 없음'; const [x, y, w, h] = c.split(',').map(Number), why = [];
                      if (b.left < s.left || b.top < s.top || b.right > s.right || b.bottom > s.bottom) why.push('바가 잘림');
                      for (const [fx, fy] of [[0,0],[.5,0],[1,0],[1,.5],[1,1],[.5,1],[0,1],[0,.5]]) { const p = annotateTest.screen(x + w * fx, y + h * fy); if (document.elementFromPoint(p[0], p[1])?.id !== 'cv' && p[0] > s.left && p[0] < s.right && p[1] > s.top && p[1] < s.bottom) why.push('손잡이 가림 ' + fx + ',' + fy); }
                      return why.join(' '); })()
                    """);
                if (Sn(q) != "") where.Add($"{size.Width}×{size.Height} [{a},{b},{c},{d}] {q}");
            }
            await Shot(an, $"crop-bar-{size.Width}");
        }
        Check("플로팅 바가 창 안에 있고 손잡이를 안 가림(영역 8가지 × 창 크기 2가지)", where.Count == 0, string.Join(" / ", where));
        an.Size = full0; await Wait(400);

        // ---- 실제 버튼·키: 지우기(투명) → 화면 체커보드 → Ctrl+Z · 남기기 ----
        await Js(an, "annotateTest.setTool('rect'); annotateTest.setTool('crop')"); await DragImg(an, 200, 150, 500, 350);
        await RealClick(an, "[data-fill=white]"); await RealClick(an, "#cropErase"); var w1 = await Js(an, "(async () => { const p = await E.shot(); return [E.at(p, 300, 250), p.w, annotateTest.state().crop, JSON.parse(localStorage.getItem('capstudio-annotate-v1')).fill].join('|'); })()");
        await Key(an, "z", "KeyZ", 90, 2); var w2 = await Js(an, "E.shot().then(p => E.same(p, E.orig))");
        Check("흰색 선택 → [지우기] 실제 클릭, 채움 저장, Ctrl+Z 한 번에 원본", Sn(w1) == "255,255,255,255|800||white" && B(w2), $"{w1} {w2}");
        await DragImg(an, 200, 150, 500, 350); await RealClick(an, "[data-fill=none]"); await Key(an, "Delete", "Delete", 46); await Wait(200);
        var shot = await Shot(an, "crop-erased"); var hole = await Js(an, "E.shot().then(p => E.at(p, 300, 250))"); var ctr = await Js(an, "(() => { const p = annotateTest.screen(350, 250); return [p[0] * devicePixelRatio, p[1] * devicePixelRatio]; })()");
        var tones = new HashSet<string>(); using (var b = new Bitmap(shot)) for (int i = -20; i <= 20; i++) { var c = b.GetPixel((int)Dn(ctr[0]) + i, (int)Dn(ctr[1]) + 5); tones.Add($"{c.R:x2}{c.G:x2}{c.B:x2}"); }
        Check("Delete 키로 비우기: 내보내기 알파 0, 화면은 체커보드(1c1c1c·262626)", Sn(hole) == "0,0,0,0" && tones.SetEquals(new[] { "1c1c1c", "262626" }), $"{hole} {string.Join(",", tones)}");
        // 저장·복사·핀까지 투명이 남는가
        await Js(an, "document.getElementById('copy').click()"); await Until(() => Clip.Last == "image:800x500", 5000);
        int n0 = Directory.GetFiles(Store.CaptureFolder(), "*.png").Length; await Js(an, "__until(() => !document.getElementById('save').disabled, 5000)"); await Js(an, "document.getElementById('save').click()"); await Until(() => Directory.GetFiles(Store.CaptureFolder(), "*.png").Length == n0 + 1, 5000); await Wait(200);
        int alphaIn = -1, alphaOut = -1; using (var sb = new Bitmap(Newest(Store.CaptureFolder(), "*.png"))) { alphaIn = sb.GetPixel(300, 250).A; alphaOut = sb.GetPixel(100, 100).A; }
        Check("비운 그림 복사·저장: PNG 파일의 비운 자리 알파 0, 바깥 255", Clip.Last == "image:800x500" && alphaIn == 0 && alphaOut == 255, $"{Clip.Last} {alphaIn}/{alphaOut}");
        await Key(an, "z", "KeyZ", 90, 2); await DragImg(an, 200, 150, 500, 350); await Key(an, "Enter", "Enter", 13);
        var kept = await Js(an, "(async () => { const p = await E.shot(); let bad = 0; for (let y = 0; y < p.h; y++) for (let x = 0; x < p.w; x++) if (E.at(p, x, y) !== E.at(E.orig, x + 200, y + 150)) bad++; const r = { w: p.w, h: p.h, bad }; annotateTest.undo(); r.undo = E.same(await E.shot(), E.orig); return r; })()");
        Check("Enter = 남기기: 300×200, 픽셀 원본과 같음, 실행 취소", Dn(kept["w"]) == 300 && Dn(kept["h"]) == 200 && Dn(kept["bad"]) == 0 && B(kept["undo"]), kept);
        // 남긴 뒤에도 지운 자리가 도형에 붙어 있음
        r = await Js(an, """
            (async () => { const T = annotateTest; E.reset(); T.setColor('#ff3b30'); T.setWidth(10); T.draw('pen', 200, 200, 500, 200); T.draw('mosaic', 200, 250, 500, 330); T.erase(6, [350, 200], [350, 290]); const a = await E.shot(); T.draw('crop', 150, 150, 550, 350); const b = await E.shot(); let bad = 0;
              for (let y = 0; y < b.h; y++) for (let x = 0; x < b.w; x++) if (E.at(b, x, y) !== E.at(a, x + 150, y + 150)) bad++; T.undo(); return { bad, undo: E.same(await E.shot(), a) }; })()
            """);
        Check("지운 뒤 남기기: 지운 자리·모자이크가 어긋나지 않음(다른 픽셀 0)", Dn(r["bad"]) == 0 && B(r["undo"]), r);

        // ---- 실제 마우스 지우개 · 원형 커서 ----
        await Js(an, "E.reset(); annotateTest.setColor('#ff3b30'); annotateTest.setWidth(10); annotateTest.draw('rect', 200, 150, 500, 350)");
        await RealClick(an, "[data-tool=eraser]"); await RealClick(an, "[data-w='6']");
        var ring = new List<string>();
        foreach (var (wd, dia) in new[] { (2, 12), (4, 24), (6, 40), (10, 64) })
        {
            await Js(an, $"annotateTest.setWidth({wd})"); var p = await Js(an, "annotateTest.screen(350, 250)"); await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(p[0]), ["y"] = Dn(p[1]), ["button"] = "none" }); await Wait(120);
            // 캔버스에서 커서 가운데부터 바깥으로 가며 원본 화면과 달라지는 자리(원 테두리)의 반지름
            var rad = await Js(an, "(async () => { const cv = document.getElementById('cv'), d = devicePixelRatio, b = cv.getBoundingClientRect(), p = annotateTest.screen(350, 250), read = () => cv.getContext('2d').getImageData(0, 0, cv.width, cv.height).data, a = read().slice(), w = cv.width; cv.dispatchEvent(new PointerEvent('pointerleave')); await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))); const c = read(), cx = p[0] - b.left, cy = p[1] - b.top; let lo = 1e9, hi = 0; for (let y = 0; y < cv.height; y++) for (let x = 0; x < w; x++) { const i = (y * w + x) * 4; if (Math.abs(a[i] - c[i]) + Math.abs(a[i + 1] - c[i + 1]) + Math.abs(a[i + 2] - c[i + 2]) > 24) { const r = Math.hypot((x + .5) / d - cx, (y + .5) / d - cy); lo = Math.min(lo, r); hi = Math.max(hi, r); } } return [lo, hi, p[2]]; })()");
            double R = dia / 2.0 * Dn(rad[2]); if (Math.Abs((Dn(rad[0]) + Dn(rad[1])) / 2 - R) > 1.5 || Dn(rad[1]) - Dn(rad[0]) > 6) ring.Add($"두께 {wd}: 반지름 {Dn(rad[0]):F1}~{Dn(rad[1]):F1}, 기대 {R:F1}");
        }
        Check("지우개 원형 커서: 두께 4단계가 지름 12·24·40·64px(배율 반영)", ring.Count == 0, string.Join(" / ", ring));
        await Js(an, "annotateTest.setWidth(6)"); var e0 = await Js(an, "annotateTest.screen(350, 120)"); var e1 = await Js(an, "annotateTest.screen(350, 190)");
        await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(e0[0]), ["y"] = Dn(e0[1]), ["button"] = "none" }); await Mouse(an, "mousePressed", Dn(e0[0]), Dn(e0[1]));
        for (int i = 1; i <= 8; i++) await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(e0[0]) + (Dn(e1[0]) - Dn(e0[0])) * i / 8, ["y"] = Dn(e0[1]) + (Dn(e1[1]) - Dn(e0[1])) * i / 8, ["button"] = "left", ["buttons"] = 1 });
        await Wait(150); await Shot(an, "eraser-live");
        // 놓기 전 화면에서도 이미 지워져 보임
        const string AtScreen = "(() => { const cv = document.getElementById('cv'), d = devicePixelRatio, b = cv.getBoundingClientRect(), g = cv.getContext('2d'), at = (x, y) => { const p = annotateTest.screen(x, y); return [...g.getImageData(Math.round((p[0] - b.left) * d), Math.round((p[1] - b.top) * d), 1, 1).data].slice(0, 3).join(','); }; return { hole: at(345, 150), ink: at(250, 150), n: annotateTest.state().canRedo }; })()";
        var live = await Js(an, AtScreen); await Mouse(an, "mouseReleased", Dn(e1[0]), Dn(e1[1])); await Wait(150); var done = await Js(an, AtScreen);
        Check("실제 끌기: 놓기 전부터 화면에서 지워져 보이고, 놓은 뒤에도 같음", Sn(live["hole"]) != "255,59,48" && Sn(live["ink"]) == "255,59,48" && Sn(done["hole"]) == Sn(live["hole"]) && Sn(done["ink"]) == "255,59,48", $"{live.ToJsonString()} {done.ToJsonString()}");
        await Shot(an, "eraser-done"); await Key(an, "z", "KeyZ", 90, 2);
        var un = await Js(an, AtScreen); Check("지우개 Ctrl+Z 한 번에 복원", Sn(un["hole"]) == "255,59,48", un);
        an.Close(); await Until(() => App.Find("annotate") == null, 4000);

        // ---- 마지막 도구·채움 기억 ----
        an = await OpenReady("annotate", img); await Js(an, "annotateTest.ready"); st = await Js(an, "annotateTest.state()");
        Check("다시 열어도 지우개·채움 선택 유지", Sn(st["tool"]) == "eraser" && Sn(st["fill"]) == "none", st);
        an.Close(); await Until(() => App.Find("annotate") == null, 4000);
        // 클립보드에 넣을 묶음 자체(실제 클립보드 왕복은 clipboard 시험)
        using (var h = HoleBmp()) PngCheck("넣을 데이터", Clip.PngData(h, Imaging.ToPng(h), out _), h);
        // 옅게 비치는 그림(알파 40%) 위 모자이크·블러: 조각이 불투명해 원본이 안 비침
        using (var h = new Bitmap(400, 300, System.Drawing.Imaging.PixelFormat.Format32bppArgb)) { using (var g = Graphics.FromImage(h)) { g.Clear(Color.FromArgb(102, 255, 0, 0)); using var k = new SolidBrush(Color.FromArgb(102, 0, 0, 255)); for (int x = 0; x < 400; x += 8) g.FillRectangle(k, x, 0, 4, 300); } h.Save(img, System.Drawing.Imaging.ImageFormat.Png); }
        an = await OpenReady("annotate", img); var soft = await Js(an, EraseJs);
        r = await Js(an, "(async () => { const T = annotateTest; T.setWidth(10); T.draw('mosaic', 40, 40, 160, 160); T.draw('blur', 220, 40, 340, 160); const p = await E.shot(); let thin = 0; for (let y = 40; y < 160; y++) for (const x0 of [40, 220]) for (let x = x0; x < x0 + 120; x++) if (p.d[(y * p.w + x) * 4 + 3] !== 255) thin++; return { thin, out: E.at(p, 6, 10) }; })()");
        Check("옅게 비치는 자리의 모자이크·블러는 다 가림(비치는 픽셀 0)", Dn(r["thin"]) == 0 && Sn(r["out"]).EndsWith(",102"), r);
        an.Close(); await Until(() => App.Find("annotate") == null, 4000);
        await EraseSpeed();
    }

    /// <summary>큰 그림(5120×1440)에 도형 30개·모자이크 4개·지운 획 150개가 있을 때 지우개 끌기 프레임 간격과 놓을 때 걸리는 시간</summary>
    static async Task EraseSpeed()
    {
        var img = Path.Combine(Store.DataDir, "history", "cap-wide.png"); using (var b = PatternForm.Make(5120, 1440)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        var an = await OpenReady("annotate", img); await Js(an, "annotateTest.ready");
        var r = await Js(an, """
            (async () => { const T = annotateTest, raf = () => new Promise(r => requestAnimationFrame(r)); T.setWidth(10);
              for (let i = 0; i < 10; i++) { T.draw('rect', 100 + i * 60, 80 + i * 20, 4900 - i * 60, 1350 - i * 20); T.draw('pen', 100, 100 + i * 120, 5000, 140 + i * 110); T.draw('arrow', 200 + i * 400, 200, 500 + i * 400, 1200); }
              for (let i = 0; i < 4; i++) T.draw(i % 2 ? 'blur' : 'mosaic', 200 + i * 1200, 300, 1200 + i * 1200, 1100);
              const zig = k => { const a = []; for (let j = 0; j <= 60; j++) a.push([200 + (k * 97 % 1000) + j * 60, 200 + (k * 53 % 900) + (j % 2 ? 60 : 0)]); return a; };
              const rel = []; for (let k = 0; k < 150; k++) { const t = performance.now(); T.erase(6, ...zig(k)); rel.push(performance.now() - t); }
              await raf(); await raf(); const cv = document.getElementById('cv'), P = (t, x, y, b) => { const p = T.screen(x, y); cv.dispatchEvent(new PointerEvent(t, { bubbles: true, pointerId: 1, pointerType: 'mouse', clientX: p[0], clientY: p[1], button: t === 'pointermove' ? -1 : 0, buttons: b })); };
              P('pointerdown', 300, 700, 1); const gaps = []; let last = performance.now(); for (let i = 0; i < 90; i++) { P('pointermove', 300 + i * 50, 700 + 200 * Math.sin(i / 6), 1); await raf(); const n = performance.now(); gaps.push(n - last); last = n; }
              const t = performance.now(); P('pointerup', 4800, 700, 0); const up = performance.now() - t; const s = T.state(), q = [...gaps].sort((a, b) => a - b), rq = [...rel].sort((a, b) => a - b);
              return { shapes: s.shapes, patches: s.patches, avg: gaps.reduce((a, b) => a + b) / gaps.length, p95: q[Math.ceil(q.length * .95) - 1], max: q[q.length - 1], up, relMax: rq[rq.length - 1], relAvg: rel.reduce((a, b) => a + b) / rel.length }; })()
            """);
        Note("eraseSpeed", r); await Shot(an, "eraser-wide");
        Check("큰 그림 지우개 끌기: 프레임 간격 평균 17ms·p95 34ms 이하, 놓을 때 200ms 이하", Dn(r["avg"]) <= 17 && Dn(r["p95"]) <= 34 && Dn(r["up"]) <= 200 && Dn(r["relMax"]) <= 200, r);
        an.Close();
    }

    /// <summary>투명한 자리가 있는 그림 복사: "PNG" 형식에 투명이 남고, 비트맵 형식은 흰 바탕(clipboard 시험 안에서만 부름)</summary>
    static async Task ClipPng() { using var hole = HoleBmp(); Clip.SetImage(hole, Imaging.ToPng(hole)); await Wait(100); PngCheck("클립보드", Clipboard.GetDataObject(), hole); }
    static Bitmap HoleBmp()
    {
        using var bmp = PatternForm.Make(120, 80); var hole = new Bitmap(120, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(hole)) { g.DrawImage(bmp, new Rectangle(0, 0, 120, 80)); g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; using var no = new SolidBrush(Color.Transparent); g.FillRectangle(no, 30, 20, 40, 30); }
        return hole;
    }
    static void PngCheck(string where, IDataObject d, Bitmap hole)
    {
        int a = -1, a2 = -1; Size sz = Size.Empty; Color white = Color.Empty, keep = Color.Empty;
        if (d?.GetData("PNG", false) is MemoryStream ms) using (var p = new Bitmap(ms)) { sz = p.Size; a = p.GetPixel(50, 35).A; a2 = p.GetPixel(5, 5).A; }
        using (var f = d?.GetData(DataFormats.Bitmap, true) as Bitmap) if (f != null) { white = f.GetPixel(50, 35); keep = f.GetPixel(5, 5); }
        var src = hole.GetPixel(5, 5);
        Check($"투명 그림 복사({where}): PNG 형식 알파 0 유지 · 비트맵 형식은 흰 바탕", sz == new Size(120, 80) && a == 0 && a2 == 255 && white.R == 255 && white.G == 255 && white.B == 255 && keep.R == src.R && keep.G == src.G && keep.B == src.B, $"PNG {sz} 알파 {a}/{a2} · 비트맵 {white} {keep} · 형식 {string.Join(",", d?.GetFormats(false) ?? Array.Empty<string>())}");
    }
}
