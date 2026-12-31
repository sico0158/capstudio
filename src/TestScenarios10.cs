using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 10: 편집 창 자동 복사(실제 클립보드) · 경로 칸의 폴더 열기·위치 변경
// autoclip은 클립보드에 실제로 쓴다. 숨은 데스크톱(ws)의 클립보드는 사용자 세션과 나뉘어 있고, 사용자 데스크톱(WinSta0)이면 시작하지 않는다
static partial class TestRunner
{
    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h, int i, StringBuilder s, int n, out int need);
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr h);
    /// <summary>창을 활성으로 만든다. 숨은 데스크톱에서는 Activate(SetForegroundWindow)가 가끔 거부돼 활성·비활성 신호가 안 오므로 그때는 SetActiveWindow로 같은 신호를 받게 한다</summary>
    static bool Front(Form f) { f.Activate(); if (GetActiveWindow() != f.Handle) { SetActiveWindow(f.Handle); fronted++; } return GetActiveWindow() == f.Handle; }
    static int fronted;
    static string Station() { var s = new StringBuilder(256); GetUserObjectInformation(GetProcessWindowStation(), 2, s, 512, out _); return s.ToString(); }

    /// <summary>다른 프로그램이 글자를 복사한 것(clip.exe는 다른 프로세스)</summary>
    static void ForeignCopy(string text)
    {
        using var p = Process.Start(new ProcessStartInfo("clip.exe") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true });
        p.StandardInput.Write(text); p.StandardInput.Close(); p.WaitForExit(5000);
    }
    static string ClipText() { try { return Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""; } catch { return "?"; } }
    static Bitmap ClipPngBmp() { for (int i = 0; ; i++) try { return Clipboard.GetDataObject()?.GetData("PNG", false) is MemoryStream m ? new Bitmap(new Bitmap(m)) : null; } catch (ExternalException) when (i < 5) { Thread.Sleep(30); } }
    static string Hex(Color c) => $"{c.A:x2}{c.R:x2}{c.G:x2}{c.B:x2}";
    static string ClipAt(int x, int y) { using var b = ClipPngBmp(); return b == null ? "그림 없음" : x >= b.Width || y >= b.Height ? $"{b.Width}x{b.Height}" : Hex(b.GetPixel(x, y)); }
    /// <summary>클립보드의 PNG와 지금 편집 창이 내보내는 PNG의 가장 큰 색 차이. 크기가 다르면 999</summary>
    static async Task<int> ClipGap(EditorForm an)
    {
        var s = Sn(await Js(an, "annotateTest.exportBlob().then(b => new Promise(r => { const f = new FileReader(); f.onload = () => r(f.result.split(',')[1]); f.readAsDataURL(b); }))"));
        using var a = new Bitmap(new Bitmap(new MemoryStream(Convert.FromBase64String(s)))); using var b = ClipPngBmp(); if (b == null || a.Size != b.Size) return 999;
        int gap = 0; for (int y = 0; y < a.Height; y += 2) for (int x = 0; x < a.Width; x += 2) { Color p = a.GetPixel(x, y), q = b.GetPixel(x, y); if (p == q) continue; gap = Math.Max(gap, Math.Max(Math.Abs(p.A - q.A), Math.Max(Math.Abs(p.R - q.R), Math.Max(Math.Abs(p.G - q.G), Math.Abs(p.B - q.B))))); }
        return gap;
    }
    static uint Seq => W.GetClipboardSequenceNumber();
    static async Task<bool> AutoIdle(EditorForm an) => B(await Js(an, "__until(() => !annotateTest.auto.job && annotateTest.auto.done === annotateTest.auto.edit, 8000)"));

    static async Task AutoClip()
    {
        var st = Station(); if (st == "WinSta0") { Check("사용자 데스크톱이라 시험하지 않음(클립보드를 덮음)", false, st); return; }
        UseTestFolders();
        var img = Path.Combine(Store.DataDir, "history", "cap-auto.png"); Directory.CreateDirectory(Path.GetDirectoryName(img));
        using (var b = PatternForm.Make(800, 500)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        var other = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(20, 20, 300, 200) }; other.Show();
        async Task<EditorForm> Open(string f) { var e = await OpenReady("annotate", f); await Js(e, "annotateTest.ready"); return e; }
        async Task Closed() => await Until(() => App.Find("annotate") == null, 6000);
        const string Red = "ffff3b30";

        // ---- 1. 편집하지 않으면 클립보드를 건드리지 않음 ----
        ForeignCopy("KEEP-1"); await Wait(100); uint s0 = Seq; bool seeded = ClipText() == "KEEP-1";
        var an = await Open(img); Front(an);
        await RealClick(an, "[data-tool=select]"); await RealClick(an, "[data-color='#34c759']"); await RealClick(an, "[data-w='6']"); await RealClick(an, "#zoom");
        await RealClick(an, "[data-tool=crop]"); await DragImg(an, 200, 150, 500, 350); await RealClick(an, "#cropCancel"); await RealClick(an, "[data-tool=rect]"); await DragImg(an, 100, 100, 100, 100);
        await Key(an, "z", "KeyZ", 90, 2); await Key(an, "y", "KeyY", 89, 2); await Wait(500);
        Front(other); await Wait(400); Front(an); await Wait(100); an.Close(); await Closed();
        Check("편집하지 않으면 도구·색·자르기 취소·빈 실행 취소·창 벗어남·닫기에도 클립보드 그대로", seeded && Seq == s0 && ClipText() == "KEEP-1" && Clip.AutoSet == 0, $"{seeded} {s0}→{Seq} {ClipText()} {Clip.AutoSet}");

        // ---- 2. 실제 마우스로 박스 → 버튼 없이 반영 ----
        an = await Open(img); Front(an); await Js(an, "annotateTest.setColor('#ff3b30'); annotateTest.setWidth(10); annotateTest.setTool('rect'); window.__toasts = 0; new MutationObserver(() => { const t = document.querySelector('.toast[data-open]'); if (t) __toasts++; }).observe(document.body, { subtree: true, childList: true, attributes: true })");
        int n0 = Clip.AutoSet; await DragImg(an, 200, 150, 500, 350); var sw = Stopwatch.StartNew(); await Until(() => Clip.AutoSet > n0, 5000); long shown = sw.ElapsedMilliseconds;
        Check("박스를 그리면 복사를 누르지 않아도 박스가 든 그림이 클립보드에 있음(목표 700ms 안)", ClipAt(350, 150) == Red && ClipAt(200, 250) == Red && ClipAt(350, 250) == Hex(PatternForm.At(350, 250)) && shown < 700, $"{ClipAt(350, 150)} {ClipAt(350, 250)} {shown}ms");
        Check("자동 복사는 알림을 띄우지 않고 수동 복사 호출도 아님", Dn(await Js(an, "__toasts")) == 0 && Calls("copyImageToClipboard") == 0 && Calls("autoCopyImage") == 1);
        using (var hole = ClipPngBmp()) { var fm = Clipboard.GetDataObject().GetFormats(false); Check("형식: PNG와 비트맵이 같이 들어감", fm.Contains("PNG") && fm.Contains(DataFormats.Bitmap) && Clipboard.ContainsImage() && hole.Size == new Size(800, 500), string.Join(",", fm)); }

        // ---- 3. 편집 종류마다 클립보드 = 내보내기 ----
        var bad = new List<string>(); var acts = new (string name, string js)[] {
            ("원", "T.draw('ellipse', 60, 60, 160, 140)"), ("화살표", "T.draw('arrow', 60, 300, 180, 420)"), ("형광펜", "T.draw('highlight', 560, 60, 760, 60)"), ("볼펜", "T.draw('pen', 560, 120, 760, 140)"), ("번호", "T.number(620, 220)"),
            ("텍스트", "T.text(560, 260, '자동 복사')"), ("모자이크", "T.draw('mosaic', 260, 200, 340, 260)"), ("블러", "T.draw('blur', 360, 200, 440, 260)"), ("지우개", "T.erase(6, [350, 130], [350, 170])"), ("이동", "T.move(200, 250, 230, 270)"),
            ("색 바꾸기", "(T.pick(230, 270), T.setColor('#0a84ff'))"), ("두께 바꾸기", "T.setWidth(4)"), ("자르기 지우기", "T.cropErase(500, 380, 600, 460, 'none')"), ("자르기 남기기", "T.draw('crop', 40, 40, 780, 480)"), ("실행 취소", "T.undo()"), ("다시 실행", "T.redo()") };
        foreach (var (name, js) in acts)
        {
            int c = Clip.AutoSet; await Js(an, "(() => { const T = annotateTest; " + js + "; })()"); bool set = await Until(() => Clip.AutoSet > c, 4000); await AutoIdle(an); int gap = await ClipGap(an);
            if (!set || gap > 2) bad.Add($"{name}: 반영 {set}, 색 차이 {gap}");
        }
        int cd = Clip.AutoSet; await Js(an, "annotateTest.pick(190, 230)"); await Key(an, "Delete", "Delete", 46); bool del = await Until(() => Clip.AutoSet > cd, 4000); await AutoIdle(an); if (!del || await ClipGap(an) > 2) bad.Add("도형 삭제");
        Check($"편집 {acts.Length + 1}종(도형·펜·텍스트·모자이크·블러·지우개·이동·색·자르기·삭제·실행 취소·다시 실행) 모두 클립보드 = 내보낸 그림", bad.Count == 0, string.Join(" / ", bad));
        using (var p = ClipPngBmp()) using (var f = Clipboard.GetDataObject().GetData(DataFormats.Bitmap, true) as Bitmap) Check("투명으로 비운 자리: PNG 알파 0 · 비트맵 흰 바탕", p.GetPixel(510, 380).A == 0 && Hex(f.GetPixel(510, 380)) == "ffffffff", $"{Hex(p.GetPixel(510, 380))} {Hex(f.GetPixel(510, 380))}");

        // ---- 4. 연속 편집은 마지막 모습 한 번 ----
        await Js(an, "while (annotateTest.state().canUndo) annotateTest.undo()"); await AutoIdle(an); await Wait(300); int m0 = Clip.AutoSet;
        await Js(an, "(async () => { for (let i = 0; i < 12; i++) { annotateTest.draw('rect', 20 + i * 20, 20 + i * 10, 300 + i * 20, 200 + i * 10); await new Promise(r => setTimeout(r, 40)); } })()"); await AutoIdle(an); await Wait(400);
        Check("40ms 간격 편집 12번: 마지막 모습으로 한 번만 넣음", Clip.AutoSet - m0 == 1 && await ClipGap(an) <= 2, Clip.AutoSet - m0);

        // ---- 5. 편집 직후 다른 창으로: 기다리지 않고 바로 ----
        var acts0 = new List<int>(); // 떠나기 전에 창이 정말 활성 상태였는가
        async Task<double[]> Leave(EditorForm f, int times, Func<Task> go)
        {
            var ms = new List<double>();
            for (int i = 0; i < times; i++)
            {
                f.WindowState = FormWindowState.Normal; bool on = Front(f); await Wait(250); acts0.Add(on && GetActiveWindow() == f.Handle ? 1 : 0); int c = Clip.AutoSet; await Js(f, $"annotateTest.setTool('rect'), annotateTest.draw('rect', {40 + i * 7}, 40, {300 + i * 7}, 200)");
                var t = Stopwatch.StartNew(); await go(); await Until(() => Clip.AutoSet > c, 4000); ms.Add(t.Elapsed.TotalMilliseconds);
            }
            ms.Sort(); return ms.ToArray();
        }
        bool noTimer = Sn(await Js(an, "(() => { const w = window.setTimeout; window.setTimeout = (f, ms, ...a) => w(f, ms === 150 ? 60000 : ms, ...a); return 'ok'; })()")) == "ok"; // 예약(150ms)이 대신 넣지 못하게 막아 벗어남 신호만 본다
        var away = await Leave(an, 8, () => { Front(other); return Task.CompletedTask; }); int gapAway = await ClipGap(an);
        Note("leaveMs", string.Join(" ", away.Select(x => x.ToString("F0"))) + " 활성 " + string.Join("", acts0) + " 대신 활성 " + fronted); Check("박스 직후 다른 창으로 전환: 예약을 기다리지 않고 반영(800×500, 목표 200ms 안)", noTimer && away[^1] < 200 && gapAway <= 2, $"최대 {away[^1]:F0}ms 가운데 {away[4]:F0}ms 색 차이 {gapAway}");
        var min = await Leave(an, 3, () => { an.WindowState = FormWindowState.Minimized; return Task.CompletedTask; }); Check("박스 직후 최소화해도 반영", min[^1] < 400, string.Join(" ", min.Select(x => x.ToString("F0")))); an.WindowState = FormWindowState.Normal; Front(an); await Wait(200);

        // ---- 6. 입력 중인 텍스트: 자동 복사가 끊지 않고, 창을 벗어나면 확정해 넣음 ----
        await Js(an, "annotateTest.setTool('text')"); var tp = await Js(an, "annotateTest.screen(300, 300)"); await Mouse(an, "mousePressed", Dn(tp[0]), Dn(tp[1])); await Mouse(an, "mouseReleased", Dn(tp[0]), Dn(tp[1])); await Cdp(an, "Input.insertText", new JsonObject { ["text"] = "입력 중" });
        await Js(an, "annotateTest.auto.edit++, annotateTest.snapshot().then(() => { annotateTest.auto.edit--; })"); bool typing = B(await Js(an, "!!document.querySelector('.ted') && document.querySelector('.ted').value === '입력 중'"));
        int tx = Clip.AutoSet; Front(other); bool txSet = await Until(() => Clip.AutoSet > tx, 3000); await AutoIdle(an); bool gone = B(await Js(an, "!document.querySelector('.ted')"));
        Check("입력 중인 텍스트는 자동 복사에 끊기지 않고, 창을 벗어나면 확정돼 들어감", typing && txSet && gone && await ClipGap(an) <= 2, $"{typing} {txSet} {gone}");

        // ---- 7. 끄는 중: 자리를 확정하기 전 모습은 안 들어감 ----
        Front(an); await Js(an, "(() => { const T = annotateTest; while (T.state().canUndo) T.undo(); T.setColor('#ff3b30'); T.setWidth(10); T.draw('rect', 100, 100, 300, 250); T.setTool('select'); })()"); await Js(an, "annotateTest.auto.done"); Front(other); await AutoIdle(an); Front(an); await Wait(150);
        var g0 = await Js(an, "annotateTest.screen(100, 175)"); await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(g0[0]), ["y"] = Dn(g0[1]), ["button"] = "none" }); await Js(an, "annotateTest.auto.edit++"); await Mouse(an, "mousePressed", Dn(g0[0]), Dn(g0[1]));
        for (int i = 1; i <= 5; i++) await Cdp(an, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = Dn(g0[0]) + i * 20, ["y"] = Dn(g0[1]), ["button"] = "left", ["buttons"] = 1 });
        int dg = Clip.AutoSet; await an.FlushClip(3000); bool dgSet = Clip.AutoSet > dg; string atOld = ClipAt(100, 175); await Mouse(an, "mouseReleased", Dn(g0[0]) + 100, Dn(g0[1])); await Wait(100);
        Check("도형을 끄는 중에는 끌기 전 자리로 넣고, 화면의 끌기는 이어짐", dgSet && atOld == Red && Dn(await Js(an, "annotateTest.auto.edit - annotateTest.auto.done")) >= 1, $"{dgSet} {atOld}");
        await an.FlushClip(3000);

        // ---- 8. 편집 뒤 다른 곳에서 복사한 것은 덮지 않음 ----
        await Js(an, "annotateTest.setTool('rect'), annotateTest.draw('rect', 60, 60, 200, 200)"); await Wait(30); ForeignCopy("KEEP-2"); int k0 = Clip.AutoSkip; await an.FlushClip(3000); Front(other); await Wait(500); Front(an); await Wait(200);
        Check("편집 뒤 다른 프로그램에서 복사하면 자동 복사가 덮지 않음", ClipText() == "KEEP-2" && Clip.AutoSkip == k0 + 1, $"{ClipText()} {Clip.AutoSkip - k0}");
        Front(other); await Wait(300); Front(an); await Wait(200); Front(other); await Wait(300); Check("그 뒤 편집하지 않고 창을 오가도 그대로", ClipText() == "KEEP-2", ClipText());
        Front(an); await Js(an, "annotateTest.draw('rect', 80, 80, 220, 220)"); await an.FlushClip(3000); Check("다시 편집하면 새 그림이 들어감", await ClipGap(an) <= 2, ClipText());

        // ---- 9. 편집 창 둘: 나중에 편집한 것이 이김 ----
        var img2 = Path.Combine(Store.DataDir, "history", "cap-auto2.png"); using (var b = PatternForm.Make(640, 400)) b.Save(img2, System.Drawing.Imaging.ImageFormat.Png);
        var an2 = await Open(img2); await Js(an, "annotateTest.draw('rect', 90, 90, 230, 230)"); await Wait(40); await Js(an2, "annotateTest.draw('rect', 90, 90, 230, 230)"); await Wait(40); await an.FlushClip(3000); await an2.FlushClip(3000); await Wait(300);
        string two; using (var b = ClipPngBmp()) two = $"{b?.Width}x{b?.Height}"; Check("창 두 개: 앞 창 그림이 먼저 들어가도 나중에 편집한 창의 그림이 남음", two == "640x400", two);
        await Js(an2, "annotateTest.draw('rect', 100, 90, 230, 230)"); an2.Close(); await Until(() => !EditorForm.Open.Contains(an2), 5000);

        // ---- 10. 다른 프로그램이 클립보드를 잡고 있을 때 · 수동 복사 ----
        await Js(an, "annotateTest.draw('rect', 95, 90, 230, 230)"); await Wait(30); int lk = Clip.AutoSet; var hold = new ManualResetEventSlim(); var th = new Thread(() => { OpenClipboard(IntPtr.Zero); hold.Set(); Thread.Sleep(350); CloseClipboard(); }); th.Start(); hold.Wait(); await an.FlushClip(3000);
        Check("다른 프로그램이 클립보드를 0.35초 잡고 있어도 풀리면 들어감", Clip.AutoSet == lk + 1 && await ClipGap(an) <= 2, Clip.AutoSet - lk);
        ForeignCopy("KEEP-3"); int mc = Calls("copyImageToClipboard"); await RealClick(an, "#copy"); await Until(() => ClipText() != "KEEP-3", 4000); await Wait(200);
        Check("수동 [복사]는 그대로: 편집이 없어도 넣고 '복사됨' 알림", Calls("copyImageToClipboard") == mc + 1 && await ClipGap(an) <= 2 && Sn(await Js(an, "document.querySelector('.toast').textContent")) == "복사됨");

        // ---- 10-2. 확정하지 않은 텍스트 뒤에 복사한 것 · 수동 복사 도중의 편집 · 창 두 개의 반대 순서 ----
        async Task Type(string t)
        {
            Front(an); await Js(an, "annotateTest.setTool('text')"); var q = await Js(an, "annotateTest.screen(420, 330)"); await Mouse(an, "mousePressed", Dn(q[0]), Dn(q[1])); await Mouse(an, "mouseReleased", Dn(q[0]), Dn(q[1]));
            await Cdp(an, "Input.insertText", new JsonObject { ["text"] = t }); await Wait(80);
        }
        const string Typing = "!!document.querySelector('.ted')";
        await Type("캡처 앞 글자"); using (var shot = PatternForm.Make(320, 240)) Clip.SetImage(shot); uint q0 = Seq; bool open1 = B(await Js(an, Typing)); Front(other); await Until(() => false, 700); bool shut = !B(await Js(an, Typing));
        Check("텍스트를 확정하지 않은 채 새로 캡처한 그림은 창을 벗어나도 안 덮음", open1 && shut && Seq == q0, $"{open1} {shut} {q0}→{Seq}");
        await Type("글자 복사"); foreach (var (k, cmd) in new[] { ("a", "selectAll"), ("c", "copy") }) foreach (var t in new[] { "rawKeyDown", "keyUp" }) await Cdp(an, "Input.dispatchKeyEvent", new JsonObject { ["type"] = t, ["key"] = k, ["code"] = "Key" + k.ToUpperInvariant(), ["windowsVirtualKeyCode"] = k == "a" ? 65 : 67, ["modifiers"] = 2, ["commands"] = t == "rawKeyDown" ? new JsonArray(cmd) : new JsonArray() });
        await Until(() => ClipText() == "글자 복사", 3000); Front(other); await Wait(700); Check("입력 칸에서 Ctrl+C로 복사한 글자는 창을 벗어나도 안 덮음", ClipText() == "글자 복사" && !B(await Js(an, Typing)), ClipText());
        await Js(an, "annotateTest.draw('rect', 70, 70, 210, 210)"); await Type("이어서"); await Js(an, "annotateTest.pump()"); int ty = Clip.AutoSet; bool open2 = B(await Js(an, Typing)); Front(other); await Until(() => Clip.AutoSet > ty, 3000); await AutoIdle(an);
        Check("글자를 친 뒤 앞선 편집의 자동 복사가 들어가도, 창을 벗어나면 그 글자까지 들어감", open2 && Clip.AutoSet == ty + 1 && await ClipGap(an) <= 2, $"{open2} {Clip.AutoSet - ty}");
        Front(an); var mid = new List<string>();
        foreach (var (name, js) in new[] { ("도형", "T.draw('rect', 30, 30, 260, 180)"), ("실행 취소", "T.undo()"), ("보내는 중인 자동 복사 + 도형", "") })
        {
            await Js(an, "(() => { const T = annotateTest, C = () => document.getElementById('copy').click(); " + (js == "" ? "T.draw('rect', 35, 35, 270, 190); T.pump(); C(); T.draw('rect', 45, 45, 290, 200);" : $"C(); {js};") + " })()");
            await an.FlushClip(5000); await AutoIdle(an); if (await ClipGap(an) > 2) mid.Add(name); await Wait(100);
        }
        Check("수동 복사를 처리하는 사이 끝낸 편집도 이어서 들어감", mid.Count == 0, string.Join(", ", mid));
        an2 = await Open(img2); await Js(an, "annotateTest.draw('rect', 90, 95, 230, 230)"); await Wait(40); await Js(an2, "annotateTest.draw('rect', 90, 95, 230, 230)"); await Wait(20); await an2.FlushClip(3000); await an.FlushClip(3000); await Wait(300);
        using (var b = ClipPngBmp()) two = $"{b?.Width}x{b?.Height}"; Check("창 두 개: 나중에 편집한 창이 먼저 들어가도 앞 창이 덮지 않음", two == "640x400", two); an2.Close(); await Until(() => !EditorForm.Open.Contains(an2), 5000);

        // ---- 10-3. [새 캡처]: 남긴 편집 창을 오가도 새 캡처가 클립보드에 남음 ----
        Front(an); await Js(an, "annotateTest.setColor('#ff3b30'), annotateTest.setWidth(10), annotateTest.draw('rect', 110, 90, 330, 330)"); int rc = Clip.AutoSet; Store.S.afterCapture = "annotate"; string atOpen = ""; CaptureOverlay.TestGrab = r => { atOpen = ClipAt(220, 90); return PatternForm.Make(r.Width, r.Height); };
        await RealClick(an, "#recapture"); var ro = await WaitOverlay(); if (ro != null) Drag(ro, new Rectangle(ro.Area.X + 40, ro.Area.Y + 40, 320, 240)); await Until(() => EditorForm.Open.Count(x => x.Page == "annotate" && x.Ready) == 2, 15000); await Wait(500); uint rs = Seq; var rn = EditorForm.Open.LastOrDefault(x => x.Page == "annotate" && x != an);
        Front(an); await Wait(250); Front(other); await Wait(250); if (rn != null) Front(rn); await Wait(250); Front(other); await Wait(250); string size; using (var c = Clipboard.GetImage()) size = $"{c?.Width}x{c?.Height}";
        Check("새 캡처: 화면을 찍기 전에 편집이 클립보드에 들어가고, 그 뒤 남은 편집 창을 오가도 새 캡처가 그대로", Clip.AutoSet == rc + 1 && atOpen == Red && rn != null && Seq == rs && size == "320x240", $"{Clip.AutoSet - rc} {atOpen} {rs}→{Seq} {size}");
        CaptureOverlay.TestGrab = null; if (rn != null) { rn.Close(); await Until(() => !EditorForm.Open.Contains(rn), 5000); }

        // ---- 11. 편집 직후 닫기 · 끄기 ----
        await Js(an, "annotateTest.setColor('#34c759'), annotateTest.draw('rect', 300, 300, 500, 400)"); an.Close(); await Closed(); Check("편집 직후 창을 닫아도 마지막 편집이 들어감", ClipAt(400, 300) == "ff34c759", ClipAt(400, 300));

        // ---- 12. 큰 그림: 전환 뒤 반영까지 · 연속 편집 중 화면 끊김 · 프로그램이 멈춘 시간 ----
        foreach (var (w, h) in new[] { (1920, 1080), (3840, 2160), (5120, 1440) })
        {
            var big = Path.Combine(Store.DataDir, "history", $"cap-auto-{w}.png");
            using (var b = PatternForm.Make(w, h)) b.Save(big, System.Drawing.Imaging.ImageFormat.Png);
            an = await Open(big); await Js(an, "(() => { const w = window.setTimeout; window.setTimeout = (f, ms, ...a) => w(f, ms === 150 ? 60000 : ms, ...a); })()"); var ms = await Leave(an, 6, () => { Front(other); return Task.CompletedTask; }); double ui = Clip.AutoUiMs; an.Close(); await Closed();
            an = await Open(big); Front(an); await Wait(300);
            var fr = await Js(an, """
                (async () => { const T = annotateTest, raf = () => new Promise(r => requestAnimationFrame(r)); T.setWidth(10); T.setTool('pen'); await raf(); await raf();
                  const cv = document.getElementById('cv'), P = (t, x, y, b) => { const p = T.screen(x, y); cv.dispatchEvent(new PointerEvent(t, { bubbles: true, pointerId: 1, pointerType: 'mouse', clientX: p[0], clientY: p[1], button: t === 'pointermove' ? -1 : 0, buttons: b })); };
                  const gaps = []; let last = performance.now(); const tick = async () => { await raf(); const n = performance.now(); gaps.push(n - last); last = n; };
                  for (let k = 0; k < 8; k++) { P('pointerdown', 200, 150 + k * 100, 1); for (let i = 0; i < 12; i++) { P('pointermove', 200 + i * 100, 150 + k * 100 + 40 * Math.sin(i), 1); await tick(); } P('pointerup', 1300, 150 + k * 100, 0); for (let i = 0; i < 14; i++) await tick(); }
                  const q = [...gaps].sort((a, b) => a - b); return { avg: gaps.reduce((a, b) => a + b) / gaps.length, p95: q[Math.ceil(q.length * .95) - 1], max: q[q.length - 1] }; })()
                """);
            Note($"big{w}", $"전환 뒤 {string.Join(" ", ms.Select(x => x.ToString("F0")))}ms · 화면 스레드 {ui:F0}ms · 프레임 평균 {Dn(fr["avg"]):F1} p95 {Dn(fr["p95"]):F1} 최대 {Dn(fr["max"]):F1}ms");
            Check($"{w}×{h}: 전환 뒤 {(w > 1920 ? 500 : 250)}ms 안 반영, 연속 획 프레임 p95 34ms 이하, 클립보드에 넣는 동안 멈춤 100ms 이하", ms[^1] < (w > 1920 ? 500 : 250) && Dn(fr["p95"]) <= 34 && ui <= 100, result[$"big{w}"]);
            an.Close(); await Closed();
        }
        other.Close();
        // 프로그램을 끌 때(트레이 종료·--quit)도 마지막 편집을 넣고 꺼진다: 이 시험 뒤 App.Quit이 부르는 것과 같은 길
        an = await Open(img); await Js(an, "annotateTest.setColor('#0a84ff'), annotateTest.draw('rect', 300, 300, 500, 400)"); await an.FlushClip(EditorForm.FlushWait); Check("끄기 직전 마지막 편집이 들어감", ClipAt(400, 300) == "ff0a84ff", ClipAt(400, 300));
        await Js(an, "annotateTest.draw('rect', 310, 300, 500, 400)"); Log.Info("시험: 편집을 남긴 채 끔"); // 이어서 App.Quit. 이 줄 뒤에 '자동 복사 들어감 800x500'이 있어야 한다(run-test.sh가 확인)
    }

    /// <summary>편집 창의 [새 캡처]: 창을 숨긴 뒤 캡처, 취소하면 복원, 끝나면 저장 안 한 편집이 있는 창만 남김. 도구 줄 배치</summary>
    static async Task Recapture()
    {
        UseTestFolders(); Store.S.afterCapture = "annotate"; Store.Save();
        var img = Path.Combine(Store.DataDir, "history", "cap-re.png"); Directory.CreateDirectory(Path.GetDirectoryName(img)); using (var b = PatternForm.Make(800, 500)) b.Save(img, System.Drawing.Imaging.ImageFormat.Png);
        EditorForm an = null; bool seen = false; int grabs = 0; // 화면을 찍는 순간 편집 창이 보였는가
        CaptureOverlay.TestGrab = r => { grabs++; seen |= All().Any(x => x.Visible); return PatternForm.Make(r.Width, r.Height); };
        void Pick(CaptureOverlay o) => Drag(o, new Rectangle(o.Area.X + 40, o.Area.Y + 40, 320, 240));
        async Task<EditorForm> Open() { var e = await OpenReady("annotate", img); await Js(e, "annotateTest.ready"); await Js(e, "__until(() => !document.getElementById('recapture').disabled, 5000)"); return e; }
        EditorForm[] All() => EditorForm.Open.Where(x => x.Page == "annotate").ToArray();
        const string Shapes = "annotateTest.state().shapes";

        // ---- 도구 줄 ----
        an = await Open(); var wrong = new List<string>();
        foreach (var w in new[] { 720, 980, 1280, 1700 })
        {
            an.Size = new Size(w, 640); await Wait(250);
            var t = await Js(an, "(() => { const R = e => e.getBoundingClientRect(), all = [...document.querySelectorAll('#bar button')].map(R), n = document.getElementById('recapture'), c = R(n), hit = document.elementFromPoint(c.x + c.width / 2, c.y + c.height / 2) === n; let over = 0; for (let i = 0; i < all.length; i++) for (let j = i + 1; j < all.length; j++) { const a = all[i], b = all[j]; if (a.left < b.right - .5 && b.left < a.right - .5 && a.top < b.bottom - .5 && b.top < a.bottom - .5) over++; } const bar = document.getElementById('bar'); const h = bar.offsetHeight; n.style.display = 'none'; const h0 = bar.offsetHeight; n.style.display = ''; return { out: all.filter(b => b.right > innerWidth + .5 || b.left < 0).length, over, hit, h, h0, wide: bar.scrollWidth > bar.clientWidth }; })()");
            if (Dn(t["out"]) > 0 || Dn(t["over"]) > 0 || !B(t["hit"]) || B(t["wide"]) || Dn(t["h"]) != Dn(t["h0"])) wrong.Add(w + " " + t.ToJsonString());
            if (w is 720 or 980) await Shot(an, "recapture-" + w);
        }
        Check("도구 줄: 창 폭 720·980·1280·1700에서 넘침·겹침 0, 버튼 추가로 줄이 안 늘어남", wrong.Count == 0, string.Join(" / ", wrong));
        var cr = await Js(an, "(() => { const n = document.getElementById('recapture'), px = c => { const k = document.createElement('canvas').getContext('2d', { willReadFrequently: true }); k.fillStyle = '#121212'; k.fillRect(0, 0, 1, 1); for (const x of c) { k.fillStyle = x; k.fillRect(0, 0, 1, 1); } return [...k.getImageData(0, 0, 1, 1).data].slice(0, 3); }, L = c => { const v = c.map(x => { x /= 255; return x <= .03928 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4; }); return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]; }; const bar = getComputedStyle(document.getElementById('bar')).backgroundColor, s = getComputedStyle(n), bg = L(px([bar, s.backgroundColor])), fg = L(px([bar, s.backgroundColor, s.color])); return (Math.max(bg, fg) + .05) / (Math.min(bg, fg) + .05); })()");
        Check("버튼 글자 명암비 4.5:1 이상", Dn(cr) >= 4.5, $"{Dn(cr):F1}");

        // ---- 편집 후 누름 → 자동 복사 먼저 → 숨김 → 취소하면 복원 ----
        an.Size = new Size(1100, 700); await Wait(200); var at = an.Bounds; await Js(an, "(() => { const w = window.setTimeout; window.setTimeout = (f, ms, ...a) => w(f, ms === 150 ? 60000 : ms, ...a); })()"); // 예약(150ms)이 대신 넣지 못하게 막아 누를 때 넣는 것만 본다
        await Js(an, "annotateTest.setTool('rect'), annotateTest.draw('rect', 100, 100, 300, 250)"); int a0 = Clip.AutoSet;
        await RealClick(an, "#recapture"); var ov = await WaitOverlay(); bool first = Clip.AutoSet == a0 + 1, hidden = !an.Visible;
        bool again = App.Capturing; ov?.Cancel(); await Wait(300); bool drew = Dn(await Js(an, Shapes)) == 1 && B(await Js(an, "annotateTest.state().canUndo"));
        Check("누르면 남은 편집을 먼저 클립보드에 넣고 창을 숨긴 뒤 영역 캡처가 열림", ov != null && ov.Mode == "region" && first && hidden && again && grabs == 1 && !seen, $"자동 복사 {first} 숨김 {hidden} 찍을 때 보임 {seen}");
        Check("취소하면 편집 창이 같은 자리에 편집 내용·실행 취소까지 그대로 돌아옴", an.Visible && !an.IsDisposed && an.Bounds == at && drew && !App.Capturing && All().Length == 1, $"{an.Visible} {an.Bounds} {drew}");
        await RealClick(an, "#undo"); Check("돌아온 창에서 바로 편집 가능", Dn(await Js(an, Shapes)) == 0);
        async Task CloseNew() { foreach (var x in All()) if (x != an) x.Close(); await Until(() => All().Length == 1, 5000); }
        await RealClick(an, "#recapture"); ov = await WaitOverlay(); Pick(ov); await Until(() => All().Length == 2 && All()[1].Ready, 15000); await Wait(300); Check("모두 실행 취소한 창도 남아 다시 실행 가능", All().Length == 2 && an.Visible && !B(await Js(an, "document.getElementById('redo').disabled")), All().Length); await CloseNew();
        await RealClick(an, "#redo"); await Wait(300);

        // ---- 저장 안 한 편집이 있으면 남김 ----
        await RealClick(an, "#recapture"); ov = await WaitOverlay(); Pick(ov); await Until(() => All().Length == 2 && All()[1].Ready, 15000); await Wait(400);
        var nw = All().FirstOrDefault(x => x != an); Check("새로 캡처하면 새 편집 창이 열리고, 저장 안 한 편집이 있는 창은 남음", nw != null && an.Visible && Dn(await Js(an, Shapes)) == 1 && Dn(await Js(nw, "annotateTest.ready.then(() => annotateTest.state().width)")) == 320 && !seen && Clip.Last == "image:320x240", $"{All().Length} {Clip.Last}");
        if (nw != null)
        {
            await Js(nw, Prep); await Js(nw, "annotateTest.ready"); await Js(nw, "__until(() => !document.getElementById('recapture').disabled, 5000)"); await RealClick(nw, "#recapture"); ov = await WaitOverlay(); bool both = !an.Visible && !nw.Visible; ov?.Cancel(); await Wait(300);
            Check("편집 창이 둘이면 둘 다 숨기고 찍고, 취소하면 둘 다 돌아옴", ov != null && both && !seen && an.Visible && nw.Visible, $"{both} {seen} {an.Visible} {nw.Visible}");
            await RealClick(nw, "#recapture"); ov = await WaitOverlay(); Pick(ov); await Until(() => nw.IsDisposed && All().Length == 2 && All()[1].Ready, 15000); await Wait(300); Check("둘 중 편집하지 않은 창에서 새로 캡처하면 그 창만 닫히고 다른 창은 돌아옴", nw.IsDisposed && an.Visible && !seen && All().Length == 2, All().Length);
        }
        await CloseNew();
        // ---- 저장했거나 편집이 없으면 닫음 ----
        int f0 = Directory.GetFiles(Store.CaptureFolder(), "*.png").Length; await Js(an, "document.getElementById('save').click()"); await Until(() => Directory.GetFiles(Store.CaptureFolder(), "*.png").Length > f0, 5000); await Js(an, "__until(() => !document.getElementById('recapture').disabled, 5000)"); await Wait(150);
        await RealClick(an, "#recapture"); ov = await WaitOverlay(); Pick(ov); bool closed = await Until(() => an.IsDisposed && All().Length == 1, 15000); Check("저장한 창은 새 캡처 뒤 닫힘", closed && !seen, All().Length);
        an = All()[0]; await Until(() => an.Ready, 15000); await Js(an, Prep); await Js(an, "annotateTest.ready"); await Js(an, "__until(() => !document.getElementById('recapture').disabled, 5000)");
        var prev = an; await RealClick(an, "#recapture"); ov = await WaitOverlay(); Pick(ov); closed = await Until(() => prev.IsDisposed && All().Length == 1, 15000); Check("편집하지 않은 창은 새 캡처 뒤 닫힘", closed && !seen, All().Length);

        // ---- 화면 찍기 실패 · 캡처 뒤 동작이 알림일 때 · 최대화 ----
        an = All()[0]; await Until(() => an.Ready, 15000); await Js(an, Prep); await Js(an, "annotateTest.ready"); await Js(an, "__until(() => !document.getElementById('recapture').disabled, 5000)"); var good = CaptureOverlay.TestGrab; CaptureOverlay.TestGrab = r => throw new InvalidOperationException("시험");
        await RealClick(an, "#recapture"); await Until(() => an.Visible && !App.Capturing, 3000); await Wait(400); Check("화면을 못 찍으면 편집 창이 돌아오고 다음 캡처 가능", an.Visible && !App.Capturing && Overlay() == null); CaptureOverlay.TestGrab = good; Toast.CloseCurrent();
        an.WindowState = FormWindowState.Maximized; await Wait(200); await RealClick(an, "#recapture"); ov = await WaitOverlay(); ov.Cancel(); await Wait(300); Check("최대화한 창은 최대화로 돌아옴", an.Visible && an.WindowState == FormWindowState.Maximized, an.WindowState); an.WindowState = FormWindowState.Normal; await Wait(200);
        Store.S.afterCapture = "popup"; await RealClick(an, "#recapture"); ov = await WaitOverlay(); Pick(ov); closed = await Until(() => an.IsDisposed && Toast.Current != null, 8000); Check("캡처 뒤 동작이 '복사 후 알림'이면 알림이 뜨고 편집하지 않은 창은 닫힘", closed && Toast.ButtonNames().Contains("편집"), string.Join(",", Toast.ButtonNames()));
        Toast.CloseCurrent(); CaptureOverlay.TestGrab = null;
    }

    /// <summary>실제 마우스 누르기. 안쪽 화면(앱 설정·오디오 합성 iframe)이면 그 자리만큼 옮겨 누른다</summary>
    static async Task ClickIn(EditorForm f, string sel)
    {
        var p = await Js(f, $"(async () => {{ const e = document.querySelector({Q(sel)}); e.scrollIntoView({{ block: 'center' }}); await new Promise(r => setTimeout(r, 120)); const b = e.getBoundingClientRect(), o = window.frameElement ? window.frameElement.getBoundingClientRect() : {{ left: 0, top: 0 }}; return [o.left + b.left + b.width / 2, o.top + b.top + b.height / 2]; }})()");
        await Mouse(f, "mouseMoved", Dn(p[0]), Dn(p[1])); await Mouse(f, "mousePressed", Dn(p[0]), Dn(p[1])); await Mouse(f, "mouseReleased", Dn(p[0]), Dn(p[1])); await Wait(150);
    }

    /// <summary>경로가 연결된 칸마다 폴더 열기 · 위치 변경: 앱 설정(캡처·GIF·MP4·FFmpeg·데이터 폴더), 편집기 설정(GIF·영상), 오디오 합성 저장 위치</summary>
    static async Task FolderButtons()
    {
        UseTestFolders();
        // ---- 앱 설정 ----
        var se = await OpenReady("settings"); await Js(se, "settingsTest.reload()");
        var names = Sn(await Js(se, "[...document.querySelectorAll('#folderRows .row')].map(r => r.querySelector('.k').textContent + ':' + [...r.querySelectorAll('.act button')].map(b => b.textContent).join('·')).join(' / ')"));
        Check("앱 설정 저장 폴더 3줄에 폴더 열기·위치 변경·해제", names == "캡처:폴더 열기·위치 변경·해제 / GIF:폴더 열기·위치 변경·해제 / MP4:폴더 열기·위치 변경·해제", names);
        string[] kinds = { "capture", "gif", "video" }; var bad = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            var dir = Path.Combine(Store.DataDir, "out", "연결 " + kinds[i]); Directory.CreateDirectory(dir);
            Dialogs.TestAnswers.Enqueue(dir); await ClickIn(se, $"#folderRows .row:nth-child({i + 1}) [data-act=pick]"); await Until(() => PathGuard.Same(Store.Folders()[kinds[i]], dir), 4000); await Wait(400);
            Explorer.Last = null; await ClickIn(se, $"#folderRows .row:nth-child({i + 1}) [data-act=open]"); await Until(() => Explorer.Last != null, 3000); if (!PathGuard.Same(Explorer.Last ?? "", dir)) bad.Add($"{kinds[i]} 열기 {Explorer.Last}");
            // 선택 창에서 취소하면 그대로
            Dialogs.TestAnswers.Enqueue(null); await ClickIn(se, $"#folderRows .row:nth-child({i + 1}) [data-act=pick]"); await Wait(500); if (!PathGuard.Same(Store.Folders()[kinds[i]], dir)) bad.Add($"{kinds[i]} 취소");
            // 연결된 폴더가 지워졌으면 다시 만들어 연다
            Directory.Delete(dir); Explorer.Last = null; await ClickIn(se, $"#folderRows .row:nth-child({i + 1}) [data-act=open]"); await Until(() => Explorer.Last != null, 3000); if (!PathGuard.Same(Explorer.Last ?? "", dir) || !Directory.Exists(dir)) bad.Add($"{kinds[i]} 없는 폴더 {Explorer.Last}");
        }
        Check("캡처·GIF·MP4: 위치 변경이 저장되고, 폴더 열기가 그 폴더를 열고, 취소하면 그대로, 없는 폴더는 만들어 엶", bad.Count == 0, string.Join(" / ", bad));
        await Shot(se, "folders-settings"); var big = se.Size; se.Size = new Size(960, 650); await Wait(400);
        var fits = Sn(await Js(se, "[...document.querySelectorAll('#folderRows .row')].map(r => { const a = r.querySelector('.act').getBoundingClientRect(), v = r.querySelector('.path').getBoundingClientRect(); return a.right <= innerWidth && (v.right <= a.left + 1 || v.top >= a.bottom - 1 || v.bottom <= a.top + 1); }).join()"));
        Check("좁은 창 960×650에서도 경로와 단추가 안 겹치고 안 잘림", fits == "true,true,true", fits); await Shot(se, "folders-narrow"); se.Size = big; await Wait(300);
        Store.SetFolder("capture", Path.Combine(Store.DataDir, "settings.json", "sub")); Explorer.Last = null; await ClickIn(se, "#folderRows .row:nth-child(1) [data-act=open]"); await Until(() => Explorer.Last != null, 3000);
        bool told = B(await Js(se, "__until(() => (document.querySelector('.toast') || {}).textContent?.includes('대신 저장되는 폴더'), 2000)")); Check("쓸 수 없는 폴더면 실제로 저장되는 앱 폴더를 열고 알림", told && PathGuard.Same(Explorer.Last ?? "", Path.Combine(Store.DataDir, "saved", "capture")), $"{told} {Explorer.Last}");
        var usb = Path.Combine(Store.DataDir, "out", "usb"); File.WriteAllText(usb, ""); Store.SetFolder("capture", Path.Combine(usb, "캡처")); Store.CaptureFolder(); File.Delete(usb); Explorer.Last = null; await ClickIn(se, "#folderRows .row:nth-child(1) [data-act=open]"); await Until(() => Explorer.Last != null, 3000);
        await Wait(400); bool mark = B(await Js(se, "document.querySelector('#folderRows .st.warn').hidden")); Check("못 쓰던 폴더가 다시 연결되면 바로 그 폴더를 열고 '쓰기 불가' 표시도 지움", mark && PathGuard.Same(Explorer.Last ?? "", Path.Combine(usb, "캡처")), $"{mark} {Explorer.Last}");
        Store.SetFolder("capture", ""); Explorer.Last = null; await ClickIn(se, "#folderRows .row:nth-child(1) [data-act=open]"); await Until(() => Explorer.Last != null, 3000); Check("기본 위치도 열림", PathGuard.Same(Explorer.Last ?? "", Store.CaptureFolder()), Explorer.Last);
        Explorer.Last = null; await ClickIn(se, "#dataOpen"); await Until(() => Explorer.Last != null, 3000);
        var data = Sn(await Js(se, "[...document.querySelector('#dataDir').closest('.row').querySelectorAll('.v span, .act button, .k .info')].map(x => x.dataset.tip || x.textContent).join('|')"));
        Check("데이터 폴더: 폴더 열기, 고정 위치 표시와 변경할 수 없는 이유", PathGuard.Same(Explorer.Last ?? "", Store.DataDir) && data.Contains("고정 위치") && data.Contains("변경할 수 없음"), $"{Explorer.Last} {data}");
        var ff = await Js(se, "(() => { const p = document.querySelector('#ffPath').textContent, b = [...document.querySelector('#ffPath').closest('.row').querySelectorAll('.act button')]; return { p, names: b.map(x => x.textContent).join('·'), off: b[0].disabled }; })()"); Explorer.Last = null;
        if (Sn(ff["p"]) != "") { await ClickIn(se, "#ffOpen"); await Until(() => Explorer.Last != null, 3000); }
        Check("FFmpeg 위치: 폴더 열기·위치 변경(FFmpeg가 없으면 폴더 열기 꺼짐)", Sn(ff["names"]) == "폴더 열기·위치 변경" && (Sn(ff["p"]) == "" ? B(ff["off"]) : PathGuard.Same(Explorer.Last ?? "", Sn(ff["p"]))), $"{ff.ToJsonString()} {Explorer.Last}");
        se.Close(); await Until(() => App.Find("editor") == null, 4000); UseTestFolders();

        // ---- 편집기 설정 ----
        var ed = await OpenReady("editor"); await Js(ed, "document.querySelector('.nav[data-tab=about]').click()"); await Wait(400);
        foreach (var (kind, cap) in new[] { ("gif", "Gif"), ("video", "Video") })
        {
            await Js(ed, $"$('clear{cap}ExportFolder').click()"); await Until(() => Store.Folders()[kind] == "", 3000); await Wait(200); Explorer.Last = null; await ClickIn(ed, $"#csOpen{cap}Folder"); await Wait(300); var none = Sn(await Js(ed, "$('exportFolderStatus').textContent")); bool quiet = Explorer.Last == null;
            var dir = Path.Combine(Store.DataDir, "out", "편집기 " + kind); Directory.CreateDirectory(dir); Dialogs.TestAnswers.Enqueue(dir); await ClickIn(ed, $"#pick{cap}ExportFolder"); await Until(() => PathGuard.Same(Store.Folders()[kind], dir), 3000); await Wait(200);
            await ClickIn(ed, $"#csOpen{cap}Folder"); await Until(() => Explorer.Last != null, 3000); var row = Sn(await Js(ed, $"[...$('{kind}ExportFolder').parentElement.querySelectorAll('button')].map(b => b.textContent).join('·')"));
            Check($"편집기 설정 {kind}: 폴더 열기·위치 변경·해제, 미설정이면 안내", row == "폴더 열기·위치 변경·해제" && none == "저장 폴더 미설정" && quiet && PathGuard.Same(Explorer.Last ?? "", dir), $"{row} {none} {Explorer.Last}");
        }
        Store.SetFolder("gif", Path.Combine(Store.DataDir, "settings.json", "sub")); Explorer.Last = null; await ClickIn(ed, "#csOpenGifFolder"); await Wait(400); var no = Sn(await Js(ed, "$('exportFolderStatus').textContent")); Check("편집기 설정: 연결된 폴더를 못 쓰면 다른 폴더를 열지 않고 알림", Explorer.Last == null && no.Contains("폴더 열기 실패"), $"{no} {Explorer.Last}");
        await Shot(ed, "folders-editor"); ed.Close(); await Until(() => App.Find("editor") == null, 4000); UseTestFolders();

        // ---- 오디오 합성 저장 위치 ----
        var mx = await OpenReady("mux"); bool off = B(await Js(mx, "document.getElementById('outOpen').disabled"));
        Dialogs.TestAnswers.Enqueue(Sample); await Js(mx, "document.getElementById('videoBtn').click()"); await Js(mx, "__until(() => !document.getElementById('outOpen').disabled, 8000)");
        Explorer.Last = null; await ClickIn(mx, "#outOpen"); await Until(() => Explorer.Last != null, 3000); bool toDefault = PathGuard.Same(Explorer.Last ?? "", Store.VideoFolder());
        var to = Path.Combine(Store.DataDir, "out", "합성 결과"); Directory.CreateDirectory(to); Dialogs.TestAnswers.Enqueue(Path.Combine(to, "결과.mp4")); await ClickIn(mx, "#saveBtn"); await Wait(500); Explorer.Last = null; await ClickIn(mx, "#outOpen"); await Until(() => Explorer.Last != null, 3000);
        var fit = Sn(await Js(mx, "(() => { const o = document.querySelector('.out'), n = document.getElementById('outName'); return [o.scrollWidth <= o.clientWidth, n.clientWidth].join('|'); })()"));
        Check("오디오 합성: 저장 위치 폴더 열기·위치 변경, 영상이 없으면 꺼짐", off && toDefault && PathGuard.Same(Explorer.Last ?? "", to), $"{off} {toDefault} {Explorer.Last}");
        Check("오디오 합성: 저장 위치 줄이 안 넘치고 이름이 80px 이상 보임", fit.StartsWith("true") && double.Parse(fit.Split('|')[1]) >= 80, fit);
        await Shot(mx, "folders-mux"); mx.Close();
    }
}
