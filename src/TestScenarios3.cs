using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace CapStudio;

// 시험 시나리오 3(2026-12-20 Head 항목 453): 영상·GIF 편집기 한 화면 배치 · 전 화면 CUI(보라색 0) · 실제 클릭
static partial class TestRunner
{
    // 화면 전체에서 보라 계열 색(색상 240~320°, 채도 20% 넘음)과 그라데이션을 찾는다. 영상·썸네일 같은 그림 안은 보지 않는다
    const string PurpleScan = """
        (() => { const cv = document.createElement('canvas'); cv.width = cv.height = 1; const cx = cv.getContext('2d', { willReadFrequently: true });
          const rgba = c => { cx.clearRect(0, 0, 1, 1); cx.fillStyle = '#000'; cx.fillStyle = c; cx.fillRect(0, 0, 1, 1); const d = cx.getImageData(0, 0, 1, 1).data; return [d[0], d[1], d[2], d[3]]; };
          const hsl = ([r, g, b]) => { r /= 255; g /= 255; b /= 255; const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2, d = mx - mn; if (!d) return [0, 0, l]; const s = d / (1 - Math.abs(2 * l - 1)); let h = mx === r ? ((g - b) / d) % 6 : mx === g ? (b - r) / d + 2 : (r - g) / d + 4; h *= 60; if (h < 0) h += 360; return [h, s, l]; };
          const purple = v => { const c = rgba(v); if (c[3] < 20) return false; const [h, s, l] = hsl(c); return h >= 240 && h <= 320 && s > .2 && l > .12 && l < .92; };
          const props = ['color', 'backgroundColor', 'borderTopColor', 'borderRightColor', 'borderBottomColor', 'borderLeftColor', 'outlineColor', 'accentColor', 'caretColor', 'textDecorationColor'];
          const bad = [], grad = [], glow = [];
          const tag = e => e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + (typeof e.className === 'string' && e.className ? '.' + e.className.trim().split(/\s+/).join('.') : '');
          for (const e of document.querySelectorAll('body *')) {
            if (e.closest('svg,script,style,.sw')) continue; // .sw = 편집 창 볼펜 색 견본(쓰는 사람이 고르는 색 자체)
            const s = getComputedStyle(e);
            for (const p of props) { const v = s[p]; if (!v || v === 'auto' || v === 'transparent' || v === 'currentcolor') continue; if (purple(v)) bad.push(tag(e) + ' ' + p + ' ' + v); }
            if (/gradient/.test(s.backgroundImage)) grad.push(tag(e));
            for (const m of (s.boxShadow + ' ' + s.textShadow).matchAll(/rgba?\([^)]*\)/g)) if (purple(m[0])) glow.push(tag(e) + ' ' + m[0]);
          }
          const dots = document.body.innerText.split('●').length - 1;
          const emoji = [...document.querySelectorAll('button,label,summary,h2,h3,.nav,.cs-itabs button')].filter(e => e.getClientRects().length && /[\u{1F300}-\u{1FAFF}\u{2600}-\u{27BF}\u{FE0F}]/u.test(e.textContent)).map(e => tag(e) + ' ' + e.textContent.trim().slice(0, 20));
          return { bad: bad.length, badList: bad.slice(0, 30), grad: grad.length, gradList: grad.slice(0, 6), glow: glow.length, glowList: glow.slice(0, 6), dots, emoji: emoji.length, emojiList: emoji.slice(0, 8) }; })()
        """;
    // 보이는 칸이 창 안에 다 들어와 있는지(스크롤 없이)
    const string Visible = """
        (sel => { const out = {}; for (const s of sel) { const e = document.querySelector(s); if (!e) { out[s] = 'none'; continue; } const r = e.getBoundingClientRect();
            const on = r.width > 4 && r.height > 4 && r.left >= -1 && r.top >= -1 && r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1 && getComputedStyle(e).visibility !== 'hidden';
            // 다른 칸에 가려지지 않았는지: 가운데 점에 실제로 그 요소(또는 그 안)가 있어야 함
            const hit = on ? document.elementFromPoint(r.left + r.width / 2, r.top + Math.min(r.height / 2, 12)) : null;
            const same = hit && (hit === e || e.contains(hit) || hit.contains(e) || (s === "#video" && hit.closest("#drop")) || (e.closest(".timeline-ranges") && hit.closest(".timeline-ranges")));
            out[s] = on && same ? [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)] : 'hidden'; }
          return out; })
        """;

    // 단추 위계(2026-12-21 항목 466): 보이는 단추의 실제 바탕·글자 밝기(겹친 반투명 바탕을 섞어 계산)
    //  꺼진 단추가 켜진 단추보다 밝게 뜨면 안 되고(꺼진 주요 단추 포함), 켜진 주요 단추는 흰 바탕·진한 글자
    const string HierJs = """
        (() => { const cv = document.createElement('canvas'); cv.width = cv.height = 1; const cx = cv.getContext('2d', { willReadFrequently: true });
          // 색 전환(140~180ms) 도중 값을 읽지 않게 잠깐 전환을 끄고 잰다
          const still = document.createElement('style'); still.textContent = '*,*::before,*::after{transition:none!important;animation:none!important}'; document.head.append(still); void document.body.offsetHeight;
          const rgba = c => { cx.clearRect(0, 0, 1, 1); cx.fillStyle = '#000'; cx.fillStyle = c; cx.fillRect(0, 0, 1, 1); const d = cx.getImageData(0, 0, 1, 1).data; return [d[0], d[1], d[2], d[3] / 255]; };
          const over = (t, b) => { const a = t[3]; return [t[0] * a + b[0] * (1 - a), t[1] * a + b[1] * (1 - a), t[2] * a + b[2] * (1 - a), 1]; };
          const bgOf = el => { const st = []; for (let e = el; e; e = e.parentElement) { const c = rgba(getComputedStyle(e).backgroundColor); if (c[3] > 0) { st.push(c); if (c[3] >= .999) break; } }
            let base = [18, 18, 18, 1]; if (st.length && st[st.length - 1][3] >= .999) base = st.pop(); for (let i = st.length - 1; i >= 0; i--) base = over(st[i], base); return base; };
          const lum = c => { const f = v => { v /= 255; return v <= .03928 ? v / 12.92 : Math.pow((v + .055) / 1.055, 2.4); }; return .2126 * f(c[0]) + .7152 * f(c[1]) + .0722 * f(c[2]); };
          const vis = e => { const r = e.getBoundingClientRect(); if (r.width < 2 || r.height < 2) return false; for (let x = e; x; x = x.parentElement) { const s = getComputedStyle(x); if (s.display === 'none' || s.visibility === 'hidden' || +s.opacity === 0) return false; } return true; };
          const fgL = b => { let c = rgba(getComputedStyle(b).color), op = 1; for (let x = b; x; x = x.parentElement) op *= +getComputedStyle(x).opacity; c = [c[0], c[1], c[2], c[3] * op]; return lum(over(c, bgOf(b))); };
          const name = b => b.id || b.textContent.trim().slice(0, 14);
          const B = [...document.querySelectorAll('button')].filter(b => vis(b) && b.textContent.trim() && !b.closest('.sw,.cs-crop-box') && !b.classList.contains('thumb') && !b.classList.contains('busy'));
          const dis = B.filter(b => b.disabled), en = B.filter(b => !b.disabled);
          const lit = b => lum(bgOf(b)) > .5; // 흰 바탕(주요·켜진 토글)
          const prim = en.filter(b => b.classList.contains('primary')), plain = en.filter(b => !lit(b));
          const r3 = x => Math.round(x * 1000) / 1000;
          const disBg = dis.map(b => [name(b), r3(lum(bgOf(b))), r3(fgL(b))]);
          const enFgMin = plain.length ? Math.min(...plain.map(fgL)) : 1;
          queueMicrotask(() => still.remove());
          return { dis: dis.length, disMaxBg: r3(Math.max(0, ...disBg.map(x => x[1]))), disMaxFg: r3(Math.max(0, ...disBg.map(x => x[2]))), enFgMin: r3(enFgMin), enFgMinAt: plain.length ? name(plain.reduce((a, b) => fgL(a) <= fgL(b) ? a : b)) : '',
            prim: prim.map(name), primBgMin: r3(prim.length ? Math.min(...prim.map(b => lum(bgOf(b)))) : 1), primFgMax: r3(prim.length ? Math.max(...prim.map(fgL)) : 0),
            disList: disBg.filter(x => x[1] > .03 || x[2] >= enFgMin).slice(0, 8) }; })()
        """;
    /// <summary>꺼진 단추 ≤ 켜진 단추 밝기, 켜진 주요 단추 흰 바탕(밝기 0.8 이상)·진한 글자(0.05 이하).
    /// needPrimary: 켜진 주요 단추가 1개 이상 있어야 하는 화면. disable: 이 화면에 꺼진 단추가 없을 때 잠깐 끄고 잴 주요 단추(꺼진 주요 단추 반전 확인)</summary>
    internal static async Task<JsonNode> HierCheck(EditorForm f, string page, bool needPrimary = false, string disable = null)
    {
        var h = await Js(f, HierJs);
        bool ok = Dn(h["disMaxBg"]) <= .03 && (Dn(h["dis"]) == 0 || Dn(h["disMaxFg"]) < Dn(h["enFgMin"])) && Dn(h["primBgMin"]) >= .8 && Dn(h["primFgMax"]) <= .05 && (!needPrimary || h["prim"].AsArray().Count >= 1);
        var note = h.ToJsonString();
        if (disable != null)
        {
            var d = await Js(f, $"(() => {{ const b = document.querySelector({Q(disable)}); if (!b) return null; const was = b.disabled; b.disabled = true; window.__hierWas = was; return b.id || b.textContent.trim(); }})()");
            var h2 = await Js(f, HierJs);
            await Js(f, $"(() => {{ const b = document.querySelector({Q(disable)}); if (b) b.disabled = window.__hierWas; }})()");
            ok &= d != null && Dn(h2["dis"]) >= 1 && Dn(h2["disMaxBg"]) <= .03 && Dn(h2["disMaxFg"]) < Dn(h2["enFgMin"]);
            note += $" · {d} 끈 뒤 {h2.ToJsonString()}";
        }
        Check($"{page}: 꺼진 단추가 켜진 단추보다 밝지 않음 · 주요 단추 흰 바탕·진한 글자", ok, note);
        return h;
    }

    static async Task<bool> RealClick(EditorForm f, string selector)
    {
        var r = await Js(f, $"(() => {{ const e = document.querySelector({Q(selector)}); if (!e) return null; const b = e.getBoundingClientRect(); return [b.left + b.width / 2, b.top + Math.min(b.height / 2, 12)]; }})()");
        if (r == null) return false;
        double x = r[0].GetValue<double>(), y = r[1].GetValue<double>();
        foreach (var t in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
            await Cdp(f, "Input.dispatchMouseEvent", new JsonObject { ["type"] = t, ["x"] = x, ["y"] = y, ["button"] = t == "mouseMoved" ? "none" : "left", ["clickCount"] = t == "mouseMoved" ? 0 : 1 });
        await Wait(150);
        return true;
    }

    /// <summary>화면 그림에서 보라 계열 픽셀 수(영상·썸네일·그림 칸은 뺌)</summary>
    static readonly List<string> PurpleAt = new();
    /// <summary>글자를 투명하게 한 화면 그림(ClearType 글자 가장자리의 파랑·빨강 번짐을 보라로 잘못 세지 않게). 글자색은 PurpleScan이 따로 본다</summary>
    static async Task<string> TextlessShot(EditorForm f, string name)
    {
        // 통합 창의 안쪽 화면을 볼 때는 바깥(왼쪽 메뉴) 글자도 같이 투명하게
        const string Hide = "(() => { const s = document.createElement('style'); s.id = '__noText'; s.textContent = '*:not(#__a#__b#__c){color:transparent!important;text-shadow:none!important;caret-color:transparent!important} *:not(#__a#__b#__c)::placeholder{color:transparent!important}'; document.head.append(s); })()";
        const string Show = "document.getElementById('__noText').remove()"; bool two = Scope.TryGetValue(f, out _);
        await Js(f, Hide); if (two) await JsIn(f, null, Hide);
        await Wait(120); var p = await Shot(f, name);
        await Js(f, Show); if (two) await JsIn(f, null, Show);
        return p;
    }
    static async Task<(int purple, int total)> PurplePixels(EditorForm f, string shotPath)
    {
        var masks = await Js(f, "[...document.querySelectorAll('video,canvas,img,.thumb,.source-thumb,#drop,.sw')].filter(e => e.getClientRects().length).map(e => { const r = e.getBoundingClientRect(), o = window.frameElement ? frameElement.getBoundingClientRect() : { left: 0, top: 0 }; return [r.left + o.left, r.top + o.top, r.right + o.left, r.bottom + o.top].map(x => x * devicePixelRatio); })");
        var rects = masks.AsArray().Select(m => RectangleF.FromLTRB((float)m[0].GetValue<double>() - 2, (float)m[1].GetValue<double>() - 2, (float)m[2].GetValue<double>() + 2, (float)m[3].GetValue<double>() + 2)).ToList();
        using var b = new Bitmap(shotPath); int n = 0, tot = 0;
        for (int y = 0; y < b.Height; y += 2) for (int x = 0; x < b.Width; x += 2)
            {
                if (rects.Any(r => r.Contains(x, y))) continue;
                tot++; var c = b.GetPixel(x, y); float h = c.GetHue(), s = c.GetSaturation(), l = c.GetBrightness();
                if (h >= 240 && h <= 320 && s > .2f && l > .12f && l < .92f) { n++; if (PurpleAt.Count < 400 && n % 25 == 1) PurpleAt.Add($"{Path.GetFileNameWithoutExtension(shotPath)}:{x},{y}:{c.R},{c.G},{c.B}"); }
            }
        return (n, tot);
    }

    static async Task Layout()
    {
        UseTestFolders();
        var ed = await OpenReady("editor");
        var lerr = await Js(ed, "window.__csLayoutError || (typeof csLayout === 'object' ? '' : 'csLayout 없음')");
        Check("배치 스크립트 오류 없음", Sn(lerr) == "", lerr);
        if (Sn(lerr) != "") return;
        Check("창 제목: 영상·GIF 편집기", ed.Text.Contains("영상·GIF 편집기") && Sn(await Js(ed, "document.title")).Contains("영상·GIF 편집기"), ed.Text);
        // 빈 화면: 불러오기 단추가 가운데
        var em = await Js(ed, Visible + "(['#empty', '#csEmptyOpen', '#openBtn', '.cs-itabs'])");
        Check("빈 화면: 가운데 '영상 불러오기' + 머리 단추 + 인스펙터 탭", em.AsObject().All(kv => kv.Value is JsonArray), em);
        await Shot(ed, "layout-empty");
        await LoadSample(ed); await Wait(600);

        foreach (var (w, h) in new[] { (1280, 800), (1440, 900) })
        {
            var tag = $"{w}x{h}";
            ed.WindowState = FormWindowState.Normal;
            ed.Size = EditorForm.Dp(new Size(w, h), ed.DeviceDpi); await Wait(900);
            var vp = await Js(ed, "({ w: innerWidth, h: innerHeight, sh: document.scrollingElement.scrollHeight, sw: document.scrollingElement.scrollWidth, fit: csLayout.state().fit })");
            Check($"{tag}: 바깥 스크롤 없음(창 안에 다 들어감)", Dn(vp["sh"]) <= Dn(vp["h"]) + 1 && Dn(vp["sw"]) <= Dn(vp["w"]) + 1, vp);
            foreach (var p in new[] { "edit", "text" })
            {
                await Js(ed, $"csLayout.select('{p}')"); await Wait(350);
                // 안 B(항목 471): 재생 바(타임코드·구간 시작·0.1초·재생·0.1초·구간 끝·전체 씬·음소거) · 동작 줄 · 눈금자 · 썸네일 위 손잡이
                string[] core = { "#video", "#csTc", "#jumpClipStart", "#stepBack", "#play", "#stepForward", "#jumpClipEnd", "#playAll", "#csMute", "#undoEdit", "#redoEdit", "#setStart", "#setEnd", "#csCutToggle", "#csFineBtn", "#csInText", "#csOutText", "#csDur", "#csRuler", "#thumbStrip", "#csTrimStart", "#csTrimEnd", "#csTab-edit", "#csTab-text", "#csTab-scene", "#csTab-export", "#openBtn", "#csGoExport" };
                string[] own = p == "edit" ? new[] { "#rotate", "#flip", "#speed", "#csCropStart", "#brightness" } : new[] { "#layerSelect", "#addLayer", "#overlayText", "#textFont", "#textSize" };
                var all = core.Concat(own).ToArray();
                var vis = await Js(ed, Visible + "(" + new JsonArray(all.Select(x => (JsonNode)x).ToArray()).ToJsonString() + ")");
                var missing = vis.AsObject().Where(kv => kv.Value is not JsonArray).Select(kv => kv.Key).ToList();
                var vr = vis["#video"] as JsonArray; double vh = vr != null ? Dn(vr[3]) : 0;
                Check($"{tag} {(p == "edit" ? "편집" : "텍스트")} 탭: 미리보기 + 재생 바 + 타임라인 + 인스펙터가 스크롤 없이 한 화면에 보임", missing.Count == 0 && vh >= 260, $"영상 높이 {vh} · 안 보임 {string.Join(",", missing)}");
                await Shot(ed, $"layout-{tag}-{p}");
            }
            // 미리보기 높이 실측(항목 471 목표: 1280×800 미리보기 칸 470px 이상·영상 400px 이상, 1440×900 칸 560px 이상·영상 490px 이상. 항목 466 실측 영상 363·463px)
            var ph = await Js(ed, """
                (() => { const d = $('drop').getBoundingClientRect(), v = $('video').getBoundingClientRect(), e = $('editor'), tl = document.querySelector('.timeline').getBoundingClientRect(), bar = $('csTlBar').getBoundingClientRect(), tb = $('csTbar').getBoundingClientRect();
                  const c = s => { const r = document.querySelector(s).getBoundingClientRect(); return r.left + r.width / 2; };
                  return { drop: Math.round(d.height), video: Math.round(v.height), videoW: Math.round(v.width), editorOver: e.scrollHeight - e.clientHeight, docOver: document.scrollingElement.scrollHeight - innerHeight, tlH: Math.round(tl.height), barH: Math.round(bar.height), tbarH: Math.round(tb.height),
                    order: c('#csTc') < c('#jumpClipStart') && c('#jumpClipStart') < c('#stepBack') && c('#stepBack') < c('#play') && c('#play') < c('#stepForward') && c('#stepForward') < c('#jumpClipEnd') && c('#jumpClipEnd') < c('#playAll') && c('#playAll') < c('#csMute'),
                    playCenter: Math.round(c('#play') - (tb.left + tb.width / 2)), h2: getComputedStyle(document.querySelector('#editor>.top h2')).display, msgInHead: !!document.querySelector('#editor>.top #message') }; })()
                """);
            Note($"preview-{tag}", ph);
            bool big = w == 1280 ? Dn(ph["drop"]) >= 470 && Dn(ph["video"]) >= 400 : Dn(ph["drop"]) >= 560 && Dn(ph["video"]) >= 490;
            Check($"{tag}: 미리보기 높이 목표 이상 · 편집 칸·바깥 스크롤 0", big && Dn(ph["editorOver"]) <= 0 && Dn(ph["docOver"]) <= 0, ph);
            Check($"{tag}: 재생 바 한 줄(타임코드 | 구간 시작·0.1초·재생·0.1초·구간 끝 | 전체 씬·음소거, 재생이 가운데) · 타임라인 동작 줄 한 줄", B(ph["order"]) && Math.Abs(Dn(ph["playCenter"])) <= 4 && Dn(ph["barH"]) <= 34 && Dn(ph["tbarH"]) <= 38, ph);
            Check($"{tag}: 머리 줄에 제목·알림 없음(알림은 미리보기 안 토스트)", Sn(ph["h2"]) == "none" && !B(ph["msgInHead"]), ph);
            // 미리보기는 오른쪽 칸을 끝까지 내려도 그대로
            var still = await Js(ed, "(async () => { const p = document.querySelector('.cs-ipane.on'); p.scrollTop = p.scrollHeight; await new Promise(r => setTimeout(r, 200)); const r = $('video').getBoundingClientRect(); const t = document.querySelector('.timeline').getBoundingClientRect(); p.scrollTop = 0; return r.top >= 0 && r.bottom <= innerHeight && t.bottom <= innerHeight + 1; })()");
            Check($"{tag}: 인스펙터를 끝까지 내려도 미리보기·타임라인 그대로", B(still));
            // 미리보기·타임라인 겹침 없음, 타임라인이 미리보기 바로 아래
            var order = await Js(ed, "(() => { const v = $('video').getBoundingClientRect(), d = $('drop').getBoundingClientRect(), t = document.querySelector('.timeline').getBoundingClientRect(), c = $('play').getBoundingClientRect(); return { below: t.top >= d.bottom && c.top >= d.bottom && t.top - d.bottom < 70, inside: v.left >= d.left - 1 && v.right <= d.right + 1 && v.top >= d.top - 1 && v.bottom <= d.bottom + 1, gap: Math.round(t.top - d.bottom) }; })()");
            Check($"{tag}: 타임라인이 미리보기 바로 아래, 영상이 미리보기 칸 안", B(order["below"]) && B(order["inside"]), order);
        }
        // 좁은 창(편집기 최소 크기 960×650 · 1100×700): 재생 바 세 묶음 안 겹침 · 동작 줄 단추 안 겹침·안 잘림(넘치면 줄바꿈) · 바깥 스크롤 0
        await Js(ed, "csLayout.select('edit')");
        foreach (var (w, h) in new[] { (960, 650), (1100, 700) })
        {
            var tag = $"{w}x{h}";
            ed.Size = EditorForm.Dp(new Size(w, h), ed.DeviceDpi); await Wait(900);
            var nw = await Js(ed, """
                (() => { const R = s => document.querySelector(s).getBoundingClientRect(), ov = (a, b) => a.left < b.right - .5 && b.left < a.right - .5 && a.top < b.bottom - .5 && b.top < a.bottom - .5;
                  const l = R('#csTbar .cs-tb-l'), c = R('#csTbar .cs-tb-c'), r = R('#csTbar .cs-tb-r'), tl = R('.timeline'), ed = R('#editor');
                  const kids = [...$('csTlBar').children].filter(n => n.getClientRects().length && !n.classList.contains('cs-sep')).map(n => n.getBoundingClientRect());
                  let barOv = 0; for (let i = 0; i < kids.length; i++) for (let j = i + 1; j < kids.length; j++) if (ov(kids[i], kids[j])) barOv++;
                  const out = [...document.querySelectorAll('#csTbar button, #csTlBar button, #csTlBar input, #csTlBar .cs-dur')].filter(n => n.getClientRects().length && !n.closest('[hidden]') && !n.closest('#csFinePop'))
                    .filter(n => { const b = n.getBoundingClientRect(); return b.left < ed.left - .5 || b.right > ed.right + .5 || (n.closest('#csTlBar') && (b.left < tl.left - .5 || b.right > tl.right + .5)); }).map(n => n.id || n.className);
                  return { w: innerWidth, h: innerHeight, tOv: ov(l, c) || ov(c, r) || ov(l, r), barOv, out, editorOver: $('editor').scrollHeight - $('editor').clientHeight, docOver: document.scrollingElement.scrollHeight - innerHeight, docW: document.scrollingElement.scrollWidth - innerWidth,
                    video: Math.round(R('#video').height), tbarH: Math.round(R('#csTbar').height), barH: Math.round(R('#csTlBar').height), lane: Math.round(R('#csTlLane').width) }; })()
                """);
            Note($"narrow-{tag}", nw);
            await Shot(ed, $"layout-{tag}");
            Check($"{tag}(좁은 창): 재생 바 묶음 안 겹침 · 동작 줄 단추 안 겹침·안 잘림 · 바깥 스크롤 0 · 영상 보임", !B(nw["tOv"]) && Dn(nw["barOv"]) == 0 && nw["out"].AsArray().Count == 0 && Dn(nw["editorOver"]) <= 0 && Dn(nw["docOver"]) <= 0 && Dn(nw["docW"]) <= 0 && Dn(nw["video"]) >= 150, nw);
            if (w == 960)
            {
                // 가장 좁은 창에서 중간 삭제 서랍·시간 입력 칸을 함께 열어도 넘치지 않음
                await Js(ed, "csLayout.setCutOpen(true); $('csTc').click()"); await Wait(500);
                var nw2 = await Js(ed, "({ editorOver: $('editor').scrollHeight - $('editor').clientHeight, docOver: document.scrollingElement.scrollHeight - innerHeight, video: Math.round($('video').getBoundingClientRect().height), tcEdit: csLayout.nle().tcEdit, drawer: csLayout.nle().drawer })");
                await Shot(ed, "layout-960x650-open");
                await Js(ed, "csLayout.setCutOpen(false); $('exactSeekTime').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))"); await Wait(400);
                Check("960x650: 중간 삭제 서랍·시간 입력 칸을 열어도 바깥 스크롤 0 · 영상 보임", B(nw2["tcEdit"]) && B(nw2["drawer"]) && Dn(nw2["editorOver"]) <= 0 && Dn(nw2["docOver"]) <= 0 && Dn(nw2["video"]) >= 120, nw2);
            }
        }
        ed.Size = EditorForm.Dp(new Size(1280, 800), ed.DeviceDpi); await Wait(900);

        // 단추 위계(항목 466): 재생 주인공 · 미세 조작 묶음 고스트 · 위험 붉은 글자 · 꺼진 '적용' 어둡게 · 고른 탭 구분
        await Js(ed, "csLayout.select('edit')"); await Wait(300);
        await HierCheck(ed, "편집기 편집 탭", needPrimary: true);
        var hi = await Js(ed, """
            (() => { const cs = id => getComputedStyle(document.getElementById(id)); const rgb = c => (c.match(/[\d.]+/g) || []).map(Number);
              const lumOf = c => { const [r, g, b] = rgb(c); return (r * .2126 + g * .7152 + b * .0722) / 255; };
              // 묶음 칸 안 미세 조작(시작·끝 지정, 정밀 이동 ±1·±5초, 삭제 시작·끝 지정)과 재생 바 고스트(구간 시작·끝, 0.1초)
              const FINE = ['jumpBack1', 'jumpForward1', 'jumpBack5', 'jumpForward5', 'setStart', 'setEnd', 'csCutA', 'csCutB'];
              const fine = FINE.map(id => { const e = document.getElementById(id), s = getComputedStyle(e); return { id, grp: !!e.closest('.cs-grp'), bgA: rgb(s.backgroundColor)[3] ?? 1, h: e.offsetHeight || 26 }; });
              const ghost = ['stepBack', 'stepForward', 'jumpClipStart', 'jumpClipEnd', 'undoEdit', 'redoEdit', 'csCutToggle', 'csFineBtn', 'csMute'].map(id => { const e = document.getElementById(id), s = getComputedStyle(e); return { id, ghost: e.classList.contains('cs-ghost'), bgA: rgb(s.backgroundColor)[3] ?? 1, h: e.offsetHeight, danger: e.classList.contains('cs-danger') }; });
              const DANGER = ['resetEdit', 'csCutApply', 'csCutClear', 'csCropReset', 'deleteLayer'];
              const red = DANGER.map(id => { const e = document.getElementById(id); return { id, on: e.classList.contains('cs-danger'), c: cs(id).color }; });
              const play = document.getElementById('play').getBoundingClientRect(), playAll = document.getElementById('playAll').getBoundingClientRect();
              const tabOn = document.querySelector('.cs-itabs [aria-selected=true]'), tabOff = document.querySelector('.cs-itabs [aria-selected=false]');
              const apply = document.getElementById('csCropApply'), rot = document.getElementById('rotate'), ab = getComputedStyle(apply).backgroundColor;
              return { fine, ghost, red, playH: Math.round(play.height), playW: Math.round(play.width), playAllH: Math.round(playAll.height), playBg: lumOf(cs('play').backgroundColor),
                applyDisabled: apply.disabled, applyBg: lumOf(ab) * (rgb(ab)[3] ?? 1), applyFg: lumOf(getComputedStyle(apply).color), rotFg: lumOf(getComputedStyle(rot).color),
                tabOn: getComputedStyle(tabOn).backgroundColor, tabOff: getComputedStyle(tabOff).backgroundColor, nav: getComputedStyle(document.querySelector('.side .nav.active')).boxShadow }; })()
            """);
        Note("hierarchy", hi);
        bool fineOk = hi["fine"].AsArray().All(x => B(x["grp"]) && Dn(x["bgA"]) == 0 && Dn(x["h"]) <= 28);
        Check("미세 조작 8개(시작·끝 지정, 정밀 이동 ±1·±5초, 삭제 시작·끝 지정): 묶음 칸 안 고스트(바탕 없음, 높이 28 이하)", fineOk, hi["fine"]);
        bool ghostOk = hi["ghost"].AsArray().All(x => B(x["ghost"]) && Dn(x["bgA"]) == 0 && Dn(x["h"]) <= 30 && !B(x["danger"]));
        Check("재생 바·동작 줄 보조 조작 9개(구간 시작·끝, 0.1초, 실행 취소·다시 실행, 중간 삭제, 정밀 이동, 음소거): 고스트(바탕 없음, 높이 30 이하, 붉은 표시 없음)", ghostOk, hi["ghost"]);
        bool redOk = hi["red"].AsArray().All(x => B(x["on"]));
        Check("위험·초기화 단추(편집 초기화·구간 삭제·지정 해제·자르기 해제·텍스트 삭제)에 붉은 표시", redOk, hi["red"]);
        Check("재생: 흰 바탕 + 재생 막대에서 가장 큼", Dn(hi["playBg"]) > .85 && Dn(hi["playH"]) > Dn(hi["playAllH"]), $"재생 {hi["playW"]}×{hi["playH"]} · 전체 씬 미리보기 높이 {hi["playAllH"]} · 바탕 밝기 {hi["playBg"]}");
        Check("꺼진 '적용'(영역 자르기 전): 바탕·글자가 켜진 보조 단추보다 어두움(반전 없음)", B(hi["applyDisabled"]) && Dn(hi["applyBg"]) < .05 && Dn(hi["applyFg"]) < Dn(hi["rotFg"]), $"적용 바탕 {hi["applyBg"]} 글자 {hi["applyFg"]} · 90° 회전 글자 {hi["rotFg"]}");
        Check("고른 탭·왼쪽 메뉴 구분: 고른 탭 바탕이 다른 탭과 다름 · 메뉴 왼쪽 흰 줄", Sn(hi["tabOn"]) != Sn(hi["tabOff"]) && Sn(hi["nav"]).Contains("inset"), $"{hi["tabOn"]} / {hi["tabOff"]} / {hi["nav"]}");
        // 영역 자르기를 켜면 '적용'이 흰 바탕 주요 단추로 바뀜
        await Js(ed, "$('csCropStart').click()"); await Wait(300);
        var ap = await Js(ed, "(() => { const s = getComputedStyle($('csCropApply')); return { disabled: $('csCropApply').disabled, bg: s.backgroundColor, color: s.color }; })()");
        await Shot(ed, "hier-crop-on");
        await Js(ed, "$('csCropCancel').click()"); await Wait(200);
        Check("영역 자르기 켜면 '적용'이 흰 바탕 주요 단추", !B(ap["disabled"]) && Sn(ap["bg"]).StartsWith("rgb(244, 244, 245"), ap);

        // 타임라인 눈금자·격자·플레이헤드·구간 음영(항목 466)
        await Js(ed, "v.pause(); $('start').value = 2; $('start').dispatchEvent(new Event('input', { bubbles: true })); $('end').value = 7.5; $('end').dispatchEvent(new Event('input', { bubbles: true })); v.currentTime = 4.2"); await Wait(500);
        await Js(ed, "$('csCutA').click()"); await Js(ed, "v.currentTime = 5.6"); await Wait(300); await Js(ed, "$('csCutB').click()"); await Js(ed, "v.currentTime = 4.2"); await Wait(400);
        var tlx = await Js(ed, "csLayout.timeline()");
        Note("timeline", tlx);
        double ax(string a, string b) => Math.Abs(Dn(tlx[a]) - Dn(tlx[b]));
        Check("타임라인 눈금자: 눈금·시간 글·세로 격자", B(tlx["on"]) && Dn(tlx["ticks"]) >= 6 && tlx["labels"].AsArray().Count >= 3 && Dn(tlx["grid"]) >= 2, tlx);
        Check("플레이헤드·구간 경계선이 슬라이더 좌표와 1px 안에서 맞음", ax("needle", "needleWant") <= 1.5 && ax("inX", "inWant") <= 1.5 && ax("outX", "outWant") <= 1.5, tlx);
        Check("중간 삭제 지정 구간이 썸네일 위에 붉은 음영으로", B(tlx["cut"]), tlx);
        // 안 B 단일 띠: 원본 재생 막대·구간 막대 숨김 · 썸네일 안 시간 글 숨김 · 손잡이/썸네일 누르기 분리(손잡이 가운데는 손잡이, 구간 가운데는 썸네일)
        Check("단일 썸네일 띠: 재생 막대·구간 막대 숨김 · 썸네일 시간 글 0 · 띠 높이 52", !B(tlx["seekShown"]) && !B(tlx["rangesShown"]) && Dn(tlx["thumbLabels"]) == 0 && Math.Abs(Dn(tlx["stripH"]) - 52) <= 1, tlx);
        Check("누르기 분리: 손잡이 가운데 = 손잡이, 구간 가운데 = 썸네일", Sn(tlx["hitS"]) == "csTrimStart" && Sn(tlx["hitE"]) == "csTrimEnd" && Sn(tlx["hitMid"]) == "thumb", tlx);
        // 화면 픽셀: 선·음영 칸을 잠깐 숨기고 찍어 흰 손잡이(폭 14px) 두 무리의 바깥 끝 = 트림 테두리 양 끝(시작·끝 시각 좌표) ±1.5px
        var geo = await Js(ed, "(() => { $('csTlOverlay').style.visibility = 'hidden'; $('csTimeTip').classList.remove('on'); const s = $('thumbStrip').getBoundingClientRect(), l = $('csTlLane').getBoundingClientRect(); return { dpr: devicePixelRatio, y: s.top + 7, left: l.left, right: l.right }; })()");
        await Wait(150); var knobShot = await Shot(ed, "timeline-handles");
        await Js(ed, "$('csTlOverlay').style.visibility = ''");
        var runs = new List<(double l, double r)>();
        using (var bm = new Bitmap(knobShot))
        {
            double k = Dn(geo["dpr"]); int y = (int)Math.Round(Dn(geo["y"]) * k), x0 = (int)(Dn(geo["left"]) * k), x1 = Math.Min(bm.Width - 1, (int)(Dn(geo["right"]) * k)); int start = -1;
            for (int x = x0; x <= x1 + 1; x++)
            {
                bool w = x <= x1 && bm.GetPixel(x, y) is var c && c.R > 235 && c.G > 235 && c.B > 235;
                if (w && start < 0) start = x;
                if (!w && start >= 0) { if (x - start >= 8) runs.Add((start / k, x / k)); start = -1; }
            }
        }
        bool knobOk = runs.Count == 2 && Math.Abs(runs[0].l - (Dn(tlx["inX"]) - 1)) <= 1.5 && Math.Abs(runs[1].r - (Dn(tlx["outX"]) + 1)) <= 1.5 && runs.All(r => Math.Abs(r.r - r.l - 14) <= 1.5);
        Check("화면 픽셀로 잰 흰 손잡이 2개(폭 14px) 바깥 끝 = 구간 시작·끝 좌표(1.5px 안)", knobOk, $"손잡이 {string.Join(" ", runs.Select(r => $"{r.l:0.0}~{r.r:0.0}"))} · 시작 {tlx["inX"]} 끝 {tlx["outX"]}");
        // 눈금자를 실제로 누르면 그 시점으로 이동 + 시간 말풍선
        var rp = await Js(ed, "(() => { const r = $('csRuler').getBoundingClientRect(); return [r.left + r.width * .75, r.top + 9, csLayout.tAt(r.left + r.width * .75)]; })()");
        foreach (var t in new[] { "mouseMoved", "mousePressed" })
            await Cdp(ed, "Input.dispatchMouseEvent", new JsonObject { ["type"] = t, ["x"] = rp[0].GetValue<double>(), ["y"] = rp[1].GetValue<double>(), ["button"] = t == "mouseMoved" ? "none" : "left", ["clickCount"] = t == "mouseMoved" ? 0 : 1 });
        await Wait(250);
        var rd = await Js(ed, "({ t: v.currentTime, tip: $('csTimeTip').classList.contains('on') ? $('csTimeTip').textContent : '', want: csLayout.fmtExact(v.currentTime) })");
        await Shot(ed, "timeline-scrub");
        await Cdp(ed, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseReleased", ["x"] = rp[0].GetValue<double>(), ["y"] = rp[1].GetValue<double>(), ["button"] = "left", ["clickCount"] = 1 });
        Check("눈금자 실제 클릭: 그 시점으로 이동 + 시간 말풍선(00:00.00)", Math.Abs(Dn(rd["t"]) - rp[2].GetValue<double>()) < 0.15 && Sn(rd["tip"]) == Sn(rd["want"]) && System.Text.RegularExpressions.Regex.IsMatch(Sn(rd["tip"]), @"^\d\d:\d\d\.\d\d$"), rd);
        // 썸네일 위에 마우스를 올리면 그 시점 시간이 뜸(누르기는 썸네일 단추가 그대로 받음)
        var th = await Js(ed, "(() => { const r = $('thumbStrip').getBoundingClientRect(); return [r.left + r.width * .3, r.top + r.height / 2]; })()");
        await Cdp(ed, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = th[0].GetValue<double>(), ["y"] = th[1].GetValue<double>(), ["button"] = "none", ["clickCount"] = 0 });
        await Wait(200);
        var hv = await Js(ed, $"({{ tip: $('csTimeTip').classList.contains('on'), hit: document.elementFromPoint({th[0].GetValue<double>()}, {th[1].GetValue<double>()}).closest('.thumb') != null }})");
        await Shot(ed, "timeline-hover");
        Check("썸네일 위 마우스: 시간 말풍선 + 누르기는 썸네일이 받음(선·음영이 안 막음)", B(hv["tip"]) && B(hv["hit"]), hv);
        await Cdp(ed, "Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseMoved", ["x"] = 5, ["y"] = 5, ["button"] = "none", ["clickCount"] = 0 });
        foreach (var (w, h) in new[] { (1280, 800), (1440, 900) })
        {
            ed.Size = EditorForm.Dp(new Size(w, h), ed.DeviceDpi); await Wait(900);
            await Js(ed, "v.currentTime = 4.2"); await Wait(400);
            await Shot(ed, $"hier-{w}x{h}");
        }
        await Js(ed, "$('csCutClear').click()"); await Wait(200);
        ed.Size = EditorForm.Dp(new Size(1280, 800), ed.DeviceDpi); await Wait(600);
        await NleFlows(ed);

        // 내보내기 칸: GIF·영상 하위 칸 + 선택 씬/전체 씬 단추
        await Js(ed, "csLayout.select('export')"); await Wait(300);
        await RealClick(ed, "#gifTab"); await Wait(250);
        var ex1 = await Js(ed, Visible + "(['#convert', '#convertAll', '#csGifEngine', '#csGifPreset', '#fps', '#width'])");
        await Shot(ed, "layout-export-gif");
        await RealClick(ed, "#videoTab"); await Wait(250);
        var ex2 = await Js(ed, Visible + "(['#exportMp4', '#exportAllMp4', '#exportWebm', '#exportAllWebm', '#videoWidth', '#videoFps'])");
        await Shot(ed, "layout-export-video");
        Check("내보내기 탭: GIF(선택 씬·전체 씬·엔진·프리셋) · 영상(MP4·WebM 선택 씬·전체 씬) 단추가 한 화면에", ex1.AsObject().All(kv => kv.Value is JsonArray) && ex2.AsObject().All(kv => kv.Value is JsonArray), $"{ex1.ToJsonString()} {ex2.ToJsonString()}");
        var prim = await Js(ed, "(() => { const by = {}; for (const e of document.querySelectorAll('button.primary')) { if (!e.getClientRects().length || getComputedStyle(e).visibility === 'hidden' || e.closest('[hidden]')) continue; const z = e.closest('#editor>.top') ? 'head' : e.closest('#editor>.controls') ? 'transport' : e.closest('.cs-ipane') ? 'pane' : 'other'; (by[z] ||= []).push(e.id || e.textContent.trim()); } return by; })()");
        Check("주요 단추: 머리 '내보내기' · 재생 막대 '재생' · 오른쪽 칸 실행 단추 하나씩", prim["head"]?.ToJsonString() == "[\"csGoExport\"]" && prim["transport"]?.ToJsonString() == "[\"play\"]" && prim["pane"] is JsonArray pa && pa.Count == 1 && prim["other"] == null, prim);
        await Js(ed, "$('gifTab').click()");
        // 씬 칸
        await Js(ed, "csLayout.select('scene')"); await Wait(300);
        var sc = await Js(ed, Visible + "(['#addScenes', '#splitScene', '#sceneList .scene-card'])");
        Check("씬 탭: 씬 추가·분할·씬 목록", sc.AsObject().All(kv => kv.Value is JsonArray), sc);
        await Shot(ed, "layout-scene");

        // 실제 마우스 클릭(신뢰된 입력)으로 탭·재생·구간 지정이 동작
        await RealClick(ed, "#csTab-text");
        var t1 = await Js(ed, "({ pane: csLayout.pane(), textMode: document.body.classList.contains('text-mode'), orig: $('tabText').getAttribute('aria-selected') })");
        await RealClick(ed, "#csTab-edit");
        var t2 = await Js(ed, "({ pane: csLayout.pane(), textMode: document.body.classList.contains('text-mode') })");
        Check("인스펙터 탭 실제 클릭: 텍스트 탭이면 미리보기 글자 끌기 켜짐, 편집 탭이면 꺼짐", Sn(t1["pane"]) == "text" && B(t1["textMode"]) && Sn(t1["orig"]) == "true" && Sn(t2["pane"]) == "edit" && !B(t2["textMode"]), $"{t1.ToJsonString()} {t2.ToJsonString()}");
        await RealClick(ed, "#play"); await Wait(700);
        var pl = await Js(ed, "({ paused: v.paused, t: v.currentTime })");
        await RealClick(ed, "#play"); await Wait(200);
        var pl2 = await Js(ed, "({ paused: v.paused, label: $('play').textContent })");
        Check("재생 실제 클릭: 재생 → 일시정지", !B(pl["paused"]) && Dn(pl["t"]) > 0.2 && B(pl2["paused"]), $"{pl.ToJsonString()} {pl2.ToJsonString()}");
        await Js(ed, "v.currentTime = 2.5"); await Wait(300);
        await RealClick(ed, "#setStart"); await Wait(150);
        await Js(ed, "v.currentTime = 6"); await Wait(300);
        await RealClick(ed, "#setEnd"); await Wait(150);
        var rg = await Js(ed, "({ s: +$('start').value, e: +$('end').value, info: $('durationInfo').textContent })");
        Check("타임라인 실제 클릭: 현재 위치 → 시작·끝", Math.Abs(Dn(rg["s"]) - 2.5) < 0.15 && Math.Abs(Dn(rg["e"]) - 6) < 0.15, rg);
        await RealClick(ed, "#csGoExport"); var gx = Sn(await Js(ed, "csLayout.pane()"));
        Check("머리 '내보내기' 실제 클릭 → 내보내기 탭", gx == "export", gx);
        await Js(ed, "csLayout.select('edit')");

        // 보라색 0 · 그라데이션 0 · 상태 점 0 · 색 이모지 0 (편집기 모든 칸과 프로젝트·히스토리·편집기 설정)
        int badSum = 0; var notes = new JsonObject();
        foreach (var p in new[] { "edit", "text", "scene", "export" })
        {
            await Js(ed, $"csLayout.select('{p}')"); await Wait(250);
            var r = await Js(ed, PurpleScan); notes[p] = r.DeepClone();
            badSum += (int)(Dn(r["bad"]) + Dn(r["grad"]) + Dn(r["glow"]) + Dn(r["dots"]) + Dn(r["emoji"]));
            var shot = await TextlessShot(ed, "purple-" + p); var px = await PurplePixels(ed, shot); notes[p + "Pixels"] = $"{px.purple}/{px.total}"; if (px.purple > 0) badSum += px.purple;
        }
        foreach (var tab in new[] { "projects", "history", "about" })
        {
            await RealClick(ed, $".nav[data-tab={tab}]"); await Wait(400);
            var r = await Js(ed, PurpleScan); notes[tab] = r.DeepClone();
            badSum += (int)(Dn(r["bad"]) + Dn(r["grad"]) + Dn(r["glow"]) + Dn(r["dots"]) + Dn(r["emoji"]));
            var shot = await TextlessShot(ed, "purple-" + tab); var px = await PurplePixels(ed, shot); notes[tab + "Pixels"] = $"{px.purple}/{px.total}"; if (px.purple > 0) badSum += px.purple;
            var wide = await Js(ed, "({ other: document.body.classList.contains('cs-tab-other'), panel: getComputedStyle(document.querySelector('aside.panel')).display })");
            Check($"{tab}: 인스펙터 접고 가운데를 넓게", B(wide["other"]) && Sn(wide["panel"]) == "none", wide);
        }
        await RealClick(ed, ".nav[data-tab=editor]"); await Wait(300);
        Note("purple", notes); Note("purpleAt", string.Join(" ", PurpleAt.Take(60)));
        Check("편집기: 보라 계열 색 0 · 그라데이션 0 · 빛 번짐 0 · 상태 점 ● 0 · 색 이모지 0 (계산된 색 + 화면 픽셀)", badSum == 0, notes.ToJsonString().Length > 1800 ? notes.ToJsonString()[..1800] : notes.ToJsonString());
        // 옆 메뉴 이름
        var nav = await Js(ed, "[...document.querySelectorAll('.side .nav')].map(b => b.textContent.trim()).join(',')");
        Check("옆 메뉴: 편집기 설정 · 앱 설정으로 이름 정리, 이모지 없음", Sn(nav) == "영상 편집,프로젝트,히스토리,편집기 설정,캡처·녹화,오디오 합성,앱 설정", nav);
        // 글자 명암비(편집기 전체)
        await Js(ed, "window.__auditSel = null; window.__auditRoot = null");
        var au = await Js(ed, Audit); Note("audit-editor-all", au);
        Check("편집기 전체: 글자 명암비 4.5:1 미달 0건 · ● 0건", Dn(au["failCount"]) == 0 && Dn(au["dot"]) == 0, $"글자 {au["texts"]}개, 최저 {au["min"]}:1 {au["fails"]?.ToJsonString()}");
        var tipst = await Js(ed, "csLayout.state()"); Note("layout-state", tipst);
        // ⓘ로 옮긴 설명 말풍선
        var tp = await Js(ed, """
            (async () => { csLayout.select('export'); $('gifTab').click(); await new Promise(r => setTimeout(r, 300)); const i = [...document.querySelectorAll('#csPane-export .cs-i[data-tip]')].find(e => e.getBoundingClientRect().width > 0 && !e.closest('#csGifBox')); if (!i) return { none: true };
              i.dispatchEvent(new PointerEvent('pointerover', { bubbles: true, pointerType: 'mouse' })); await new Promise(r => setTimeout(r, 800));
              const t = $('csLayoutTip'), b = t.getBoundingClientRect(); return { open: t.classList.contains('on'), same: t.textContent === i.dataset.tip, inView: b.left >= 0 && b.top >= 0 && b.right <= innerWidth && b.bottom <= innerHeight }; })()
            """);
        await Shot(ed, "layout-tip");
        Check("긴 설명 글 → ⓘ 말풍선(올리면 뜸)", B(tp["open"]) && B(tp["same"]) && B(tp["inView"]) && Dn(tipst["tips"]) >= 5, $"{tp.ToJsonString()} {tipst.ToJsonString()}");
        var hid = await Js(ed, "[...document.querySelectorAll('[data-cs-done]')].filter(p => p.hidden).length");
        Check("긴 설명 글: ⓘ 없이 숨긴 것 0개(숨긴 글 수 = 붙인 ⓘ 수, 붙일 곳이 없으면 글을 그대로 둠)", Dn(hid) == Dn(tipst["tips"]) && Dn(tipst["tips"]) >= 5, $"숨긴 {hid} · {tipst.ToJsonString()}");
        // 옮긴 ⓘ가 어느 화면(탭·하위 탭·왼쪽 메뉴 칸)에서든 실제로 보이는가
        var seen = await Js(ed, """
            (async () => { const wait = ms => new Promise(r => setTimeout(r, ms)); const all = [...document.querySelectorAll('.cs-i[data-cs-layout]')]; all.forEach((e, n) => e.dataset.n = n); const vis = new Set();
              const look = () => all.forEach(e => { if (e.getClientRects().length && e.getBoundingClientRect().width > 0) vis.add(e.dataset.n); });
              for (const p of ['edit', 'text', 'scene']) { csLayout.select(p); await wait(120); look(); }
              csLayout.select('export'); $('gifTab').click(); await wait(150); look(); $('videoTab').click(); await wait(150); look();
              for (const t of ['projects', 'history', 'about']) { document.querySelector('.nav[data-tab=' + t + ']').click(); await wait(200); look(); if (t === 'history') { $('historyVideoTab') && $('historyVideoTab').click(); await wait(150); look(); $('historyGifTab') && $('historyGifTab').click(); await wait(100); } }
              document.querySelector('.nav[data-tab=editor]').click(); csLayout.select('edit'); await wait(200);
              return { total: all.length, seen: vis.size, missing: all.filter(e => !vis.has(e.dataset.n)).map(e => (e.parentElement.id || e.parentElement.tagName) + ': ' + e.dataset.tip.slice(0, 30)) }; })()
            """);
        Check("옮긴 ⓘ가 모두 어느 칸에서든 보임(숨은 제목에 안 붙음)", Dn(seen["total"]) > 0 && Dn(seen["total"]) == Dn(seen["seen"]), seen.ToJsonString());
        await Js(ed, "document.dispatchEvent(new PointerEvent('pointerdown')); csLayout.select('edit')");
        // label 안의 ⓘ를 실제로 눌러도 체크박스는 그대로(영상 설정 'MP4에 원본 오디오 포함' 등)
        var lab = await Js(ed, """
            (async () => { csLayout.select('export'); $('videoTab').click(); await new Promise(r => setTimeout(r, 300));
              const all = [...document.querySelectorAll('#csPane-export label .cs-i, #csPane-export summary .cs-i')].filter(i => i.getBoundingClientRect().width > 0);
              const i = all.find(i => i.closest('label') && i.closest('label').control && i.closest('label').control.type === 'checkbox'); if (!i) return { none: true, count: all.length };
              i.id = '__infoInLabel'; i.scrollIntoView({ block: 'center' }); const c = i.closest('label').control; return { id: c.id, before: c.checked, count: all.length }; })()
            """);
        bool labClicked = lab["none"] == null && await RealClick(ed, "#__infoInLabel");
        var after = labClicked ? await Js(ed, $"document.getElementById({Q(Sn(lab["id"]))}).checked") : null;
        Check("label 안 ⓘ를 눌러도 체크 상태 안 바뀜", labClicked && after != null && after.GetValue<bool>() == B(lab["before"]), $"{lab.ToJsonString()} 뒤 {after}");
        await Js(ed, "document.dispatchEvent(new PointerEvent('pointerdown')); csLayout.select('edit')");
        // 글꼴: 화면은 앱에 실은 Pretendard를 실제로 불러오고, WinForms 창도 같은 글꼴
        var fnt = await Js(ed, "(async () => { await document.fonts.ready; return { loaded: [...document.fonts].filter(f => f.family.includes('Pretendard') && f.status === 'loaded').length, body: getComputedStyle(document.body).fontFamily }; })()");
        Check("글꼴: 편집기 Pretendard(앱에 실은 파일) · WinForms 창도 Pretendard", Dn(fnt["loaded"]) >= 1 && Sn(fnt["body"]).Contains("Pretendard") && Ui.FontName == "Pretendard" && Ui.Font(13).FontFamily.Name == "Pretendard", $"{fnt.ToJsonString()} WinForms {Ui.FontName}");

        // WinForms 단추(녹화 대기·녹화 막대): 주요 단추가 꺼지면 흰 바탕을 버리고 꺼짐 색, 켜지면 되돌림
        using (var pb = Ui.Button("녹화 시작", 96, () => { }, primary: true))
        {
            var on1 = pb.BackColor; pb.Enabled = false; var off = pb.BackColor; var offLine = pb.FlatAppearance.BorderColor; pb.Enabled = true; var on2 = pb.BackColor;
            Check("WinForms 주요 단추: 켜짐 흰 바탕 · 꺼지면 꺼짐 색(반전 없음) · 다시 켜면 되돌림", on1 == Ui.Primary && off == Ui.DisBg && offLine == Ui.DisBorder && on2 == Ui.Primary, $"{on1} → {off} → {on2}");
        }
        // 회전하면 미리보기 칸 안에 맞춰 다시 그림
        await Js(ed, "$('rotate').click()"); await Wait(400);
        var rot = await Js(ed, "(() => { const v = $('video').getBoundingClientRect(), d = $('drop').getBoundingClientRect(); return { inside: v.left >= d.left - 1 && v.right <= d.right + 1 && v.top >= d.top - 1 && v.bottom <= d.bottom + 1, v: [v.width, v.height].map(Math.round) }; })()");
        await Shot(ed, "layout-rotated");
        await Js(ed, "$('resetEdit').click()");
        Check("90° 회전: 영상이 미리보기 칸 안에 맞춰짐", B(rot["inside"]), rot);
        // 씬 2개가 되면 '전체 씬 미리보기'가 보조 단추로 드러나고, 미리보기 중에는 아래 줄(이전·종료·다음 씬)이 열리고 타임라인 조작이 잠김
        await Js(ed, "csLayout.select('edit'); v.pause(); v.currentTime = 5"); await Wait(300);
        var one = await Js(ed, "csLayout.nle().playAllGhost");
        await Js(ed, "$('splitScene').click()"); await Wait(1200);
        var two = await Js(ed, "({ n: scenes.length, ghost: csLayout.nle().playAllGhost })");
        await RealClick(ed, "#playAll"); await Wait(1500);
        var apv = await Js(ed, "({ row: csLayout.nle().allRow, stop: getComputedStyle($('stopAll')).display !== 'none', lock: $('csTrim').classList.contains('cs-lock'), inDis: $('csInText').disabled, tcDis: $('csTc').disabled, fineDis: $('csFineBtn').disabled, lab: $('allSeekLabel').textContent, st: $('allPreviewStatus').textContent, over: document.scrollingElement.scrollHeight - innerHeight, editorOver: $('editor').scrollHeight - $('editor').clientHeight })");
        Check("전체 씬 미리보기 중: 시간 표기 MM:SS.cc(전체 재생 위치·진행 글) · 타임코드·정밀 이동 잠김", System.Text.RegularExpressions.Regex.IsMatch(Sn(apv["lab"]), @"^\d\d:\d\d\.\d\d / \d\d:\d\d\.\d\d$") && System.Text.RegularExpressions.Regex.IsMatch(Sn(apv["st"]), @"^전체 \d\d:\d\d\.\d\d / \d\d:\d\d\.\d\d ") && B(apv["tcDis"]) && B(apv["fineDis"]), apv);
        await Shot(ed, "nle-all-preview");
        await RealClick(ed, "#stopAll"); await Wait(800);
        var ap2 = await Js(ed, "({ row: csLayout.nle().allRow, lock: $('csTrim').classList.contains('cs-lock') })");
        // 가장 좁은 창(960×650)에서 전체 씬 미리보기 줄이 열려도 넘치지 않음
        ed.Size = EditorForm.Dp(new Size(960, 650), ed.DeviceDpi); await Wait(900);
        await RealClick(ed, "#playAll"); await Wait(700);
        var apn = await Js(ed, "({ row: csLayout.nle().allRow, editorOver: $('editor').scrollHeight - $('editor').clientHeight, docOver: document.scrollingElement.scrollHeight - innerHeight, video: Math.round($('video').getBoundingClientRect().height) })");
        await Shot(ed, "nle-all-preview-960x650");
        await Js(ed, "$('stopAll').click()"); await Wait(500);
        ed.Size = EditorForm.Dp(new Size(1280, 800), ed.DeviceDpi); await Wait(700);
        Check("960x650: 전체 씬 미리보기 줄이 열려도 바깥 스크롤 0 · 영상 보임", B(apn["row"]) && Dn(apn["editorOver"]) <= 0 && Dn(apn["docOver"]) <= 0 && Dn(apn["video"]) >= 100, apn);
        Check("전체 씬 미리보기: 씬 1개면 고스트 · 2개면 보조 단추 · 미리보기 중 아래 줄 열림·타임라인 잠금 · 종료하면 줄 닫힘", B(one) && Dn(two["n"]) >= 2 && !B(two["ghost"]) && B(apv["row"]) && B(apv["stop"]) && B(apv["lock"]) && B(apv["inDis"]) && Dn(apv["over"]) <= 0 && Dn(apv["editorOver"]) <= 0 && !B(ap2["row"]) && !B(ap2["lock"]), $"{one} {two.ToJsonString()} {apv.ToJsonString()} {ap2.ToJsonString()}");
        ed.Close();
    }

    // 안 B(항목 471) 실제 입력 시험: 트림 손잡이 끌기·썸네일 클릭 이동 분리·중간 삭제 서랍·정밀 이동 팝오버·타임코드 입력·음소거·구간 직접 입력·단축키·토스트·모션
    static async Task NleFlows(EditorForm ed)
    {
        bool down = false;
        async Task Mouse(string type, double x, double y)
        {
            if (type == "mousePressed") down = true;
            await Cdp(ed, "Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = type == "mouseMoved" && !down ? "none" : "left", ["buttons"] = down ? 1 : 0, ["clickCount"] = type == "mouseMoved" ? 0 : 1 });
            if (type == "mouseReleased") down = false;
        }
        async Task Click(double x, double y) { await Mouse("mouseMoved", x, y); await Mouse("mousePressed", x, y); await Mouse("mouseReleased", x, y); await Wait(200); }
        async Task Key(string key, string code, int vk, int mods = 0, string text = null)
        {
            var d = new JsonObject { ["type"] = text != null ? "keyDown" : "rawKeyDown", ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = mods };
            if (text != null) d["text"] = text;
            await Cdp(ed, "Input.dispatchKeyEvent", d);
            await Cdp(ed, "Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyUp", ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = mods });
            await Wait(150);
        }
        async Task Type(string s) { await Cdp(ed, "Input.insertText", new JsonObject { ["text"] = s }); await Wait(80); }
        const string St = "({ s: +$('start').value, e: +$('end').value, t: v.currentTime, paused: v.paused, undo: !$('undoEdit').disabled })";
        await Js(ed, "csLayout.select('edit'); v.pause(); $('start').value = 2; $('start').dispatchEvent(new Event('input', { bubbles: true })); $('end').value = 7.5; $('end').dispatchEvent(new Event('input', { bubbles: true })); v.currentTime = 3"); await Wait(500);

        // 1) 시작 손잡이를 실제 마우스로 오른쪽 10%(1초) 끌기: 시작만 바뀌고 재생 위치는 그대로, 끄는 동안 시간 말풍선, 놓으면 실행 취소에 한 번 기록 → 실행 취소로 되돌림
        var g = await Js(ed, "(() => { const h = $('csTrimStart').getBoundingClientRect(), e = $('csTrimEnd').getBoundingClientRect(), l = $('csTlLane').getBoundingClientRect(); return { sx: h.left + h.width / 2, ex: e.left + e.width / 2, y: h.top + h.height / 2, w: l.width - 28 }; })()");
        var b0 = await Js(ed, St);
        double sx = Dn(g["sx"]), ex = Dn(g["ex"]), hy = Dn(g["y"]), W = Dn(g["w"]);
        await Mouse("mouseMoved", sx, hy); await Mouse("mousePressed", sx, hy);
        for (int i = 1; i <= 6; i++) { await Mouse("mouseMoved", sx + W * 0.1 * i / 6, hy); await Wait(30); }
        var mid = await Js(ed, "({ tip: $('csTimeTip').classList.contains('on') ? $('csTimeTip').textContent : '', want: csLayout.fmtExact(+$('start').value), drag: $('csTrimStart').classList.contains('cs-drag') })");
        await Shot(ed, "nle-trim-drag");
        await Mouse("mouseReleased", sx + W * 0.1, hy); await Wait(250);
        var b1 = await Js(ed, St);
        Check("트림 시작 손잡이 실제 끌기: 시작 +1초 · 재생 위치 그대로 · 끄는 동안 시간 말풍선", Math.Abs(Dn(b1["s"]) - Dn(b0["s"]) - 1) <= 0.06 && Math.Abs(Dn(b1["t"]) - Dn(b0["t"])) < 0.02 && Dn(b1["e"]) == Dn(b0["e"]) && Sn(mid["tip"]) == Sn(mid["want"]) && B(mid["drag"]), $"{b0.ToJsonString()} → {b1.ToJsonString()} · {mid.ToJsonString()}");
        await RealClick(ed, "#undoEdit"); await Wait(300);
        var b2 = await Js(ed, St);
        Check("손잡이 끌기 뒤 실행 취소(실제 클릭): 시작이 끌기 전 값으로", B(b1["undo"]) && Math.Abs(Dn(b2["s"]) - Dn(b0["s"])) < 0.02, $"{b1.ToJsonString()} → {b2.ToJsonString()}");
        // 끝 손잡이를 왼쪽 15%(1.5초)
        await Mouse("mouseMoved", ex, hy); await Mouse("mousePressed", ex, hy);
        for (int i = 1; i <= 5; i++) { await Mouse("mouseMoved", ex - W * 0.15 * i / 5, hy); await Wait(30); }
        await Mouse("mouseReleased", ex - W * 0.15, hy); await Wait(250);
        var b3 = await Js(ed, St);
        Check("트림 끝 손잡이 실제 끌기: 끝 -1.5초 · 시작·재생 위치 그대로", Math.Abs(Dn(b2["e"]) - Dn(b3["e"]) - 1.5) <= 0.06 && Math.Abs(Dn(b3["s"]) - Dn(b2["s"])) < 0.02 && Math.Abs(Dn(b3["t"]) - Dn(b2["t"])) < 0.02, $"{b2.ToJsonString()} → {b3.ToJsonString()}");
        await RealClick(ed, "#undoEdit"); await Wait(300);

        // 2) 썸네일 안쪽 클릭 = 누른 자리로 이동(구간 안·밖 모두), 구간은 그대로. 손잡이를 눌렀다 놓으면 이동 안 함
        var tx = await Js(ed, "(() => { const s = $('thumbStrip').getBoundingClientRect(), l = $('csTlLane').getBoundingClientRect(), x = t => l.left + 14 + t / v.duration * (l.width - 28); return { a: x(5), b: x(0.8), y: s.top + s.height / 2 }; })()");
        await Click(Dn(tx["a"]), Dn(tx["y"])); var c1 = await Js(ed, St);
        await Click(Dn(tx["b"]), Dn(tx["y"])); var c2 = await Js(ed, St);
        await Js(ed, "v.currentTime = 3"); await Wait(300);
        await Click(sx, hy); var c3 = await Js(ed, St);
        Check("썸네일 실제 클릭: 구간 안 5초·구간 밖 0.8초로 이동, 구간 그대로 · 손잡이 클릭은 이동 안 함", Math.Abs(Dn(c1["t"]) - 5) < 0.06 && Math.Abs(Dn(c2["t"]) - 0.8) < 0.06 && Dn(c1["s"]) == 2 && Dn(c2["e"]) == 7.5 && Math.Abs(Dn(c3["t"]) - 3) < 0.02 && Dn(c3["s"]) == 2, $"{c1.ToJsonString()} {c2.ToJsonString()} {c3.ToJsonString()}");

        // 2b) 플레이헤드 잡기(항목 471 추가 피드백): 머리·세로선 근처(폭 22px)를 잡고 끌면 잡은 자리 그대로 따라옴 · 00:00에 붙어 있어도 왼쪽 끝 여백에서 잡힘
        //     · 눈금자·썸네일 누르고 끌기 스크럽 · 시간 말풍선은 눈금자 위(머리·눈금과 겹침 0) · 짧은 구간 손잡이 안 겹침
        async Task<string> HitAt(double x, double y) => Sn(await Js(ed, $"(() => {{ const e = document.elementFromPoint({x}, {y}); return e ? (e.closest('.thumb') ? 'thumb' : e.id || e.tagName) : ''; }})()"));
        async Task Drag(double x0, double y, double x1, int steps = 6) { await Mouse("mouseMoved", x0, y); await Mouse("mousePressed", x0, y); for (int i = 1; i <= steps; i++) { await Mouse("mouseMoved", x0 + (x1 - x0) * i / steps, y); await Wait(30); } }
        bool Above(JsonNode box, double top) => box is JsonArray b && Dn(b[3]) <= top - 5.5;
        await Js(ed, "v.pause(); v.currentTime = 4"); await Wait(400);
        var p0 = await Js(ed, "csLayout.timeline()");
        double nx = Dn(p0["needle"]), rTop = Dn(p0["ruler"][1]), laneL = Dn(p0["lane"][0]), laneR = Dn(p0["lane"][1]), LW = laneR - laneL - 28, sy = Dn(tx["y"]);
        // 머리: 플레이헤드 6px 오른쪽(눈금자 줄)을 잡고 오른쪽 10%(1초) → 4 + 1 = 5초(누르는 순간 튀지 않음)
        var hitHead = await HitAt(nx + 6, rTop + 6);
        await Drag(nx + 6, rTop + 6, nx + 6 + LW * 0.1);
        var pm = await Js(ed, "(() => { const x = csLayout.timeline(); return { t: v.currentTime, tip: x.tip, tipBox: x.tipBox, head: x.head, ruler: x.ruler, hot: $('csPlayhead').classList.contains('cs-hot'), cur: getComputedStyle($('csPlayGrab')).cursor }; })()");
        await Shot(ed, "nle-playhead-drag");
        await Mouse("mouseReleased", nx + 6 + LW * 0.1, rTop + 6); await Wait(250);
        var pa = await Js(ed, St);
        Check("플레이헤드 머리 실제 끌기: 6px 옆을 잡아도 잡힘 · 튀지 않고 +1초 · 재생 정지 · 끄는 동안 말풍선이 머리·눈금자 위 6px 이상(겹침 0)", hitHead == "csPlayGrab" && Math.Abs(Dn(pa["t"]) - 5) <= 0.05 && B(pa["paused"]) && Above(pm["tipBox"], Dn(pm["head"])) && Above(pm["tipBox"], Dn(pm["ruler"][1])) && B(pm["hot"]) && Sn(pm["cur"]) == "grabbing", $"잡은 곳 {hitHead} · {pm.ToJsonString()} · {pa.ToJsonString()}");
        // 세로선: 썸네일 줄에서 8px 왼쪽을 잡고 왼쪽 20%(2초) → 6 - 2 = 4초, 구간 그대로
        await Js(ed, "v.currentTime = 6"); await Wait(300);
        nx = Dn((await Js(ed, "csLayout.timeline()"))["needle"]);
        var hitLine = await HitAt(nx - 8, sy);
        await Drag(nx - 8, sy, nx - 8 - LW * 0.2); await Mouse("mouseReleased", nx - 8 - LW * 0.2, sy); await Wait(250);
        var pb = await Js(ed, St);
        Check("플레이헤드 세로선 실제 끌기(썸네일 줄, 8px 옆): 잡힘 · 6초 → 4초 · 구간 그대로", hitLine == "csPlayGrab" && Math.Abs(Dn(pb["t"]) - 4) <= 0.05 && Dn(pb["s"]) == 2 && Dn(pb["e"]) == 7.5, $"잡은 곳 {hitLine} · {pb.ToJsonString()}");
        // 00:00에 붙은 플레이헤드: 00:00 왼쪽 여백(칸 왼쪽 끝 5px)을 잡고 끌기 → 1초
        await Js(ed, "v.currentTime = 0"); await Wait(300);
        var hitEdge = await HitAt(laneL + 5, rTop + 6);
        await Drag(laneL + 5, rTop + 6, laneL + 5 + LW * 0.1); await Mouse("mouseReleased", laneL + 5 + LW * 0.1, rTop + 6); await Wait(250);
        var pc = await Js(ed, St);
        Check("00:00에 붙은 플레이헤드: 왼쪽 끝 여백을 잡아 끌기 → 1초", hitEdge == "csPlayGrab" && Math.Abs(Dn(pc["t"]) - 1) <= 0.05, $"잡은 곳 {hitEdge} · {pc.ToJsonString()}");
        // 눈금자 끝 여백 누르기 → 00:00, 그대로 끌면 따라옴(3초)
        await Js(ed, "v.currentTime = 5"); await Wait(300);
        var hitPad = await HitAt(laneL + 4, rTop + 6);
        await Mouse("mouseMoved", laneL + 4, rTop + 6); await Mouse("mousePressed", laneL + 4, rTop + 6); await Wait(120);
        var q0 = await Js(ed, St);
        for (int i = 1; i <= 6; i++) { await Mouse("mouseMoved", laneL + 4 + (14 - 4 + LW * 0.3) * i / 6, rTop + 6); await Wait(30); }
        var q1 = await Js(ed, "(() => { const x = csLayout.timeline(); return { t: v.currentTime, tipBox: x.tipBox, ruler: x.ruler }; })()");
        await Mouse("mouseReleased", laneL + 14 + LW * 0.3, rTop + 6); await Wait(250);
        Check("눈금자 끝 여백 누르기 → 00:00 · 끌면 따라옴(3초) · 말풍선 눈금자 위", hitPad == "csRuler" && Dn(q0["t"]) < 0.02 && Math.Abs(Dn(q1["t"]) - 3) <= 0.05 && Above(q1["tipBox"], Dn(q1["ruler"][1])), $"잡은 곳 {hitPad} · {q0.ToJsonString()} · {q1.ToJsonString()}");
        // 썸네일 안쪽 누르고 끌기: 3.5초에서 6초까지 따라옴(놓아도 썸네일 시작으로 안 튐)
        double x35 = laneL + 14 + LW * 0.35, x60 = laneL + 14 + LW * 0.6;
        var hitStrip = await HitAt(x35, sy);
        await Drag(x35, sy, x60); await Mouse("mouseReleased", x60, sy); await Wait(250);
        var pd = await Js(ed, St);
        Check("썸네일 안쪽 누르고 끌기 스크럽: 3.5초에서 잡아 6초까지 따라옴 · 구간 그대로", hitStrip == "thumb" && Math.Abs(Dn(pd["t"]) - 6) <= 0.06 && Dn(pd["s"]) == 2 && Dn(pd["e"]) == 7.5, $"잡은 곳 {hitStrip} · {pd.ToJsonString()}");
        // 마우스를 플레이헤드에 올림: 머리 살짝 커짐 · 말풍선은 머리 위 / 눈금자 양 끝: 말풍선이 칸 밖으로 안 나감
        nx = Dn((await Js(ed, "csLayout.timeline()"))["needle"]);
        await Mouse("mouseMoved", nx, rTop + 6); await Wait(200);
        var hv2 = await Js(ed, "(() => { const x = csLayout.timeline(); return { hot: $('csPlayhead').classList.contains('cs-hot'), tip: x.tip, tipBox: x.tipBox, head: x.head, want: csLayout.fmtExact(v.currentTime), cur: getComputedStyle($('csPlayGrab')).cursor }; })()");
        await Shot(ed, "nle-playhead-hover");
        await Mouse("mouseMoved", laneL + 1, rTop + 12); await Wait(150); var e1 = await Js(ed, "csLayout.timeline()");
        await Shot(ed, "nle-tip-left");
        await Mouse("mouseMoved", laneR - 1, rTop + 12); await Wait(150); var e2 = await Js(ed, "csLayout.timeline()");
        await Mouse("mouseMoved", 5, 5); await Wait(100);
        Check("플레이헤드에 마우스: 머리 강조 · 잡기 손 모양 · 말풍선(현재 시각)이 머리 위(겹침 0) · 양 끝 말풍선이 칸 안", B(hv2["hot"]) && Sn(hv2["cur"]) == "grab" && Sn(hv2["tip"]) == Sn(hv2["want"]) && Above(hv2["tipBox"], Dn(hv2["head"])) && e1["tipBox"] is JsonArray l1 && Dn(l1[0]) >= laneL - 0.5 && e2["tipBox"] is JsonArray l2 && Dn(l2[2]) <= laneR + 0.5 && Above(e1["tipBox"], rTop), $"{hv2.ToJsonString()} · 왼쪽 {e1["tipBox"]?.ToJsonString()} · 오른쪽 {e2["tipBox"]?.ToJsonString()} · 칸 {laneL}~{laneR}");
        // 짧은 구간(0.2초): 손잡이가 구간 바깥으로 나가 서로 안 겹침 · 구간 가운데는 썸네일
        await Js(ed, "$('start').value = 4; $('start').dispatchEvent(new Event('input', { bubbles: true })); $('end').value = 4.2; $('end').dispatchEvent(new Event('input', { bubbles: true })); v.currentTime = 8"); await Wait(400);
        var ti = await Js(ed, "csLayout.timeline()");
        await Shot(ed, "nle-tight-range");
        Check("짧은 구간(0.2초): 손잡이가 구간 바깥으로 · 시작·끝 손잡이 각각 잡힘 · 구간 가운데는 썸네일", B(ti["tight"]) && Sn(ti["hitS"]) == "csTrimStart" && Sn(ti["hitE"]) == "csTrimEnd" && Sn(ti["hitMid"]) == "thumb", ti);
        await Js(ed, "$('start').value = 2; $('start').dispatchEvent(new Event('input', { bubbles: true })); $('end').value = 7.5; $('end').dispatchEvent(new Event('input', { bubbles: true })); v.currentTime = 3"); await Wait(300);
        // 시간 표기 통일: 삭제 구간 글 · 썸네일 말풍선도 MM:SS.cc
        var nt = await Js(ed, "(() => { capStudioExt.setCut(3.5, 5); const info = $('csCutInfo').textContent; $('csCutClear').click(); const th = [...$('thumbStrip').querySelectorAll('.thumb')].map(b => b.title); return { info, th: th.slice(0, 3), ok: th.length > 0 && th.every(t => /^\\d\\d:\\d\\d\\.\\d\\d$/.test(t)) }; })()");
        Check("시간 표기 MM:SS.cc: 삭제 구간 글 · 썸네일 말풍선", Sn(nt["info"]) == "삭제 구간 00:03.50 ~ 00:05.00" && B(nt["ok"]), nt);
        // 정밀 이동 팝오버: Tab으로 초점이 밖으로 나가면 닫힘
        await RealClick(ed, "#csFineBtn"); await Wait(400);
        var fo0 = await Js(ed, "csLayout.nle().fine");
        await Key("Tab", "Tab", 9); await Key("Tab", "Tab", 9); await Wait(300);
        var fo1 = await Js(ed, "({ open: csLayout.nle().fine, focus: document.activeElement ? document.activeElement.id : '' })");
        Check("정밀 이동: Tab으로 초점이 팝오버 밖으로 나가면 닫힘", B(fo0) && !B(fo1["open"]), $"{fo0} {fo1.ToJsonString()}");

        // 3) 중간 삭제 서랍: 실제 클릭으로 열림(높이 전환 중간값 확인) · 서랍 단추로 지정하면 썸네일 붉은 음영 · 다시 누르면 닫힘(높이 0, 초점 안 감)
        var dropClosed = Dn(await Js(ed, "Math.round($('drop').getBoundingClientRect().height)"));
        var anim = await Js(ed, "(async () => { const h = () => $('csCutDrawer').getBoundingClientRect().height; $('csCutToggle').click(); await new Promise(r => setTimeout(r, 70)); const a = h(); await new Promise(r => setTimeout(r, 500)); return { a, b: h(), exp: $('csCutToggle').getAttribute('aria-expanded'), drop: Math.round($('drop').getBoundingClientRect().height), dur: getComputedStyle($('csCutDrawer')).transitionDuration }; })()");
        await Js(ed, "v.currentTime = 3.5"); await Wait(300); await RealClick(ed, "#csCutA");
        await Js(ed, "v.currentTime = 5"); await Wait(300); await RealClick(ed, "#csCutB"); await Wait(200);
        var cs = await Js(ed, "(() => { const c = $('csCutShade'), r = c.getBoundingClientRect(), s = getComputedStyle(c); return { on: c.classList.contains('on'), w: Math.round(r.width), h: Math.round(r.height), bg: s.backgroundColor, info: $('csCutInfo').textContent, apply: !$('csCutApply').disabled, over: document.scrollingElement.scrollHeight - innerHeight, editorOver: $('editor').scrollHeight - $('editor').clientHeight }; })()");
        await Shot(ed, "nle-cut-drawer");
        Check("중간 삭제 실제 클릭: 서랍이 높이 전환으로 열림 · 삭제 시작·끝 지정하면 썸네일 붉은 음영 · 열려도 바깥 스크롤 0", Dn(anim["a"]) > 0 && Dn(anim["a"]) < Dn(anim["b"]) - 2 && Dn(anim["b"]) >= 36 && Sn(anim["exp"]) == "true" && Dn(anim["drop"]) < dropClosed && B(cs["on"]) && Dn(cs["w"]) > 10 && Dn(cs["h"]) >= 50 && Sn(cs["bg"]).Contains("242, 113, 108") && B(cs["apply"]) && Dn(cs["over"]) <= 0 && Dn(cs["editorOver"]) <= 0, $"{anim.ToJsonString()} 닫힘 미리보기 {dropClosed} · {cs.ToJsonString()}");
        await RealClick(ed, "#csCutClear"); await RealClick(ed, "#csCutToggle"); await Wait(500);
        var dc = await Js(ed, "({ h: $('csCutDrawer').getBoundingClientRect().height, vis: getComputedStyle($('csCutDrawer')).visibility, drop: Math.round($('drop').getBoundingClientRect().height), shade: $('csCutShade').classList.contains('on') })");
        Check("중간 삭제 서랍 닫힘: 높이 0 · 숨김(초점 안 감) · 미리보기 높이 원래대로", Dn(dc["h"]) < 1 && Sn(dc["vis"]) == "hidden" && Math.Abs(Dn(dc["drop"]) - dropClosed) <= 1 && !B(dc["shade"]), dc);

        // 4) 정밀 이동 팝오버: 실제 클릭으로 열림(동작 줄 위) · 1초 ▶ · 시간 입력 Enter 이동 후 닫힘 · Esc·바깥 클릭으로 닫힘
        await Js(ed, "v.currentTime = 3"); await Wait(300);
        await RealClick(ed, "#csFineBtn"); await Wait(380);
        var fp = await Js(ed, "(() => { const p = $('csFinePop').getBoundingClientRect(), b = $('csTlBar').getBoundingClientRect(); return { open: csLayout.nle().fine, inView: p.left >= 0 && p.top >= 0 && p.right <= innerWidth, above: p.bottom <= b.top + 1, op: getComputedStyle($('csFinePop')).opacity, focus: document.activeElement && document.activeElement.id }; })()");
        await Shot(ed, "nle-fine-pop");
        await RealClick(ed, "#jumpForward1"); await Wait(250);
        var f1 = await Js(ed, St);
        await Js(ed, "$('csFineInput').focus(); $('csFineInput').select()"); await Type("00:06.25"); await Key("Enter", "Enter", 13, 0, "\r"); await Wait(300);
        var f2 = await Js(ed, "({ t: v.currentTime, open: csLayout.nle().fine })");
        await RealClick(ed, "#csFineBtn"); await Wait(300); await Key("Escape", "Escape", 27); await Wait(250);
        var f3 = Sn(await Js(ed, "String(csLayout.nle().fine)"));
        await RealClick(ed, "#csFineBtn"); await Wait(300); await RealClick(ed, "#drop"); await Wait(250);
        var f4 = Sn(await Js(ed, "String(csLayout.nle().fine)"));
        Check("정밀 이동 실제 클릭: 동작 줄 위 팝오버 · 1초 ▶ · 00:06.25 입력 Enter 이동 뒤 닫힘 · Esc·바깥 클릭 닫힘", B(fp["open"]) && B(fp["inView"]) && B(fp["above"]) && Math.Abs(Dn(f1["t"]) - 4) < 0.02 && Math.Abs(Dn(f2["t"]) - 6.25) < 0.02 && !B(f2["open"]) && f3 == "false" && f4 == "false", $"{fp.ToJsonString()} {f1.ToJsonString()} {f2.ToJsonString()} esc {f3} 바깥 {f4}");

        // 5) 타임코드: 실제 클릭으로 입력 칸 · 4.5 Enter 이동 후 닫힘 · 잘못된 값은 칸 유지+알림 · Esc 취소
        await RealClick(ed, "#csTc"); await Wait(200);
        var t0 = await Js(ed, "({ edit: csLayout.nle().tcEdit, focus: document.activeElement.id, val: $('exactSeekTime').value, want: csLayout.fmtExact(v.currentTime) })");
        await Key("a", "KeyA", 65, 2); await Type("4.5"); await Key("Enter", "Enter", 13, 0, "\r"); await Wait(250);
        var t1 = await Js(ed, "({ t: v.currentTime, edit: csLayout.nle().tcEdit, tc: csLayout.nle().tc })");
        await RealClick(ed, "#csTc"); await Wait(200); await Key("a", "KeyA", 65, 2); await Type("abc"); await Key("Enter", "Enter", 13, 0, "\r"); await Wait(250);
        var t2 = await Js(ed, "({ edit: csLayout.nle().tcEdit, err: $('exactSeekStatus').hidden ? '' : $('exactSeekStatus').textContent, t: v.currentTime })");
        await Shot(ed, "nle-timecode-error");
        await Key("Escape", "Escape", 27); await Wait(200);
        var t3 = await Js(ed, "({ edit: csLayout.nle().tcEdit, t: v.currentTime, focus: document.activeElement.id })");
        Check("타임코드 실제 클릭: 입력 칸(현재 시간 채움) · 4.5 Enter → 00:04.50 이동·닫힘 · 잘못된 값은 칸 유지+알림 · Esc 닫힘", B(t0["edit"]) && Sn(t0["focus"]) == "exactSeekTime" && Sn(t0["val"]) == Sn(t0["want"]) && Math.Abs(Dn(t1["t"]) - 4.5) < 0.02 && !B(t1["edit"]) && Sn(t1["tc"]) == "00:04.50 / 00:10.00" && B(t2["edit"]) && Sn(t2["err"]) != "" && !B(t3["edit"]) && Math.Abs(Dn(t3["t"]) - 4.5) < 0.02 && Sn(t3["focus"]) == "csTc", $"{t0.ToJsonString()} {t1.ToJsonString()} {t2.ToJsonString()} {t3.ToJsonString()}");

        // 6) 음소거: 실제 <video> muted와 단추 눌림 표시
        await RealClick(ed, "#csMute"); var m1 = await Js(ed, "({ m: v.muted, p: $('csMute').getAttribute('aria-pressed'), l: $('csMute').getAttribute('aria-label') })");
        await RealClick(ed, "#csMute"); var m2 = await Js(ed, "({ m: v.muted, p: $('csMute').getAttribute('aria-pressed') })");
        Check("음소거 실제 클릭: 영상 muted 켬·끔 + 눌림 표시", B(m1["m"]) && Sn(m1["p"]) == "true" && !B(m2["m"]) && Sn(m2["p"]) == "false", $"{m1.ToJsonString()} {m2.ToJsonString()}");

        // 7) 선택 구간 직접 수정(MM:SS.cc): 시작 00:01.50 Enter → 원본 시작 1.5 · 길이 표시 · 실행 취소로 되돌림
        await Js(ed, "$('csInText').focus(); $('csInText').select()"); await Type("00:01.50"); await Key("Enter", "Enter", 13, 0, "\r"); await Wait(300);
        var r1 = await Js(ed, "({ s: +$('start').value, inText: $('csInText').value, dur: $('csDur').textContent, want: (+$('end').value - 1.5).toFixed(2) + '초', undo: !$('undoEdit').disabled })");
        await RealClick(ed, "#undoEdit"); await Wait(300);
        var r2 = await Js(ed, "({ s: +$('start').value, inText: $('csInText').value })");
        Check("구간 시작 직접 입력 00:01.50: 원본 시작 1.5 · 칸 00:01.50 · 길이 표시 · 실행 취소로 되돌림", Math.Abs(Dn(r1["s"]) - 1.5) < 0.01 && Sn(r1["inText"]) == "00:01.50" && Sn(r1["dur"]) == Sn(r1["want"]) && B(r1["undo"]) && Math.Abs(Dn(r2["s"]) - 2) < 0.01 && Sn(r2["inText"]) == "00:02.00", $"{r1.ToJsonString()} {r2.ToJsonString()}");

        // 8) 단축키(실제 키 입력): → 0.1초 · Shift+→ 1초 · I 시작 · O 끝 · Space 재생/정지 · Ctrl+Z 되돌림
        await Js(ed, "document.activeElement && document.activeElement.blur(); v.pause(); v.currentTime = 3"); await Wait(300);
        await Key("ArrowRight", "ArrowRight", 39); var k1 = Dn(await Js(ed, "v.currentTime"));
        await Key("ArrowRight", "ArrowRight", 39, 8); var k2 = Dn(await Js(ed, "v.currentTime"));
        await Key("i", "KeyI", 73, 0, "i"); var k3 = Dn(await Js(ed, "+$('start').value"));
        await Js(ed, "v.currentTime = 6.2"); await Wait(300);
        await Key("o", "KeyO", 79, 0, "o"); var k4 = Dn(await Js(ed, "+$('end').value"));
        await Key(" ", "Space", 32, 0, " "); await Wait(500); var k5 = await Js(ed, "({ paused: v.paused, playing: $('play').classList.contains('cs-playing'), label: $('play').textContent })");
        await Key(" ", "Space", 32, 0, " "); await Wait(200); var k6 = await Js(ed, "({ paused: v.paused, label: $('play').textContent })");
        await Key("z", "KeyZ", 90, 2); await Wait(250); var k7 = Dn(await Js(ed, "+$('end').value"));
        Check("단축키 실제 입력: → 0.1초 · Shift+→ 1초 · I 시작 · O 끝 · Space 재생(아이콘 일시정지)·정지 · Ctrl+Z 끝 되돌림", Math.Abs(k1 - 3.1) < 0.02 && Math.Abs(k2 - 4.1) < 0.02 && Math.Abs(k3 - 4.1) < 0.02 && Math.Abs(k4 - 6.2) < 0.02 && !B(k5["paused"]) && B(k5["playing"]) && Sn(k5["label"]) == "일시정지" && B(k6["paused"]) && Sn(k6["label"]) == "재생" && Math.Abs(k7 - 7.5) < 0.02, $"{k1:0.00} {k2:0.00} 시작 {k3:0.00} 끝 {k4:0.00} {k5.ToJsonString()} {k6.ToJsonString()} 되돌린 끝 {k7:0.00}");
        await Js(ed, "$('start').value = 2; $('start').dispatchEvent(new Event('input', { bubbles: true })); $('end').value = 7.5; $('end').dispatchEvent(new Event('input', { bubbles: true }))");

        // 9) 알림 토스트: 미리보기 칸 왼쪽 아래(타임라인을 안 가림) · 3초 뒤 닫힘
        await Js(ed, "say('시험 알림: 토스트 위치 확인')"); await Wait(400);
        var to = await Js(ed, "(() => { const m = $('message').getBoundingClientRect(), d = $('drop').getBoundingClientRect(), t = document.querySelector('.timeline').getBoundingClientRect(); return { open: csLayout.nle().toast, inDrop: m.left >= d.left && m.bottom <= d.bottom && m.top >= d.top, leftBottom: m.left - d.left < 20 && d.bottom - m.bottom < 20, overTl: m.bottom > t.top, op: getComputedStyle($('message')).opacity }; })()");
        await Shot(ed, "nle-toast");
        await Wait(3200);
        var to2 = await Js(ed, "({ open: csLayout.nle().toast, vis: getComputedStyle($('message')).visibility })");
        Check("알림: 미리보기 왼쪽 아래 토스트 · 타임라인 안 가림 · 3초 뒤 닫힘", B(to["open"]) && B(to["inDrop"]) && B(to["leftBottom"]) && !B(to["overTl"]) && !B(to2["open"]) && Sn(to2["vis"]) == "hidden", $"{to.ToJsonString()} {to2.ToJsonString()}");

        // 10) 모션: 서랍 열림 320ms·닫힘 220ms, 팝오버 280ms, 단추 누름 100ms · 움직임 줄이기 설정이면 0
        var mo = await Js(ed, "(async () => { const d = $('csCutDrawer'), p = $('csFinePop'), get = e => getComputedStyle(e).transitionDuration; const closed = get(d); csLayout.setCutOpen(true); csLayout.setFineOpen(true); const open = get(d), pop = get(p); csLayout.setCutOpen(false); csLayout.setFineOpen(false); const btn = getComputedStyle($('setEnd')).transitionDuration; return { closed, open, pop, btn }; })()");
        await Cdp(ed, "Emulation.setEmulatedMedia", new JsonObject { ["features"] = new JsonArray(new JsonObject { ["name"] = "prefers-reduced-motion", ["value"] = "reduce" }) }); await Wait(150);
        var mr = await Js(ed, "(() => { const all = ['csCutDrawer', 'csFinePop', 'message', 'setEnd'].map(id => getComputedStyle($(id)).transitionDuration.split(',').map(parseFloat)); return { max: Math.max(...all.flat()) }; })()");
        await Cdp(ed, "Emulation.setEmulatedMedia", new JsonObject { ["features"] = new JsonArray(new JsonObject { ["name"] = "prefers-reduced-motion", ["value"] = "no-preference" }) });
        Check("모션: 서랍 열림 0.32초·닫힘 0.22초 · 팝오버 0.28초 · 단추 누름 0.1초 · 움직임 줄이기면 0", Sn(mo["open"]).Contains("0.32s") && Sn(mo["closed"]).Contains("0.22s") && Sn(mo["pop"]).Contains("0.28s") && Sn(mo["btn"]).Contains("0.1s") && Dn(mr["max"]) < 0.01, $"{mo.ToJsonString()} 줄이기 최대 {mr["max"]}초");

        // 11) 옛 배치 글 0건: 보이는 편집 화면 글에 옛 문구(별도 이동 칸·하단 3줄 단추·초 단위 칸)가 없음
        var old = await Js(ed, "(() => { const txt = $('editor').innerText; return ['정확한 위치로 이동', '현재 위치 →', '구간을 드래그해 조절', '썸네일을 클릭하면', '시작 시간 (초)', '끝 시간 (초)', '선택 구간:', '시작(초)', '끝(초)', '구간 막대'].filter(w => txt.includes(w) || [...document.querySelectorAll('.cs-i[data-tip]')].some(i => i.dataset.tip.includes(w))); })()");
        Check("옛 배치 문구 0건(화면 글·ⓘ 말풍선)", old.AsArray().Count == 0, old);
        await Js(ed, "v.pause(); v.currentTime = 4.2"); await Wait(300);
        await Shot(ed, "nle-final-1280x800");
    }
}
