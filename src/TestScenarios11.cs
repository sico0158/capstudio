using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 11(2026-12-28 Head 항목 840): 편집 창 우클릭 드래그 패닝 + 확대 해상도·선명도(HiDPI 1:1 · WebGL2 Anti-Ringing Catmull-Rom + CAS · 800%+ Sharp Pixel)
static partial class TestRunner
{
    static Bitmap MakeTextSample(int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(0x18, 0x18, 0x18));
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var card = new SolidBrush(Color.FromArgb(0x24, 0x24, 0x24));
        using var border = new Pen(Color.FromArgb(0x4a, 0x4a, 0x4a));
        g.FillRectangle(card, 16, 16, w - 32, 48);
        g.DrawRectangle(border, 16, 16, w - 33, 47);
        using var f1 = Ui.Font(14, strong: true);
        using var f2 = Ui.Font(12);
        using var fg = new SolidBrush(Color.FromArgb(0xf2, 0xf2, 0xf2));
        using var dk = new SolidBrush(Color.FromArgb(0x11, 0x11, 0x11));
        g.DrawString("CapStudio 캡처 확대 선명도 점검 (14px)", f1, fg, 28, 30);
        g.FillRectangle(Brushes.White, 16, 76, w - 32, 120);
        g.DrawString("가나다라마바사 아자차카타파하 1234567890 ABCDEFG abcdefg", f2, dk, 26, 90);
        g.DrawString("우클릭 드래그 패닝 · 150% / 205% / 300% / 400% 확대 가독성", f2, dk, 26, 118);
        g.DrawString("Thin 1px lines, diagonal edges, and UI icons clarity test", f2, dk, 26, 146);
        using var blue = new Pen(Color.FromArgb(0x0a, 0x84, 0xff), 1f);
        g.DrawLine(blue, 24, 220, 260, 320);
        g.DrawLine(blue, 260, 220, 24, 320);
        using var red = new Pen(Color.FromArgb(0xff, 0x3b, 0x30), 2f);
        g.DrawEllipse(red, 300, 220, 96, 96);
        using var green = new SolidBrush(Color.FromArgb(0x34, 0xc7, 0x59));
        g.FillRectangle(green, 430, 232, 120, 56);
        g.DrawString("저장 OK", f1, dk, 460, 250);
        return bmp;
    }

    static async Task MouseBtn(EditorForm f, string type, string button, int buttons, double x, double y) =>
        await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = button, ["buttons"] = buttons, ["clickCount"] = type == "mouseMoved" ? 0 : 1 });

    static async Task PanDrag(EditorForm f, string button, int buttons, double x0, double y0, double dx, double dy, int steps = 8)
    {
        await MouseBtn(f, "mouseMoved", "none", 0, x0, y0);
        await MouseBtn(f, "mousePressed", button, buttons, x0, y0);
        for (int i = 1; i <= steps; i++)
            await MouseBtn(f, "mouseMoved", button, buttons, x0 + dx * i / steps, y0 + dy * i / steps);
        await MouseBtn(f, "mouseReleased", button, 0, x0 + dx, y0 + dy);
        await Wait(80);
    }

    static async Task PanZoom()
    {
        UseTestFolders();
        var img = Path.Combine(Store.DataDir, "history", "cap-panzoom.png");
        Directory.CreateDirectory(Path.GetDirectoryName(img));
        using (var b = MakeTextSample(640, 380)) b.Save(img, ImageFormat.Png);

        var an = await OpenReady("annotate", img);
        await Js(an, "annotateTest.ready");
        await Wait(150);

        // ---- 1. 툴팁 안내 확인 ----
        var tip = Sn(await Js(an, "document.querySelector('#zoom + .info')?.dataset.tip || ''"));
        Check("확대 ⓘ 안내에 우클릭 드래그 이동 포함", tip.Contains("우클릭"), tip);

        // ---- 2. 기본 100% 정확 1:1 렌더링(서브픽셀 블러 0) ----
        var v0 = await Js(an, "annotateTest.viewState()");
        var exactDiff = await Js(an, """
            (async () => {
              await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
              const cv = document.getElementById('cv'), g = cv.getContext('2d'), v = annotateTest.viewState();
              const d = v.dpr, x0 = Math.round(v.rx * d), y0 = Math.round(v.ry * d);
              const exp = await createImageBitmap(await annotateTest.exportBlob());
              const t = document.createElement('canvas'); t.width = exp.width; t.height = exp.height;
              const tg = t.getContext('2d'); tg.drawImage(exp, 0, 0);
              const a = tg.getImageData(0, 0, exp.width, exp.height).data;
              const b = g.getImageData(x0, y0, exp.width, exp.height).data;
              let diff = 0;
              for (let i = 0; i < a.length; i += 4) if (a[i] !== b[i] || a[i+1] !== b[i+1] || a[i+2] !== b[i+2]) diff++;
              return { diff, mode: v.mode, zoom: document.getElementById('zoom').textContent, phys: v.physScale };
            })()
            """);
        Check("기본 100% 열림: 물리 1:1 정확 렌더(픽셀 차이 0)", Sn(exactDiff["mode"]) == "exact" && Dn(exactDiff["diff"]) == 0 && Sn(exactDiff["zoom"]) == "100%", exactDiff);

        // ---- 3. 우클릭 드래그 패닝: 커서·1:1 추종(100%/200%/400%)·편집/선택/자르기/텍스트 보존·컨텍스트 메뉴 차단 ----
        var ctr = await Js(an, "(() => { const r = document.getElementById('cv').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; })()");
        double cx = Dn(ctr[0]), cy = Dn(ctr[1]);

        // 3-1. 커서 피드백 및 100% / 200% / 400% 배율 1:1 이동 정밀도
        var panErr = new List<string>();
        foreach (var sc in new[] { 1.0, 2.0, 4.0 })
        {
            await Js(an, $"annotateTest.setZoom({sc.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
            await Wait(80);
            var before = await Js(an, "annotateTest.viewState()");
            await MouseBtn(an, "mouseMoved", "none", 0, cx, cy);
            await MouseBtn(an, "mousePressed", "right", 2, cx, cy);
            await Wait(40);
            var mid = await Js(an, "annotateTest.viewState()");
            await MouseBtn(an, "mouseMoved", "right", 2, cx + 80, cy - 50);
            await MouseBtn(an, "mouseMoved", "right", 2, cx + 140, cy - 90);
            await MouseBtn(an, "mouseReleased", "right", 0, cx + 140, cy - 90);
            await Wait(80);
            var after = await Js(an, "annotateTest.viewState()");
            double gotDx = Dn(after["tx"]) - Dn(before["tx"]), gotDy = Dn(after["ty"]) - Dn(before["ty"]);
            if (!B(mid["panning"]) || Sn(mid["cursor"]) != "grabbing" || B(after["panning"]) || Sn(after["cursor"]) == "grabbing"
                || Math.Abs(gotDx - 140) > 1.0 || Math.Abs(gotDy - (-90)) > 1.0)
                panErr.Add($"{sc * 100}%: dx={gotDx:F1} dy={gotDy:F1} cur={Sn(mid["cursor"])}->{Sn(after["cursor"])}");
        }
        Check("우클릭 드래그 패닝: 100%·200%·400% 배율 모두 포인터 1:1 추종(±1px) + grabbing 커서 전환·복원", panErr.Count == 0, string.Join(" / ", panErr));

        // 3-2. 컨텍스트 메뉴 차단(캔버스·우클릭 떼기 직후 툴바) + 텍스트 입력 칸(.ted)은 유지
        var ctxRes = await Js(an, """
            (() => {
              const fire = el => { const e = new MouseEvent('contextmenu', { bubbles: true, cancelable: true, button: 2 }); el.dispatchEvent(e); return e.defaultPrevented; };
              const onCv = fire(document.getElementById('cv'));
              const onStage = fire(document.getElementById('stage'));
              const onBarAfterPan = fire(document.getElementById('bar')); // 방금 우클릭 패닝 직후라 suppressCtx 활성
              return { onCv, onStage, onBarAfterPan };
            })()
            """);
        await Wait(450); // suppressCtx(400ms) 만료 뒤 텍스트 입력 칸 우클릭은 정상 허용되는지 확인
        await Js(an, "annotateTest.fit(); annotateTest.setTool('text');");
        var tpCtx = await Js(an, "annotateTest.screen(200, 140)");
        await Mouse(an, "mousePressed", Dn(tpCtx[0]), Dn(tpCtx[1]));
        await Mouse(an, "mouseReleased", Dn(tpCtx[0]), Dn(tpCtx[1]));
        await Wait(60);
        bool tedAllowed = !B(await Js(an, "(() => { const el = document.querySelector('.ted'); if (!el) return true; const e = new MouseEvent('contextmenu', { bubbles: true, cancelable: true, button: 2 }); el.dispatchEvent(e); return e.defaultPrevented; })()"));
        await Key(an, "Escape", "Escape", 27);
        Check("우클릭 컨텍스트 메뉴 차단(캔버스·스테이지·우클릭 드래그 직후) + 텍스트 입력 칸은 허용", B(ctxRes["onCv"]) && B(ctxRes["onStage"]) && B(ctxRes["onBarAfterPan"]) && tedAllowed, $"{ctxRes.ToJsonString()} tedAllowed={tedAllowed}");

        // 3-3. 부작용 없음: 도형·실행취소·자동복사 미발동, 선택 도형·자르기 영역·텍스트 입력 유지, 좌클릭 그리기 중 우클릭 무시
        await Js(an, "annotateTest.fit(); annotateTest.setColor('#ff3b30'); annotateTest.setWidth(6); annotateTest.draw('rect', 80, 80, 240, 180); annotateTest.pick(80, 130);");
        await Wait(100);
        int editBefore = (int)Dn(await Js(an, "annotateTest.auto.edit"));
        int selBefore = (int)Dn(await Js(an, "annotateTest.state().selected"));
        await PanDrag(an, "right", 2, cx, cy, 70, 40);
        int editAfter = (int)Dn(await Js(an, "annotateTest.auto.edit"));
        int selAfter = (int)Dn(await Js(an, "annotateTest.state().selected"));
        Check("우클릭 패닝 시 의도치 않은 그리기·선택 해제·자동 복사 미발동", editBefore == editAfter && selBefore == 0 && selAfter == 0, $"edit {editBefore}->{editAfter}, sel {selBefore}->{selAfter}");

        // 자르기 영역 유지 + cropbar가 패닝을 따라감
        await Js(an, "annotateTest.fit(); annotateTest.setTool('crop');");
        await DragImg(an, 120, 90, 420, 260);
        var crop0 = Sn((await Js(an, "annotateTest.state()"))["crop"]);
        var bar0 = await Js(an, "(() => { const r = document.getElementById('cropbar').getBoundingClientRect(); return [r.left, r.top]; })()");
        await PanDrag(an, "right", 2, cx, cy, 90, -40);
        var crop1 = Sn((await Js(an, "annotateTest.state()"))["crop"]);
        var bar1 = await Js(an, "(() => { const r = document.getElementById('cropbar').getBoundingClientRect(); return [r.left, r.top]; })()");
        Check("자르기 영역 활성 중 우클릭 패닝: 영역 유지 + 자르기 바 추종", crop0 == "120,90,300,170" && crop1 == crop0 && (Math.Abs(Dn(bar1[0]) - Dn(bar0[0])) > 10 || Math.Abs(Dn(bar1[1]) - Dn(bar0[1])) > 10), $"{crop0}->{crop1}");
        await Key(an, "Escape", "Escape", 27);

        // 텍스트 입력(.ted) 유지 + 우클릭 패닝 시 위치 추종
        await Js(an, "annotateTest.fit(); annotateTest.setTool('text');");
        var tp = await Js(an, "annotateTest.screen(200, 140)");
        await Mouse(an, "mousePressed", Dn(tp[0]), Dn(tp[1]));
        await Mouse(an, "mouseReleased", Dn(tp[0]), Dn(tp[1]));
        await Cdp(an, "Input.insertText", new JsonObject { ["text"] = "패닝유지" });
        await Wait(60);
        var ed0 = await Js(an, "(() => { const el = document.querySelector('.ted'); return el ? { v: el.value, l: parseFloat(el.style.left), t: parseFloat(el.style.top) } : null; })()");
        await PanDrag(an, "right", 2, cx + 100, cy + 80, -60, 45);
        var ed1 = await Js(an, "(() => { const el = document.querySelector('.ted'); return el ? { v: el.value, l: parseFloat(el.style.left), t: parseFloat(el.style.top) } : null; })()");
        Check("텍스트 입력 중 우클릭 패닝: 입력 취소·확정 없이 유지 + 입력 칸 이동", ed0 != null && ed1 != null && Sn(ed1["v"]) == "패닝유지" && Math.Abs((Dn(ed1["l"]) - Dn(ed0["l"])) - (-60)) <= 1.5 && Math.Abs((Dn(ed1["t"]) - Dn(ed0["t"])) - 45) <= 1.5, $"{ed0} -> {ed1}");
        await Key(an, "Escape", "Escape", 27);

        // 좌클릭 그리기 도중 우클릭 눌러도 진행 중인 그리기가 깨지지 않음
        await Js(an, "annotateTest.fit(); annotateTest.setTool('rect');");
        int sh0 = (int)Dn(await Js(an, "annotateTest.state().shapes"));
        var d0 = await Js(an, "annotateTest.screen(100, 100)");
        var d1 = await Js(an, "annotateTest.screen(260, 220)");
        await MouseBtn(an, "mousePressed", "left", 1, Dn(d0[0]), Dn(d0[1]));
        await MouseBtn(an, "mouseMoved", "left", 1, (Dn(d0[0]) + Dn(d1[0])) / 2, (Dn(d0[1]) + Dn(d1[1])) / 2);
        await MouseBtn(an, "mousePressed", "right", 3, (Dn(d0[0]) + Dn(d1[0])) / 2, (Dn(d0[1]) + Dn(d1[1])) / 2);
        await MouseBtn(an, "mouseReleased", "right", 1, (Dn(d0[0]) + Dn(d1[0])) / 2, (Dn(d0[1]) + Dn(d1[1])) / 2);
        await MouseBtn(an, "mouseMoved", "left", 1, Dn(d1[0]), Dn(d1[1]));
        await MouseBtn(an, "mouseReleased", "left", 0, Dn(d1[0]), Dn(d1[1]));
        await Wait(60);
        int sh1 = (int)Dn(await Js(an, "annotateTest.state().shapes"));
        Check("좌클릭 그리기 중 우클릭 무시: 진행 중인 도형 정상 완성", sh1 == sh0 + 1, $"{sh0}->{sh1}");
        await Js(an, "while (annotateTest.state().canUndo) annotateTest.undo();");

        // 3-4. 안전 범위 제한 + 경계 반전 시 데드존 없음
        await Js(an, "annotateTest.setZoom(3.0);"); await Wait(80);
        var boundOk = true; var boundInfo = new List<string>();
        foreach (var (name, dx, dy) in new[] { ("왼쪽 끝", -6000, 0), ("오른쪽 끝", 6000, 0), ("위 끝", 0, -6000), ("아래 끝", 0, 6000) })
        {
            await PanDrag(an, "right", 2, cx, cy, dx, dy, 4);
            var st = await Js(an, "(() => { const v = annotateTest.viewState(), s = document.getElementById('stage'), iw = 640 * v.scale, ih = 380 * v.scale; const ox = Math.min(s.clientWidth, v.tx + iw) - Math.max(0, v.tx), oy = Math.min(s.clientHeight, v.ty + ih) - Math.max(0, v.ty); return { ox, oy, tx: v.tx, ty: v.ty }; })()");
            if (Dn(st["ox"]) < 63 || Dn(st["oy"]) < 63) { boundOk = false; boundInfo.Add($"{name}: {st.ToJsonString()}"); }
        }
        // 경계(아래 끝)에서 반대로 30px 드래그하면 즉시 30px 이동(데드존 0)
        var atWall = await Js(an, "annotateTest.viewState()");
        await MouseBtn(an, "mousePressed", "right", 2, cx, cy);
        await MouseBtn(an, "mouseMoved", "right", 2, cx, cy + 500); // 벽을 더 밀고
        await MouseBtn(an, "mouseMoved", "right", 2, cx, cy + 470); // 바로 30px 되돌림
        await MouseBtn(an, "mouseReleased", "right", 0, cx, cy + 470);
        await Wait(60);
        var pulled = await Js(an, "annotateTest.viewState()");
        double pullDy = Dn(pulled["ty"]) - Dn(atWall["ty"]);
        Check("화면 밖 이탈 방지(최소 64px 유지) + 경계 반전 즉시 반응(데드존 0)", boundOk && Math.Abs(pullDy - (-30)) <= 1.5, $"pullDy={pullDy:F1} {string.Join(" ", boundInfo)}");

        // 3-5. Space 드래그 · 가운데 버튼 드래그 · 휠 줌(패닝 중 포함) · 화면 맞춤 호환
        await Js(an, "annotateTest.fit(); annotateTest.setZoom(2.0);"); await Wait(60);
        var m0 = await Js(an, "annotateTest.viewState()");
        await PanDrag(an, "middle", 4, cx, cy, 45, -35);
        var m1 = await Js(an, "annotateTest.viewState()");
        await Cdp(an, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "rawKeyDown", ["key"] = " ", ["code"] = "Space", ["windowsVirtualKeyCode"] = 32 });
        await PanDrag(an, "left", 1, cx, cy, -30, 25);
        await Cdp(an, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyUp", ["key"] = " ", ["code"] = "Space", ["windowsVirtualKeyCode"] = 32 });
        var m2 = await Js(an, "annotateTest.viewState()");
        // 패닝 중 휠 줌 후 이어서 드래그 시 좌표 튐 없음
        await MouseBtn(an, "mousePressed", "right", 2, cx, cy);
        await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseWheel", ["x"] = cx, ["y"] = cy, ["deltaX"] = 0, ["deltaY"] = -120 });
        await Wait(40);
        var wz0 = await Js(an, "annotateTest.viewState()");
        await MouseBtn(an, "mouseMoved", "right", 2, cx + 25, cy + 15);
        await MouseBtn(an, "mouseReleased", "right", 0, cx + 25, cy + 15);
        await Wait(60);
        var wz1 = await Js(an, "annotateTest.viewState()");
        await RealClick(an, "#zoom"); await Wait(60);
        var fitted = await Js(an, "annotateTest.viewState()");
        Check("기존 가운데 버튼·Space 드래그·패닝 중 휠 줌·화면 맞춤 호환",
            Math.Abs((Dn(m1["tx"]) - Dn(m0["tx"])) - 45) <= 1.5 && Math.Abs((Dn(m2["tx"]) - Dn(m1["tx"])) - (-30)) <= 1.5
            && Math.Abs((Dn(wz1["tx"]) - Dn(wz0["tx"])) - 25) <= 1.5 && B(fitted["auto"]),
            $"mid={Dn(m1["tx"]) - Dn(m0["tx"]):F1} space={Dn(m2["tx"]) - Dn(m1["tx"]):F1} wheelPan={Dn(wz1["tx"]) - Dn(wz0["tx"]):F1} auto={fitted["auto"]}");

        // 3-6. 다중 버튼(우클릭→좌클릭→우클릭 뗌) 시 패닝 정상 종료 + 정밀 터치패드 소폭 휠(deltaY=-8)로 100% 정상 탈출
        await Js(an, "annotateTest.fit();"); await Wait(40);
        await MouseBtn(an, "mousePressed", "right", 2, cx, cy);
        await MouseBtn(an, "mouseMoved", "none", 1, cx + 20, cy); // 우클릭 떼고 좌클릭만 남은 상태
        bool multiEnded = !B((await Js(an, "annotateTest.viewState()"))["panning"]);
        await MouseBtn(an, "mouseReleased", "left", 0, cx + 20, cy);
        await Js(an, "annotateTest.fit();"); await Wait(40);
        for (int i = 0; i < 15; i++)
            await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseWheel", ["x"] = cx, ["y"] = cy, ["deltaX"] = 0, ["deltaY"] = -8 });
        await Wait(60);
        double fineZoom = Dn((await Js(an, "annotateTest.viewState()"))["physScale"]);
        Check("다중 버튼 동시 입력 시 패닝 정상 종료 + 소폭 휠(deltaY=-8×15) 100% 정상 탈출", multiEnded && fineZoom >= 1.15, $"multiEnded={multiEnded} fineZoom={fineZoom:F3}");

        // ---- 4. 확대 선명도 정량 측정 (205% · 300% WebGL2 Anti-Ring Catmull-Rom + CAS vs Canvas2D High, 800% Sharp Pixel) ----
        // 먼저 투명 비운 자리 하나를 만들어 투명 경계에 검은 테두리(fringe)가 없는지도 함께 본다
        await Js(an, "annotateTest.cropErase(450, 90, 560, 170, 'none');");
        await Wait(80);
        var qRes = await Js(an, """
            (async () => {
              const raf2 = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
              const cv = document.getElementById('cv'), g = cv.getContext('2d');
              const acutance = (data, w, h) => {
                const lum = (x, y) => { const i = (y * w + x) * 4; return 0.299*data[i] + 0.587*data[i+1] + 0.114*data[i+2]; };
                let s = 0, n = 0;
                for (let y = 1; y < h - 1; y++) for (let x = 1; x < w - 1; x++) {
                  const gx = -lum(x-1,y-1)-2*lum(x-1,y)-lum(x-1,y+1)+lum(x+1,y-1)+2*lum(x+1,y)+lum(x+1,y+1);
                  const gy = -lum(x-1,y-1)-2*lum(x,y-1)-lum(x+1,y-1)+lum(x-1,y+1)+2*lum(x,y+1)+lum(x+1,y+1);
                  const m = Math.hypot(gx, gy); if (m > 30) { s += m; n++; }
                }
                return n ? s / n : 0;
              };
              const expBmp = await createImageBitmap(await annotateTest.exportBlob());
              const out = {};
              for (const sc of [2.05, 3.0]) {
                annotateTest.fit(); annotateTest.setZoom(sc);
                await raf2();
                const v = annotateTest.viewState(), d = v.dpr;
                // 텍스트 영역 (20, 80, 260, 100)을 캔버스에서 읽기
                const x0 = Math.max(0, Math.round((20 * v.scale + v.rx) * d));
                const y0 = Math.max(0, Math.round((80 * v.scale + v.ry) * d));
                const rw = Math.min(cv.width - x0, Math.round(260 * sc));
                const rh = Math.min(cv.height - y0, Math.round(100 * sc));
                const got = g.getImageData(x0, y0, rw, rh).data;
                // 동일 영역을 기존 Canvas2D High 보간으로 그린 기준선
                const ref = document.createElement('canvas'); ref.width = rw; ref.height = rh;
                const rg = ref.getContext('2d'); rg.imageSmoothingEnabled = true; rg.imageSmoothingQuality = 'high';
                rg.drawImage(expBmp, 20, 80, 260, 100, 0, 0, rw, rh);
                const refData = rg.getImageData(0, 0, rw, rh).data;
                const acGot = acutance(got, rw, rh), acRef = acutance(refData, rw, rh);
                // 투명 구멍(450..560, 90..170) 바로 경계(x=448..452)를 1화면픽셀씩 스캔해 검은 프린지(체커보드 28 미만) 없는지 확인
                const bx0 = Math.round((448 * v.scale + v.rx) * d), bx1 = Math.round((452 * v.scale + v.rx) * d), fy = Math.round((130 * v.scale + v.ry) * d);
                let minEdgeR = 255, nonMono = 0, prevR = 255;
                if (fy >= 0 && fy < cv.height) for (let bx = Math.max(0, bx0); bx <= Math.min(cv.width - 1, bx1); bx++) {
                  const r = g.getImageData(bx, fy, 1, 1).data[0];
                  if (r < minEdgeR) minEdgeR = r;
                  if (r > prevR + 12) nonMono++; // 체커보드(28/38) 차이는 10이므로 12 이상 반등 시 링잉/프린지
                  prevR = r;
                }
                out[String(sc)] = { mode: v.mode, got: +acGot.toFixed(1), ref: +acRef.toFixed(1), gainPct: +((acGot / acRef - 1) * 100).toFixed(1), minEdgeR, nonMono };
              }
              // 800% Sharp Pixel 실측: 원본 검은 글자 픽셀(darkX, darkY)을 중심으로 800% 확대한 뒤 8x8 블록 중심 4곳(±2px)이 2x2 블러·0.5px 오프셋 없이 정확히 원본 RGB인지 확인
              const srcC = document.createElement('canvas'); srcC.width = expBmp.width; srcC.height = expBmp.height;
              const srcG = srcC.getContext('2d'); srcG.drawImage(expBmp, 0, 0);
              const readSrc = (x, y) => [...srcG.getImageData(x, y, 1, 1).data].slice(0, 3);
              let darkX = -1, darkY = -1, darkLum = 999, darkRgb = null;
              for (let y = 140; y <= 170; y++) for (let x = 260; x <= 380; x++) {
                const rgb = readSrc(x, y), l = rgb[0] + rgb[1] + rgb[2];
                if (l < darkLum) { darkLum = l; darkX = x; darkY = y; darkRgb = rgb; }
              }
              annotateTest.fit();
              const cvR = cv.getBoundingClientRect(), pt0 = annotateTest.screen(darkX + 0.5, darkY + 0.5);
              annotateTest.setZoom(8.0, pt0[0] - cvR.left, pt0[1] - cvR.top);
              await raf2();
              const v8 = annotateTest.viewState(), d8 = v8.dpr;
              const sx8 = Math.round(((darkX + 0.5) * v8.scale + v8.rx) * d8), sy8 = Math.round(((darkY + 0.5) * v8.scale + v8.ry) * d8);
              let maxErr8 = 999, got8 = [-1, -1, -1];
              if (sx8 >= 2 && sx8 < cv.width - 2 && sy8 >= 2 && sy8 < cv.height - 2) {
                maxErr8 = 0; got8 = [...g.getImageData(sx8, sy8, 1, 1).data].slice(0, 3);
                for (const [ox, oy] of [[0, 0], [-2, 0], [2, 0], [0, -2], [0, 2]]) {
                  const p = g.getImageData(sx8 + ox, sy8 + oy, 1, 1).data;
                  maxErr8 = Math.max(maxErr8, Math.abs(p[0] - darkRgb[0]), Math.abs(p[1] - darkRgb[1]), Math.abs(p[2] - darkRgb[2]));
                }
              }
              out.p8 = { mode: v8.mode, at: darkX + ',' + darkY, want: darkRgb.join(','), got: got8.join(','), maxErr: maxErr8 };
              return out;
            })()
            """);
        Note("zoomSharpness", qRes);
        await Js(an, "annotateTest.fit(); annotateTest.setZoom(2.05);"); await Wait(120); await Shot(an, "panzoom-205");
        await Js(an, "annotateTest.fit(); annotateTest.setZoom(3.0);"); await Wait(120); await Shot(an, "panzoom-300");
        await Js(an, "annotateTest.fit(); annotateTest.setZoom(8.0);"); await PanDrag(an, "right", 2, cx, cy, 350, 180, 4); await Wait(80); await Shot(an, "panzoom-800");
        Check("205%·300% 확대: WebGL2 Catmull-Rom+CAS 동작, 선명도 +15% 이상, 투명 경계 프린지 0 · 800% Sharp Pixel RGB 오차 ≤1",
            Sn(qRes["2.05"]["mode"]) == "webgl-cas" && Dn(qRes["2.05"]["gainPct"]) >= 15 && Dn(qRes["2.05"]["minEdgeR"]) >= 24 && Dn(qRes["2.05"]["nonMono"]) == 0
            && Sn(qRes["3"]["mode"]) == "webgl-cas" && Dn(qRes["3"]["gainPct"]) >= 15 && Dn(qRes["3"]["minEdgeR"]) >= 24 && Dn(qRes["3"]["nonMono"]) == 0
            && Sn(qRes["p8"]["mode"]) == "webgl-pixel" && Dn(qRes["p8"]["maxErr"]) <= 1, qRes);

        // ---- 5. 300% 확대·패닝 상태에서도 내보내기 원본 해상도(640×380) 100% 유지 + 자르기 취소 후 WebGL 텍스처 갱신 ----
        await Js(an, "annotateTest.fit(); annotateTest.setZoom(3.0);");
        await PanDrag(an, "right", 2, cx, cy, -420, 60); // 투명 구멍(500, 130)을 화면 안쪽으로 가져옴
        var expSize = await Js(an, "(async () => { const b = await createImageBitmap(await annotateTest.exportBlob()); return b.width + 'x' + b.height; })()");
        const string ReadHoleCenter = """
            (async () => {
              await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
              const cv = document.getElementById('cv'), g = cv.getContext('2d'), v = annotateTest.viewState(), d = v.dpr;
              const px = Math.round((500 * v.scale + v.rx) * d), py = Math.round((130 * v.scale + v.ry) * d);
              if (px < 0 || py < 0 || px >= cv.width || py >= cv.height) return 'oob:' + px + ',' + py;
              return [...g.getImageData(px, py, 1, 1).data].slice(0, 3).join(',');
            })()
            """;
        var beforeUndoPx = Sn(await Js(an, ReadHoleCenter));
        await Js(an, "annotateTest.undo();"); // 투명 구멍 취소 -> baseRev 증가로 WebGL 텍스처 갱신돼야 함
        await Wait(120);
        var afterUndoPx = Sn(await Js(an, ReadHoleCenter));
        Check("확대·패닝 중 내보내기 원본 640×380 유지 + 자르기 취소 시 WebGL 텍스처 즉시 갱신",
            Sn(expSize) == "640x380" && (beforeUndoPx == "28,28,28" || beforeUndoPx == "38,38,38") && afterUndoPx == "255,255,255",
            $"exp={expSize} before={beforeUndoPx} after={afterUndoPx}");

        // ---- 6. HiDPI(150% = dpr 1.5) 시뮬레이션: fit()이 150% 강제 확대가 아닌 물리 1:1(100%, exact)로 표시 ----
        await Cdp(an, "Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = 900, ["height"] = 600, ["deviceScaleFactor"] = 1.5, ["mobile"] = false });
        await Wait(150);
        await Js(an, "annotateTest.fit();");
        await Wait(150);
        var hi = await Js(an, "(() => { const v = annotateTest.viewState(); return { dpr: v.dpr, scale: +v.scale.toFixed(4), phys: +v.physScale.toFixed(4), mode: v.mode, zoom: document.getElementById('zoom').textContent }; })()");
        await Cdp(an, "Emulation.clearDeviceMetricsOverride");
        await Wait(100);
        Note("hidpi150", hi);
        Check("HiDPI 150%(dpr=1.5): fit()이 물리 1:1(100%, exact)로 렌더링(강제 1.5배 확대 블러 제거)",
            Math.Abs(Dn(hi["dpr"]) - 1.5) < 0.01 && Math.Abs(Dn(hi["phys"]) - 1.0) < 0.01 && Sn(hi["mode"]) == "exact" && Sn(hi["zoom"]) == "100%", hi);

        an.Close();
        await Until(() => App.Find("annotate") == null, 5000);

        // ---- 7. 큰 그림(5120×1440) 250% 확대 우클릭 패닝 프레임 간격 성능 측정 ----
        var big = Path.Combine(Store.DataDir, "history", "cap-pan-wide.png");
        using (var b = PatternForm.Make(5120, 1440)) b.Save(big, ImageFormat.Png);
        an = await OpenReady("annotate", big);
        await Js(an, "annotateTest.ready");
        await Js(an, "annotateTest.setZoom(2.5);");
        await Wait(150);
        var perf = await Js(an, """
            (async () => {
              const cv = document.getElementById('cv'), r = cv.getBoundingClientRect(), raf = () => new Promise(res => requestAnimationFrame(res));
              const sx = r.left + r.width / 2, sy = r.top + r.height / 2;
              await raf(); await raf();
              cv.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, pointerId: 7, pointerType: 'mouse', button: 2, buttons: 2, clientX: sx, clientY: sy }));
              const gaps = []; let last = performance.now();
              for (let i = 1; i <= 60; i++) {
                cv.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, pointerId: 7, pointerType: 'mouse', button: -1, buttons: 2, clientX: sx - i * 8, clientY: sy + Math.round(Math.sin(i / 5) * 40) }));
                await raf();
                const now = performance.now(); gaps.push(now - last); last = now;
              }
              cv.dispatchEvent(new PointerEvent('pointerup', { bubbles: true, pointerId: 7, pointerType: 'mouse', button: 2, buttons: 0, clientX: sx - 480, clientY: sy }));
              const q = [...gaps].sort((a, b) => a - b);
              return { mode: annotateTest.viewState().mode, avg: +(gaps.reduce((a, b) => a + b) / gaps.length).toFixed(1), p95: +q[Math.ceil(q.length * 0.95) - 1].toFixed(1), max: +q[q.length - 1].toFixed(1) };
            })()
            """);
        Note("panWidePerf", perf);
        Check("5120×1440 250% 확대 우클릭 패닝 프레임: 평균 17ms·p95 34ms 이하", Sn(perf["mode"]) == "webgl-cas" && Dn(perf["avg"]) <= 17 && Dn(perf["p95"]) <= 34, perf);
        an.Close();
    }
}
