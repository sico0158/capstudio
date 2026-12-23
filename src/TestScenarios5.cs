using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 5(2026-12-22 Head 항목 635·643): 영역 캡처 드래그 갱신 시간 · 영상 편집기 재생 중단 알림
static partial class TestRunner
{
    static (double avg, double p95, double max) Stat(List<double> l) { var a = l.OrderBy(x => x).ToArray(); return (a.Average(), a[(int)Math.Ceiling(a.Length * .95) - 1], a[^1]); }

    /// <summary>영역 캡처 드래그: 모든 모니터를 덮은 오버레이에서 마우스 이동 한 번(입력 처리 + 그리기)에 걸리는 시간과, 바뀐 자리만 그린 창이 전부 새로 그린 그림과 같은지(잔상 0).
    /// 숨은 데스크톱에서는 창에 그리기 메시지가 오지 않아, 창 크기 메모리 그림에 '다시 그려라'라고 알린 자리만 그리게 해서 창을 대신한다</summary>
    static async Task OverlayDrag()
    {
        UseTestFolders();
        var all = SystemInformation.VirtualScreen; var full = new Rectangle(Point.Empty, all.Size);
        var pattern = PatternForm.Make(all.Width, all.Height);
        CaptureOverlay.TestArea = all; CaptureOverlay.TestGrab = r => pattern;
        Note("area", $"{all.Width}x{all.Height}");
        var winBuf = new Surface(all.Size); var win = winBuf.Image;
        var onPaint = typeof(CaptureOverlay).GetMethod("OnPaint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        void Paint(CaptureOverlay o, bool everything = false)
        {
            if (!everything && o.TestDirty.Count == 0) return;
            // 실제 창은 WM_PAINT의 DC가 '다시 그릴 자리'로 잘려 있다. 같은 일을 창 대신 쓰는 DC에 한다
            var b = full; var rgn = IntPtr.Zero;
            if (!everything)
            {
                b = o.TestDirty[0]; rgn = W.CreateRectRgn(0, 0, 0, 0);
                foreach (var r in o.TestDirty) { b = Rectangle.Union(b, r); var one = W.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom); W.CombineRgn(rgn, rgn, one, 2); W.DeleteObject(one); }
            }
            W.SelectClipRgn(winBuf.Dc, rgn); o.TestDirty.Clear();
            using (var g = Graphics.FromHdc(winBuf.Dc)) onPaint.Invoke(o, new object[] { new PaintEventArgs(g, b) });
            W.GdiFlush(); W.SelectClipRgn(winBuf.Dc, IntPtr.Zero); if (rgn != IntPtr.Zero) W.DeleteObject(rgn);
        }
        Bitmap got = null; Rectangle gotAt = default;
        CaptureOverlay Open(string mode)
        {
            got?.Dispose(); got = null;
            var o = new CaptureOverlay(mode); o.Done += (b, r) => { got = b; gotAt = r; };
            o.Start(); Paint(o, true); return o;
        }
        // 첫 표시: 버퍼 만들기 + 창 띄우기 + 첫 그리기(화면 복사 대신 무늬 그림 복사)
        var first = new List<double>();
        for (int i = 0; i < 7; i++) { long t = Stopwatch.GetTimestamp(); var o = Open("region"); first.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); await Wait(30); o.Cancel(); await Wait(30); }
        var fs = Stat(first); Note("firstMs", string.Join(", ", first.Select(x => x.ToString("F0"))));
        Check("첫 표시 150ms 이내(모니터 전부, 7회 최댓값)", fs.max <= 150, $"평균 {fs.avg:F1}ms 최대 {fs.max:F1}ms");

        var ov = Open("region"); int W0 = all.Width, H0 = all.Height;
        List<double> Run(IEnumerable<Point> pts) { var l = new List<double>(); foreach (var p in pts) { long t = Stopwatch.GetTimestamp(); ov.PointerMove(p); Paint(ov); l.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); } return l; }
        IEnumerable<Point> Line(Point a, Point b, int n) => Enumerable.Range(1, n).Select(i => new Point(a.X + (b.X - a.X) * i / n, a.Y + (b.Y - a.Y) * i / n));
        // 1) 누르기 전 이동 2) 작은 영역 → 큰 영역으로 키우기 3) 큰 영역 끝에서 잘게 흔들기 4) 한 번에 크게 왕복
        var hover = Run(Line(new Point(50, 50), new Point(W0 - 60, H0 - 60), 240));
        var a0 = new Point(40, 40); ov.PointerMove(a0); ov.PointerDown(a0); Paint(ov);
        var grow = Run(Line(a0, new Point(W0 - 80, H0 - 80), 240));
        var fine = Run(Enumerable.Range(0, 240).Select(i => new Point(W0 - 80 - (i * 7) % 60, H0 - 80 - (i * 5) % 50)));
        var jump = Run(Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? new Point(W0 / 4, H0 / 4) : new Point(W0 - 90, H0 - 90)));
        foreach (var (name, l) in new[] { ("누르기 전 이동", hover), ("영역 키우기(화면 끝까지)", grow), ("큰 영역 잘게 조절", fine) })
        {
            var s = Stat(l); Check($"드래그 갱신 · {name}: 평균 3ms · p95 6ms 이하", s.avg <= 3 && s.p95 <= 6, $"평균 {s.avg:F2}ms p95 {s.p95:F2}ms 최대 {s.max:F2}ms ({l.Count}회)");
        }
        var js = Stat(jump); Check("한 번에 화면 절반 넘게 건너뛰기: 평균 20ms 이하(바뀐 넓이가 커서 드래그 목표와 따로 봄)", js.avg <= 20, $"평균 {js.avg:F2}ms p95 {js.p95:F2}ms 최대 {js.max:F2}ms");
        win.Save(Path.Combine(ShotDir, "overlay-drag.png")); ov.Cancel();

        // 잔상 0: 모드마다 이리저리 움직이며(화면 끝·모니터 경계·거꾸로 끌기·크게 건너뛰기) 창 그림을 전부 새로 그린 그림과 픽셀로 견준다
        var rnd = new Random(7); var winList = typeof(CaptureOverlay).GetField("windows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var fakes = new List<(IntPtr, Rectangle, string)> { (IntPtr.Zero, new Rectangle(all.X + 300, all.Y + 200, 900, 600), "a"), (IntPtr.Zero, new Rectangle(all.X + 1000, all.Y - 50, 2200, 900), "b"), (IntPtr.Zero, new Rectangle(all.X + 3000, all.Y + 700, 5000, 5000), "c") };
        foreach (var mode in new[] { "region", "record", "window", "fixed" })
        {
            ov = Open(mode); if (mode is "window" or "record") winList.SetValue(ov, fakes);
            int compared = 0, worst = 0; string at = "";
            for (int i = 0; i < 48; i++)
            {
                Point p = (i % 6) switch { 0 => new Point(0, rnd.Next(H0)), 1 => new Point(W0 - 1, H0 - 1), 2 => new Point(W0 / 2 + rnd.Next(-3, 4), rnd.Next(H0)), 3 => new Point(rnd.Next(W0), 0), _ => new Point(rnd.Next(W0), rnd.Next(H0)) };
                ov.PointerMove(p); if (i % 3 == 0) ov.PointerMove(new Point(p.X + 5, p.Y + 3)); // 그리기 전에 이동이 두 번 쌓인 경우
                if (mode is "region" or "record") { if (i % 16 == 4) ov.PointerDown(p); else if (i % 16 == 14) ov.PointerDown(new Point(p.X / 2, p.Y)); }
                Paint(ov);
                if (i % 4 != 3) continue;
                using var want = ov.TestFull(); int d = Differ(win, want); compared++; if (d > worst) { worst = d; at = $"{i}번째 {p} 다른 자리 {DifferAt}"; want.Save(Path.Combine(ShotDir, $"overlay-{mode}-want.png")); win.Save(Path.Combine(ShotDir, $"overlay-{mode}-got.png")); }
            }
            Check($"{mode}: 바뀐 자리만 그린 창 = 전부 새로 그린 그림(다른 픽셀 0)", compared == 12 && worst == 0, $"비교 {compared}번 최대 {worst}픽셀 {at}");
            ov.Cancel(); await Wait(20);
        }

        // 고른 영역 그대로 잘리는지(오버레이 선·확대경이 안 섞임) · 닫은 뒤에도 그림이 남는지
        var region = new Rectangle(all.X + 137, all.Y + 141, 1901, 807);
        ov = Open("region"); Drag(ov, region); await Wait(150); GC.Collect(); GC.WaitForPendingFinalizers();
        Check("고른 영역 그대로 캡처: 크기 1901×807, 어긋난 픽셀 0", got != null && gotAt == region && got.Size == region.Size && PatternForm.Mismatch(got, 137, 141) == 0, got == null ? "없음" : $"{got.Width}×{got.Height} {gotAt}");
        // 여러 번 열고 닫아도 GDI 핸들이 안 쌓임
        int h0 = GuiObjects(); for (int i = 0; i < 12; i++) { ov = Open("region"); ov.PointerMove(new Point(100 + i, 90)); Paint(ov); ov.Cancel(); await Wait(10); }
        int h1 = GuiObjects(); Check("12번 열고 닫기: GDI 핸들 안 쌓임", h1 - h0 <= 4, $"{h0} → {h1}");
        // 여는 중 실패하면 버퍼와 창을 남기지 않음
        var keep = CaptureOverlay.TestGrab; CaptureOverlay.TestGrab = r => throw new InvalidOperationException("시험"); int hf = GuiObjects(), failed = 0;
        for (int i = 0; i < 6; i++) { var o = new CaptureOverlay("region"); try { o.Start(); } catch (InvalidOperationException) { if (o.IsDisposed) failed++; } }
        CaptureOverlay.TestGrab = keep; Check("여는 중 실패 6번: 창·버퍼가 안 남음", failed == 6 && GuiObjects() - hf <= 4, $"치움 {failed} GDI {hf} → {GuiObjects()}");
        // 실제 그리기 메시지(WM_PAINT)로 도는 창: 기본 숨은 데스크톱(ws)에는 이 메시지가 오지 않으므로 CAPSTUDIO_DESK_MODE=desk로 돌릴 때만 측정한다
        ov = new CaptureOverlay("region"); ov.Start(); await Wait(200);
        if (ov.ShownMs >= 0)
        {
            ov.PointerMove(new Point(60, 60)); ov.PointerDown(new Point(60, 60)); ov.Update(); var live = new List<double>();
            foreach (var p in Line(new Point(60, 60), new Point(W0 - 90, H0 - 90), 300)) { long t = Stopwatch.GetTimestamp(); ov.PointerMove(p); ov.Update(); live.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); }
            var ls = Stat(live); Check("실제 창 그리기: 평균 3ms · p95 6ms 이하", ls.avg <= 3 && ls.p95 <= 6, $"첫 표시 {ov.ShownMs:F0}ms · 평균 {ls.avg:F2}ms p95 {ls.p95:F2}ms 최대 {ls.max:F2}ms");
            using var want = ov.TestFull(); W.GdiFlush(); using var seen = new Surface(all.Size); var wdc = W.GetDC(ov.Handle); W.BitBlt(seen.Dc, 0, 0, W0, H0, wdc, 0, 0, W.SRCCOPY); W.ReleaseDC(ov.Handle, wdc); W.GdiFlush();
            int ld = Differ(seen.Image, want); Check("실제 창 그림 = 전부 새로 그린 그림(다른 픽셀 0)", ld == 0, $"{ld}픽셀 {DifferAt}");
        }
        else Note("live", "그리기 메시지가 오지 않는 데스크톱이라 실제 창 측정은 건너뜀");
        ov.Cancel();
        CaptureOverlay.TestArea = null; CaptureOverlay.TestGrab = null; got?.Dispose(); winBuf.Dispose(); pattern.Dispose();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p, int kind);
    static int GuiObjects() { using var p = Process.GetCurrentProcess(); return GetGuiResources(p.Handle, 0); }
    static Rectangle DifferAt;
    static unsafe int Differ(Bitmap a, Bitmap b)
    {
        var r = new Rectangle(0, 0, a.Width, a.Height); var f = System.Drawing.Imaging.PixelFormat.Format32bppRgb; var m = System.Drawing.Imaging.ImageLockMode.ReadOnly;
        var x = a.LockBits(r, m, f); var y = b.LockBits(r, m, f); int n = 0;
        for (int i = 0; i < r.Height; i++) { uint* p = (uint*)((byte*)x.Scan0 + (long)i * x.Stride), q = (uint*)((byte*)y.Scan0 + (long)i * y.Stride); for (int j = 0; j < r.Width; j++) if (((p[j] ^ q[j]) & 0xFFFFFF) != 0) DifferAt = n++ == 0 ? new Rectangle(j, i, 1, 1) : Rectangle.Union(DifferAt, new Rectangle(j, i, 1, 1)); }
        a.UnlockBits(x); b.UnlockBits(y); return n;
    }

    /// <summary>재생이 시작되기 전에 멈추는 경우(빠른 두 번 누르기·Space 누르고 있기·재생 직후 이동·씬 바꾸기)에 '재생 실패'가 안 뜨고, 진짜 재생 실패는 계속 알리는지</summary>
    static async Task PlayStop()
    {
        UseTestFolders();
        var ed = await OpenReady("editor"); await LoadSample(ed);
        await Js(ed, "(() => { window.__says = []; const m = $('message'); new MutationObserver(() => __says.push(m.textContent)).observe(m, { childList: true, characterData: true, subtree: true }); window.__rej = []; addEventListener('unhandledrejection', e => __rej.push(String(e.reason))); })()");
        async Task Case(string name, string js, int n = 12)
        {
            var r = await Js(ed, $"(async () => {{ __says.length = 0; __rej.length = 0; for (let i = 0; i < {n}; i++) {{ {js}; await new Promise(r => setTimeout(r, 60)); }} v.pause(); await new Promise(r => setTimeout(r, 400)); return {{ says: __says.filter(s => /재생 실패/.test(s)), rej: __rej, paused: v.paused, label: $('play').textContent }}; }})()");
            Check($"{name}: '재생 실패' 알림 0 · 단추 '재생'으로 돌아옴", r["says"].AsArray().Count == 0 && r["rej"].AsArray().Count == 0 && B(r["paused"]) && Sn(r["label"]) == "재생", r);
        }
        await Case("재생 빠르게 두 번 누르기", "v.currentTime = +$('end').value; $('play').click(); $('play').click()");
        await Case("재생 직후 0.1초 이동", "v.currentTime = 9.99; $('play').click(); $('stepBack').click()");
        await Case("재생 직후 구간 시작으로 이동", "v.currentTime = 9.99; $('play').click(); $('jumpClipStart').click()");
        // Space를 누르고 있으면 반복 입력으로 재생·정지가 빠르게 바뀐다(실제 키 입력)
        await Js(ed, "__says.length = 0; document.activeElement?.blur?.(); v.currentTime = 9.99");
        for (int i = 0; i < 30; i++) await Cdp(ed, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "rawKeyDown", ["key"] = " ", ["code"] = "Space", ["windowsVirtualKeyCode"] = 32, ["autoRepeat"] = i > 0 });
        await Cdp(ed, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyUp", ["key"] = " ", ["code"] = "Space", ["windowsVirtualKeyCode"] = 32 });
        await Wait(500); var sp = await Js(ed, "__says.filter(s => /재생 실패/.test(s))"); await Js(ed, "v.pause()");
        Check("Space 누르고 있기(반복 30번): '재생 실패' 알림 0", sp.AsArray().Count == 0, sp);
        // 재생을 시작하자마자 다른 영상을 불러옴(새 불러오기가 재생을 중단)
        await Js(ed, "__says.length = 0; v.currentTime = 9.99; $('play').click(); load(file)"); await Wait(1200);
        var ld = await Js(ed, "__says.filter(s => /재생 실패/.test(s))"); Check("재생 직후 영상 다시 불러오기: '재생 실패' 알림 0", ld.AsArray().Count == 0, ld);
        // 정상 재생
        await Js(ed, "__until(() => v.readyState >= 2, 8000)"); await Js(ed, "v.currentTime = 1; $('play').click()"); await Wait(700);
        var ok = await Js(ed, "({ paused: v.paused, t: v.currentTime, label: $('play').textContent })"); await Js(ed, "v.pause()");
        Check("정상 재생: 재생됨 · 단추 '일시정지'", !B(ok["paused"]) && Dn(ok["t"]) > 1.2 && Sn(ok["label"]) == "일시정지", ok);
        // 전체 씬 미리보기: 다음 씬 연타·종료로 재생이 끊겨도 실패로 안 알리고, 그냥 두면 재생됨
        await Js(ed, "v.currentTime = 5"); await Wait(400); await Js(ed, "$('splitScene').click()"); await Js(ed, "__until(() => scenes.length >= 2, 5000)"); await Wait(500);
        var ap = await Js(ed, """
            (async () => { const st = [], ob = new MutationObserver(() => st.push($('allPreviewStatus').textContent)); ob.observe($('allPreviewStatus'), { childList: true, characterData: true, subtree: true }); __says.length = 0; __rej.length = 0;
              $('playAll').click(); await __until(() => allPreview && !v.paused && v.currentTime > 0, 5000); const played = !v.paused;
              for (let i = 0; i < 8; i++) { (i % 2 ? $('allPrevScene') : $('allNextScene')).click(); v.pause(); await new Promise(r => setTimeout(r, 90)); }
              const still = allPreview; $('stopAll').click(); await new Promise(r => setTimeout(r, 600)); ob.disconnect();
              return { n: scenes.length, played, still, ended: !allPreview, paused: v.paused, fail: [...st, ...__says].filter(s => /재생 실패/.test(s)), rej: __rej, label: $('play').textContent, dis: $('play').disabled }; })()
            """);
        Check("전체 씬 미리보기 중 씬 넘기기 연타·종료: '재생 실패' 0 · 미리보기 유지 · 종료 뒤 재생 단추 켜짐", Dn(ap["n"]) >= 2 && B(ap["played"]) && B(ap["still"]) && B(ap["ended"]) && B(ap["paused"]) && ap["fail"].AsArray().Count == 0 && ap["rej"].AsArray().Count == 0 && Sn(ap["label"]) == "재생" && !B(ap["dis"]), ap);
        // 진짜 재생 실패(브라우저가 돌려주는 NotSupportedError)는 계속 알린다
        await Js(ed, "__says.length = 0; (() => { const P = HTMLMediaElement.prototype, o = P.play; P.play = () => Promise.reject(new DOMException('The element has no supported sources.', 'NotSupportedError')); $('play').click(); P.play = o; })()"); await Wait(300);
        var bad = await Js(ed, "__says.filter(s => /재생 실패/.test(s))");
        Check("실제 재생 실패는 알림 유지", bad.AsArray().Count == 1 && Sn(bad[0]).Contains("no supported sources"), bad);
    }

    // ---------- 항목 636: 편집 용어 · 버튼 툴팁 · 최근 항목 [편집] ----------
    /// <summary>캡처 완료 알림: 첫 버튼이 '편집'이고 그것만 강조, 누르면 편집 창이 열림</summary>
    static void ToastEdit(string img)
    {
        Toast.ForCapture(new Bitmap(img), new Rectangle(0, 0, 800, 500), img, null);
        Check("캡처 완료 알림: 편집·핀 고정·저장·폴더, 강조는 편집 하나", string.Join(",", Toast.ButtonNames()) == "편집,핀 고정,저장,폴더" && string.Join(",", Toast.PrimaryNames()) == "편집", $"{string.Join(",", Toast.ButtonNames())} / 강조 {string.Join(",", Toast.PrimaryNames())}");
        var t = Application.OpenForms.OfType<Toast>().First(); using (var b = new Bitmap(t.Width, t.Height)) { t.DrawToBitmap(b, new Rectangle(Point.Empty, t.Size)); b.Save(Path.Combine(ShotDir, "toast-capture.png")); }
        Toast.ClickButton("편집"); var an = App.Find("annotate");
        Check("알림 [편집] → 편집 창(제목 'CapStudio · 편집 - …')", an != null && an.Text.StartsWith("CapStudio · 편집 - "), an?.Text); an?.Close();
    }
    /// <summary>실행 창 최근 항목: 캡처 줄에만 [편집], 실제로 누르면 편집 창이 열림</summary>
    static async Task RecentEdit(EditorForm la, string img)
    {
        var r = await Js(la, "[...document.querySelectorAll('#recent li')].map(li => ({ b: [...li.querySelectorAll('.mini')].map(x => x.textContent).join(','), nm: Math.round(li.querySelector('.nm').getBoundingClientRect().width), over: li.scrollWidth > li.clientWidth }))");
        Check("최근 항목 캡처 줄: 편집·복사·폴더, 줄 안 넘침", r.AsArray().Count == 1 && Sn(r[0]["b"]) == "편집,복사,폴더" && !B(r[0]["over"]) && Dn(r[0]["nm"]) >= 60, r);
        await RealClick(la, "#recent .mini"); await Until(() => App.Find("annotate") != null, 4000); var an = App.Find("annotate");
        Check("최근 항목 [편집] 실제 클릭 → 편집 창", an != null && an.Text.Contains(Path.GetFileName(img)), an?.Text); an?.Close();
    }
    /// <summary>편집 창 버튼 툴팁: 브라우저 title 0개 · 실제 마우스를 올리면 바로 · 아이콘 오른쪽 위 · 창 밖으로 안 잘림 · 큰 커서에 안 가림 · 꺼진 버튼에도 뜸</summary>
    static async Task ToolTips(EditorForm an)
    {
        var st = await Js(an, "({ title: document.querySelectorAll('[title]').length, tt: document.querySelectorAll('#bar [data-tt]').length, noName: [...document.querySelectorAll('#bar button')].filter(b => !b.textContent.trim() && !(b.dataset.tt && b.getAttribute('aria-label'))).length, pen: document.querySelector('[data-tool=pen]').dataset.tt, docTitle: document.title })");
        Check("편집 창: 브라우저 title 0 · 아이콘 버튼마다 이름 · 볼펜", Dn(st["title"]) == 0 && Dn(st["tt"]) >= 28 && Dn(st["noName"]) == 0 && Sn(st["pen"]) == "볼펜" && Sn(st["docTitle"]) == "CapStudio 편집", st);
        var size = an.Size;
        foreach (var w in new[] { size.Width, an.MinimumSize.Width })
        {
            an.Size = new Size(w, size.Height); await Wait(400);
            var n = (int)Dn(await Js(an, "(window.__tt = [...document.querySelectorAll('#bar [data-tt]')]).length")); var bad = new List<string>(); double slow = 0;
            for (int i = 0; i < n; i++)
            {
                var c = await Js(an, $"(() => {{ const r = __tt[{i}].getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }})()");
                double x = Dn(c[0]), y = Dn(c[1]);
                await Js(an, "(() => { window.__t0 = 0; window.__dt = -1; addEventListener('pointerover', () => { __t0 = performance.now(); }, { capture: true, once: true }); requestAnimationFrame(function f() { const t = document.getElementById('tip'); if (__t0 && t && t.hasAttribute('data-open') && getComputedStyle(t).opacity === '1') __dt = performance.now() - __t0; else requestAnimationFrame(f); }); })()");
                await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = x, ["y"] = y, ["button"] = "none" });
                await Wait(60);
                // 큰 커서(화살표 64px): 가리키는 점에서 오른쪽 아래로 뻗는 삼각형. 툴팁의 왼쪽 아래 모서리가 그 안에 들면 가린다
                var r = await Js(an, $$"""
                    (() => { const b = __tt[{{i}}], t = document.getElementById('tip'); if (!t) return { why: '툴팁 없음' }; const r = b.getBoundingClientRect(), k = t.getBoundingClientRect(), s = getComputedStyle(t);
                      const cx = r.left + r.width / 2, cy = r.top + r.height / 2, right = k.left >= r.right, why = [];
                      if (!t.hasAttribute('data-open') || s.opacity !== '1' || t.textContent !== b.dataset.tt) why.push('안 뜸 ' + t.textContent);
                      if (k.left < 0 || k.top < 0 || k.right > innerWidth || k.bottom > innerHeight) why.push('잘림');
                      if (!right && !(k.right <= r.left && r.right + 4 + k.width > innerWidth - 4)) why.push('오른쪽 아님');
                      if ((k.top + k.bottom) / 2 >= cy) why.push('위 아님');
                      if (k.left < r.right && k.right > r.left && k.top < r.bottom && k.bottom > r.top) why.push('버튼을 가림');
                      const dx = k.left - cx; if (right && dx < 45 && k.bottom > cy + dx) why.push('커서에 가림');
                      // 같은 줄 옆 아이콘 그림(svg)을 3px 넘게 덮지 않음
                      for (const o of document.querySelectorAll('#tools svg')) { const q = o.getBoundingClientRect(); if (!b.contains(o) && q.left < k.right && q.right > k.left && q.top < k.bottom - 3 && q.bottom > k.top && b.closest('#tools')) why.push('옆 아이콘을 덮음'); }
                      return { why: why.join(' '), dt: __dt, name: b.dataset.tt, dis: b.disabled }; })()
                    """);
                if (Sn(r["why"]) != "" || Dn(r["dt"]) < 0) bad.Add(r.ToJsonString()); slow = Math.Max(slow, Dn(r["dt"]));
                if (i is 5 || i == n - 1) await Shot(an, $"annotate-tt-{w}-{i}");
            }
            Check($"편집 창 폭 {w}: 툴팁 {n}개가 실제 마우스로 바로(100ms 안) 버튼 오른쪽 위에 뜸 · 안 잘림 · 커서에 안 가림", n >= 28 && bad.Count == 0 && slow <= 100, $"문제 {bad.Count}개 가장 늦음 {slow:F0}ms {string.Join(" ", bad.Take(4))}");
        }
        an.Size = size; await Wait(300);
        await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = 300, ["y"] = 400, ["button"] = "none" }); await Wait(250);
        Check("마우스가 떠나면 툴팁이 사라짐", B(await Js(an, "!document.getElementById('tip').hasAttribute('data-open')")));
        // 배율 버튼 → 바로 옆 ⓘ: ⓘ 말풍선은 원래대로 0.45초 머물러야 뜨고, 사라지는 버튼 툴팁은 모양이 안 바뀜
        async Task Move(string sel) { var c = await Js(an, $"(() => {{ const r = document.querySelector({Q(sel)}).getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }})()"); await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(c[0]), ["y"] = Dn(c[1]), ["button"] = "none" }); }
        await Move("#zoom"); await Wait(100); await Move("#zoom + .info");
        var i1 = await Js(an, "(async () => { const t = document.getElementById('tip'), pad = getComputedStyle(t).paddingTop; await new Promise(r => setTimeout(r, 200)); return { open: t.hasAttribute('data-open'), pad }; })()"); await Wait(650);
        var i2 = await Js(an, "(() => { const t = document.getElementById('tip'), s = getComputedStyle(t); return { open: t.hasAttribute('data-open'), pad: s.paddingTop, wrap: s.whiteSpace, same: t.textContent === document.querySelector('#zoom + .info').dataset.tip }; })()");
        Check("버튼에서 ⓘ로 옮기기: 0.2초엔 안 뜨고 0.45초 뒤 ⓘ 말풍선 모양으로 뜸", !B(i1["open"]) && Sn(i1["pad"]) == "3px" && B(i2["open"]) && B(i2["same"]) && Sn(i2["pad"]) == "6px" && Sn(i2["wrap"]) == "pre-line", $"{i1.ToJsonString()} {i2.ToJsonString()}");
        await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = 300, ["y"] = 400, ["button"] = "none" }); await Wait(100);
        await Js(an, "document.querySelector('[data-tool=rect]').focus()"); await Cdp(an, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyDown", ["key"] = "Tab", ["code"] = "Tab", ["windowsVirtualKeyCode"] = 9 }); await Wait(120);
        var kb = await Js(an, "({ open: document.getElementById('tip').hasAttribute('data-open'), text: document.getElementById('tip').textContent, at: document.activeElement.dataset.tt })");
        Check("키보드 Tab으로 옮겨도 툴팁", B(kb["open"]) && Sn(kb["text"]) == Sn(kb["at"]) && Sn(kb["at"]) == "원", kb); await Js(an, "document.activeElement.blur()");
    }
}
