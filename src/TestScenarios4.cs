using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace CapStudio;

// 시험 시나리오 4(2026-12-22 Head 항목 634): 창을 여는 첫 순간에 옛 GIF Studio 화면(보라색)이 보이지 않는지
static partial class TestRunner
{
    /// <summary>화면 그림에서 보라 계열 픽셀 비율(%)과 바탕색(#121212)이 아닌 픽셀 비율(%). 아무것도 빼지 않고 전부 센다</summary>
    static (double purple, double notPage) FirstPaintPixels(byte[] png)
    {
        using var ms = new MemoryStream(png); using var b = new Bitmap(ms); int n = 0, other = 0, tot = 0;
        for (int y = 0; y < b.Height; y += 3) for (int x = 0; x < b.Width; x += 3)
            {
                tot++; var c = b.GetPixel(x, y); float h = c.GetHue(), s = c.GetSaturation(), l = c.GetBrightness();
                if (Math.Abs(c.R - 0x12) > 2 || Math.Abs(c.G - 0x12) > 2 || Math.Abs(c.B - 0x12) > 2) other++;
                if (h >= 240 && h <= 320 && s > .2f && l > .12f && l < .92f) n++;
            }
        return (n * 100.0 / tot, other * 100.0 / tot);
    }

    static async Task FirstPaint()
    {
        UseTestFolders();
        var ed = await OpenReady("editor"); var cw = ed.View.CoreWebView2;
        await Wait(500);
        var done = FirstPaintPixels(File.ReadAllBytes(await Shot(ed, "firstpaint-done")));
        Note("done", $"보라 {done.purple:0.000}% 바탕 아님 {done.notPage:0.0}%");
        Check("다 열린 화면: 내용이 보임(가림이 풀림)", done.notPage > 3, done.notPage);

        // 1) 느린 PC 흉내: 화면 맨 끝 스크립트를 하나씩 붙잡아 두고 그동안 화면에 무엇이 그려지는지 찍는다
        var held = new List<(string file, double purple, double notPage)>(); Task work = Task.CompletedTask;
        var paused = cw.GetDevToolsProtocolEventReceiver("Fetch.requestPaused");
        void OnPaused(object s, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            var j = JsonNode.Parse(e.ParameterObjectAsJson); var id = (string)j["requestId"]; var name = Path.GetFileName(new Uri((string)j["request"]["url"]).AbsolutePath);
            work = Hold(work, id, name);
        }
        async Task Hold(Task before, string id, string name)
        {
            await before; await Wait(700);
            try { var png = File.ReadAllBytes(await Shot(ed, "firstpaint-hold-" + name)); var p = FirstPaintPixels(png); held.Add((name, p.purple, p.notPage)); }
            finally { await Cdp(ed, "Fetch.continueRequest", new JsonObject { ["requestId"] = id }); }
        }
        paused.DevToolsProtocolEventReceived += OnPaused;
        await Cdp(ed, "Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*/capstudio-ext.js*" }, new JsonObject { ["urlPattern"] = "*/editor-layout.js*" }) });
        ed.Ready = false; cw.Navigate($"https://{EditorForm.Host}/editor.html");
        var back = await Until(() => ed.Ready, 30000); await work;
        await Cdp(ed, "Fetch.disable"); paused.DevToolsProtocolEventReceived -= OnPaused;
        var heldText = string.Join(" · ", held.Select(h => $"{h.file} 보라 {h.purple:0.00}% 바탕 아님 {h.notPage:0.00}%"));
        Check("배치가 끝나기 전 화면(스크립트 2개를 붙잡음): 바탕색만 보임", back && held.Count == 2 && held.All(h => h.purple == 0 && h.notPage == 0), $"다시 열림 {back} · {heldText}");

        // 2) 실제 속도: 여섯 번 다시 열면서 그려진 프레임을 전부 받아 보라 픽셀을 센다. 글자 가장자리 번짐은 다 열린 화면 값까지 허용
        var frames = new List<byte[]>(); var cast = cw.GetDevToolsProtocolEventReceiver("Page.screencastFrame");
        void OnFrame(object s, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            var j = JsonNode.Parse(e.ParameterObjectAsJson); frames.Add(Convert.FromBase64String((string)j["data"]));
            _ = Cdp(ed, "Page.screencastFrameAck", new JsonObject { ["sessionId"] = j["sessionId"].GetValue<int>() });
        }
        cast.DevToolsProtocolEventReceived += OnFrame;
        double worst = 0; int total = 0, bad = 0;
        for (int i = 0; i < 6; i++)
        {
            frames.Clear(); await Cdp(ed, "Page.startScreencast", new JsonObject { ["format"] = "png", ["everyNthFrame"] = 1 });
            ed.Ready = false; cw.Navigate($"https://{EditorForm.Host}/editor.html"); await Until(() => ed.Ready, 30000); await Wait(700);
            await Cdp(ed, "Page.stopScreencast"); await Wait(100);
            foreach (var png in frames.ToArray())
            {
                total++; var p = FirstPaintPixels(png); worst = Math.Max(worst, p.purple);
                if (p.purple > done.purple + 0.05) { if (bad++ == 0) File.WriteAllBytes(Path.Combine(ShotDir, "firstpaint-bad-frame.png"), png); }
            }
        }
        cast.DevToolsProtocolEventReceived -= OnFrame;
        Check("실제 속도로 6번 다시 불러오기: 보라색이 보인 프레임 0", total >= 6 && bad == 0, $"프레임 {total} 보라 프레임 {bad} 최대 {worst:0.000}%");

        // 3) 배치 스크립트를 못 불러와도 화면이 가려진 채 남지 않음
        await Cdp(ed, "Network.enable"); await Cdp(ed, "Network.setBlockedURLs", new JsonObject { ["urls"] = new JsonArray("*/editor-layout.js*") });
        ed.Ready = false; cw.Navigate($"https://{EditorForm.Host}/editor.html"); await Until(() => ed.Ready, 30000); await Wait(500);
        var noLayout = Sn(await Js(ed, "typeof csLayout")); var fb = FirstPaintPixels(File.ReadAllBytes(await Shot(ed, "firstpaint-nolayout")));
        await Cdp(ed, "Network.setBlockedURLs", new JsonObject { ["urls"] = new JsonArray() });
        Check("배치 스크립트 실패: 가림이 풀려 화면이 보임", noLayout == "undefined" && fb.notPage > 3, $"csLayout {noLayout} 바탕 아님 {fb.notPage:0.0}%");

        // 4) 사용자가 여는 그대로: 창을 닫고 새로 열기 3번. 빨리 열리면 수정 전에도 옛 모양이 안 그려져서 배치 스크립트를 0.4초 늦춰 재현하고,
        //    문서가 생기자마자 심은 스크립트가 그려지는 프레임마다 '새 모양이 되기 전인데 보이는 상태'를 센다
        const string Sampler = """
            window.__fp = { frames: 0, old: 0 };
            (function tick() { const b = document.body; if (b) { __fp.frames++; if (!b.classList.contains('cs-shell') && getComputedStyle(b).opacity !== '0' && b.getBoundingClientRect().height > 0) __fp.old++; } requestAnimationFrame(tick); })();
            """;
        var opens = new List<string>(); int oldFrames = 0; bool allSeen = true;
        for (int i = 0; i < 3; i++)
        {
            ed.Close(); await Until(() => !EditorForm.Open.Contains(ed), 5000); await Wait(300);
            ed = App.OpenWindow("editor", null); var f = ed;
            EditorForm.TestSlowed = 0; EditorForm.TestSlowFile = "editor-layout.js";
            f.View.CoreWebView2InitializationCompleted += (s, e) => { if (e.IsSuccess) _ = f.View.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(Sampler); };
            if (!await Until(() => f.Ready, 30000)) { allSeen = false; break; }
            await Wait(600); var r = await Js(f, "window.__fp ? { frames: __fp.frames, old: __fp.old, shown: getComputedStyle(document.body).opacity } : null");
            if (r == null || EditorForm.TestSlowed != 1 || Dn(r["frames"]) < 5 || Sn(r["shown"]) != "1") allSeen = false;
            oldFrames += r == null ? 0 : (int)Dn(r["old"]); opens.Add(r?.ToJsonString() ?? "못 읽음");
        }
        EditorForm.TestSlowFile = null;
        Check("창 새로 열기 3번(배치 스크립트 0.4초 늦춤): 옛 모양이 보인 프레임 0", opens.Count == 3 && allSeen && oldFrames == 0, string.Join(" ", opens));

        // 5) 다른 창에는 옛 스타일이 없음(글자를 뺀 화면 그림에서 보라 픽셀 0)
        foreach (var page in new[] { "launcher", "settings", "mux" })
        {
            var f = await OpenReady(page); await Wait(300); var p = await PurplePixels(f, await TextlessShot(f, "firstpaint-" + page));
            Check($"{page}: 보라 픽셀 없음", p.purple == 0, $"{p.purple}/{p.total}"); f.Close();
        }
    }
}
