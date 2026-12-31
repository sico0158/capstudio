using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace CapStudio;

/// <summary>GIF 플로팅 녹화 프레임·하단 컨트롤 바·로고/글자 워터마크 자동 시험 및 실측(항목 894)</summary>
static partial class TestRunner
{
    static async Task GifFloatTest()
    {
        UseTestFolders();
        var scr = App.TargetScreen().Bounds;
        var wa = App.TargetScreen().WorkingArea;
        var rect = new Rectangle(scr.X + 120, scr.Y + 100, 480, 320);

        // 시험 배경: 좌상단 어두운 회색(#202020) + 우하단 색상 패턴(워터마크 빨강 픽셀 검출을 명확히)
        CaptureOverlay.TestGrab = r =>
        {
            var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            using var g = Graphics.FromImage(b);
            g.Clear(Color.FromArgb(0x20, 0x20, 0x20));
            using var br = new SolidBrush(Color.FromArgb(0x30, 0x50, 0x70));
            g.FillRectangle(br, r.Width / 2, r.Height / 2, r.Width / 3, r.Height / 3);
            return b;
        };

        // 임시 단축키 등록·해제 추적
        var regIds = new List<int>();
        var unregIds = new List<int>();
        GifFloatSession.TestRegisterHook = (id, mod, vk) => { regIds.Add(id); return true; };
        GifFloatSession.TestUnregisterHook = id => { unregIds.Add(id); };

        try
        {
            // 1) 진입 방식(드래그 후 플로팅)
            Store.S.gifFps = 15; Store.S.recordCursor = true; Store.S.afterRecord = "editor";
            Store.S.gifResizeOn = false; Store.S.gifResizeW = 480; Store.S.gifResizeH = 360;
            Store.S.gifQuality = "high"; Store.S.gifWatermarkOn = false;
            Store.S.gifWatermark = new WatermarkSettings();
            Store.Save();

            App.StartRecord("gif");
            var ov = await WaitOverlay();
            Check("GIF 진입(드래그 후 플로팅): 영역 선택 오버레이 먼저 열림", ov != null && ov.Mode == "record" && GifFloatSession.Current == null, ov?.Mode);
            Drag(ov, rect);
            await Until(() => GifFloatSession.Current != null, 3000);
            var gs = GifFloatSession.Current;
            Check("드래그 완료 후 기존 RecordReady 대신 투명 플로팅 프레임+컨트롤 바 전환",
                gs != null && RecordReady.Current == null && Recorder.Current == null && !Busy.IsBusy && gs.Rect == rect,
                $"{gs?.Rect} bar={gs?.Bar?.Bounds}");

            // 임시 단축키 등록 확인
            Check("플로팅 세션 열림 시 F5·F6 임시 단축키 등록",
                gs.TempHotkeysRegistered && regIds.Contains(GifFloatSession.HK_REC) && regIds.Contains(GifFloatSession.HK_PAUSE),
                $"reg=[{string.Join(",", regIds)}]");

            // 업데이트 차단 조건 확인
            Check("플로팅 준비 중 Updates.Reason 차단", Updates.Reason() == "GIF 녹화 준비 중", Updates.Reason());

            // 2) 캡처 제외 이중 보장 + OS Region 클릭 통과
            GetWindowDisplayAffinity(gs.Frame.Handle, out uint affF);
            GetWindowDisplayAffinity(gs.Bar.Handle, out uint affB);
            bool borderOutside = gs.Frame.Left < rect.Left && gs.Frame.Top < rect.Top && gs.Frame.Right > rect.Right && gs.Frame.Bottom > rect.Bottom;
            bool insidePass = gs.Frame.IsClickThrough(new Point(rect.X + 40, rect.Y + 40));
            bool borderHit = !gs.Frame.IsClickThrough(new Point(rect.X - 2, rect.Y + 60));
            bool chipHit = !gs.Frame.IsClickThrough(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            Check("OS Region 클릭 통과(내부 통과·테두리/중앙 칩 수신) + 테두리 영역 바깥 배치",
                insidePass && borderHit && chipHit && borderOutside,
                $"inside={insidePass} borderHit={borderHit} chipHit={chipHit} affF=0x{affF:X} affB=0x{affB:X}");

            // 3) 8방향 리사이즈·중앙 이동·상단 크기 직접 입력
            var r0 = gs.Rect;
            gs.Frame.ResizeByHandle("e", 31, 0);   // 홀수 입력 → 짝수 정렬
            var rE = gs.Rect;
            gs.Frame.ResizeByHandle("s", 0, 21);
            var rS = gs.Rect;
            gs.Frame.ResizeByHandle("nw", -10, -10);
            var rNW = gs.Rect;
            gs.Frame.ResizeByHandle("ne", 10, -10);
            gs.Frame.ResizeByHandle("sw", -10, 10);
            gs.Frame.ResizeByHandle("se", 10, 10);
            gs.Frame.ResizeByHandle("n", 0, 10);
            gs.Frame.ResizeByHandle("w", 10, 0);
            bool evenAll = (gs.Rect.Width & 1) == 0 && (gs.Rect.Height & 1) == 0 && gs.Rect.Width >= 64 && gs.Rect.Height >= 64;
            var beforeMove = gs.Rect;
            gs.Frame.MoveBy(24, 16);
            bool movedOk = gs.Rect.X == beforeMove.X + 24 && gs.Rect.Y == beforeMove.Y + 16 && gs.Rect.Size == beforeMove.Size;
            gs.Bar.SetInlineSize(520, 340);
            bool inlineOk = gs.Rect.Width == 520 && gs.Rect.Height == 340 && gs.Bar.DimText == "520 × 340";
            gs.Frame.ResizeByHandle("se", -9999, -9999);
            bool minOk = gs.Rect.Width == 64 && gs.Rect.Height == 64;
            gs.Bar.SetInlineSize(480, 320);
            Check("8방향 리사이즈·짝수 정렬·최소 64×64·중앙 이동·상단 수치 직접 입력",
                rE.Width > r0.Width && rS.Height > rE.Height && rNW.X < rS.X && evenAll && movedOk && inlineOk && minOk,
                $"r0={r0.Width}x{r0.Height} rE={rE.Width}x{rE.Height} inline={gs.Bar.DimText}");

            // 4) 컨트롤 바 NearBelow 3분기 배치
            int bw = 560, bh = 104, dpi = 96;
            var bBelow = GifControlBar.NearBelow(new Rectangle(wa.X + 100, wa.Y + 60, 400, 260), bw, bh, dpi);
            var bAbove = GifControlBar.NearBelow(new Rectangle(wa.X + 100, wa.Bottom - 260, 400, 260), bw, bh, dpi);
            var bInside = GifControlBar.NearBelow(new Rectangle(wa.X + 100, wa.Top, 400, wa.Height), bw, bh, dpi);
            Check("컨트롤 바 NearBelow 3분기(아래→위→내부 하단) 작업 영역 내 배치",
                bBelow.Top >= wa.Y + 320 && bBelow.Bottom <= wa.Bottom
                && bAbove.Bottom <= wa.Bottom - 260 && bAbove.Top >= wa.Top
                && bInside.Top >= wa.Top && bInside.Bottom <= wa.Bottom,
                $"below={bBelow} above={bAbove} inside={bInside}");

            // 5) 하단 컨트롤 바 옵션 양방향 동기화 + 빈 로고 체크 시 설정 창 자동 오픈
            gs.Bar.SetResize(true, 320, 200);
            gs.Bar.SetCursor(false);
            gs.Bar.SetFps(12);
            gs.Bar.SetQuality("medium");
            gs.Bar.SetEditAfter(false);
            Check("컨트롤 바 옵션 Store.S 실시간 동기화(출력 리사이즈·커서·FPS·품질·편집 후 저장)",
                Store.S.gifResizeOn && Store.S.gifResizeW == 320 && Store.S.gifResizeH == 200
                && !Store.S.recordCursor && Store.S.gifFps == 12 && Store.S.gifQuality == "medium" && Store.S.afterRecord == "save",
                $"resize={Store.S.gifResizeOn} {Store.S.gifResizeW}x{Store.S.gifResizeH} fps={Store.S.gifFps} q={Store.S.gifQuality} after={Store.S.afterRecord}");

            gs.Bar.SetLogoToggle(true);
            bool wmAutoOpen = await Until(() => App.Find("watermark") != null, 5000);
            Check("빈 로고·문구 상태에서 로고 삽입 체크 시 설정 창 자동 오픈", wmAutoOpen && Store.S.gifWatermarkOn);
            var wmWin = App.Find("watermark");
            if (wmWin != null) { wmWin.Close(); await Until(() => App.Find("watermark") == null, 5000); }

            // 6) 닫기(Alt+F4 포함 창 직접 닫힘) 시 세션·프레임·임시 단축키 해제 확인
            gs.Bar.Close();
            await Wait(200);
            Check("컨트롤 바 직접 닫힘(Alt+F4 경로) 시 프레임·세션·임시 단축키 F5·F6 즉시 해제 및 Updates.Reason 복구",
                GifFloatSession.Current == null && !gs.TempHotkeysRegistered
                && !Application.OpenForms.OfType<GifFrameForm>().Any()
                && unregIds.Contains(GifFloatSession.HK_REC) && unregIds.Contains(GifFloatSession.HK_PAUSE)
                && Updates.Reason() == null,
                $"unreg=[{string.Join(",", unregIds)}]");

            // 7) 품질 3단계 GifPlan 인자 단위 검증
            var jHigh = new GifJob { Source = "a.mp4", Start = 0, End = 2, Width = 320, Height = 200, Fps = 12, Output = "h.gif" };
            var jMed = new GifJob { Source = "a.mp4", Start = 0, End = 2, Width = 320, Height = 200, Fps = 12, Output = "m.gif" };
            var jLow = new GifJob { Source = "a.mp4", Start = 0, End = 2, Width = 320, Height = 200, Fps = 12, Output = "l.gif" };
            GifPlan.ApplyQuality(jHigh, "high"); GifPlan.ApplyQuality(jMed, "medium"); GifPlan.ApplyQuality(jLow, "low");
            string p1H = string.Join(" ", GifPlan.Pass1(jHigh, 320, 12, "p.png"));
            string p2H = string.Join(" ", GifPlan.Pass2(jHigh, 320, 12, "p.png", "h.gif"));
            string p1M = string.Join(" ", GifPlan.Pass1(jMed, 320, 12, "p.png"));
            string p2M = string.Join(" ", GifPlan.Pass2(jMed, 320, 12, "p.png", "m.gif"));
            string p1L = string.Join(" ", GifPlan.Pass1(jLow, 320, 12, "p.png"));
            string p2L = string.Join(" ", GifPlan.Pass2(jLow, 320, 12, "p.png", "l.gif"));
            Check("품질 3단계 + 출력 리사이즈 FFmpeg 인자 정확성",
                p1H.Contains("scale=320:200:flags=lanczos,palettegen=stats_mode=diff") && p2H.Contains("dither=sierra2_4a")
                && p1M.Contains("palettegen=max_colors=128:stats_mode=diff") && p2M.Contains("dither=bayer:bayer_scale=3")
                && p1L.Contains("palettegen=max_colors=64:stats_mode=single") && p2L.Contains("dither=bayer:bayer_scale=5"),
                $"M={p1M} | L={p2L}");

            // 8) 실제 녹화 + 실시간 워터마크 합성 → 바로 저장(출력 리사이즈 320×200 + 품질별 크기 비교) & 편집 후 저장 일치
            Store.S.gifWatermark = new WatermarkSettings
            {
                textEnabled = true, text = "CAPTEST", textColor = "#E53935", fontFamily = "Pretendard",
                fontSize = 24, fontBold = true, outlineColor = "#4A0E0E", outlineWidth = 2,
                textAlpha = 255, textAnchor = 0, textMarginX = 12, textMarginY = 12, textAngle = 0,
            };
            Store.S.gifWatermarkOn = true;
            Store.S.gifFps = 12;
            Store.S.gifResizeOn = true; Store.S.gifResizeW = 320; Store.S.gifResizeH = 200;
            Store.S.gifQuality = "high"; Store.S.afterRecord = "save";
            Store.Save();

            string doneKind = null, donePath = null;
            App.Finished += (k, p) => { doneKind = k; donePath = p; };

            var gsRec = GifFloatSession.Open(rect);
            gsRec.HandleTempHotkey(GifFloatSession.HK_REC); // F5 시작
            await Until(() => Recorder.Current != null && gsRec.Bar.IsRecordingView, 3000);
            bool recClickThrough = gsRec.Frame.IsClickThrough(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            bool recTransStyle = (W.GetWindowLong(gsRec.Frame.Handle, W.GWL_EXSTYLE) & W.WS_EX_TRANSPARENT) != 0;
            Check("녹화 시작 시 중앙 칩 제거·WS_EX_TRANSPARENT 추가·컨트롤 바 녹화 중 전환",
                recClickThrough && recTransStyle && gsRec.Bar.IsRecordingView);

            await Wait(1200);
            gsRec.HandleTempHotkey(GifFloatSession.HK_PAUSE); // F6 일시정지
            bool pausedOk = Recorder.Current?.Paused == true;
            await Wait(400);
            gsRec.HandleTempHotkey(GifFloatSession.HK_PAUSE); // F6 재개
            bool resumedOk = Recorder.Current?.Paused == false;
            await Wait(800);
            var barBeforeStop = gsRec.Bar;
            gsRec.HandleTempHotkey(GifFloatSession.HK_REC); // F5 정지 (afterRecord="save" → 바로 저장)
            bool closingMarked = barBeforeStop.IsClosing;
            await Until(() => doneKind != null, 60000);
            var stats1 = Recorder.LastStats;
            Note("liveWatermarkAvgMs", stats1?.WatermarkAvgMs ?? -1);

            string gifHigh = donePath;
            (int w, int h, int frames) giHigh = gifHigh != null && File.Exists(gifHigh) ? GifInfo(gifHigh) : (0, 0, 0);
            int redInGif = gifHigh != null && File.Exists(gifHigh) ? CountRedPixels(gifHigh) : 0;
            Check("실시간 워터마크 바로 저장 GIF: 320×200 출력 리사이즈·F5 저장 중 전환·F6 일시정지/재개·워터마크 픽셀 존재",
                doneKind == "record-saved" && closingMarked && pausedOk && resumedOk && giHigh.w == 320 && giHigh.h == 200 && giHigh.frames >= 15 && redInGif > 40,
                $"kind={doneKind} closing={closingMarked} gi={giHigh} redPx={redInGif} wmAvgMs={stats1?.WatermarkAvgMs}");
            Toast.CloseCurrent();

            // 동일 설정으로 품질 3단계(high/medium/low) 실제 GIF 파일 크기 비교 (복잡한 패턴 영상으로 변환)
            var complexMp4 = Path.Combine(Store.WorkDir, "qual-test.mp4");
            using (var pat = PatternForm.Make(480, 320))
            {
                var patPng = Path.Combine(Store.WorkDir, "qual-pat.png");
                pat.Save(patPng, ImageFormat.Png);
                await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-loop", "1", "-i", patPng, "-t", "1.5", "-r", "12", "-c:v", "libx264", "-pix_fmt", "yuv420p", complexMp4 }, timeoutMs: 20000);
            }
            long szHigh = 0, szMed = 0, szLow = 0;
            foreach (var q in new[] { "high", "medium", "low" })
            {
                var j = new GifJob { Source = complexMp4, Start = 0, End = 1.5, Width = 320, Height = 200, Fps = 12, Output = Path.Combine(Store.GifFolder(), $"q-{q}.gif") };
                GifPlan.ApplyQuality(j, q);
                var r = await FfmpegService.ExportGifAsync(j, null, CancellationToken.None);
                if (q == "high") szHigh = r.Size; else if (q == "medium") szMed = r.Size; else szLow = r.Size;
            }
            Note("qualitySizes", new JsonObject { ["high"] = szHigh, ["medium"] = szMed, ["low"] = szLow });
            Check("품질 3단계 실제 GIF 변환 크기 단조 감소(high >= medium >= low)",
                szHigh > 0 && szMed > 0 && szLow > 0 && szHigh >= szMed && szMed >= szLow,
                $"high={szHigh}B med={szMed}B low={szLow}B");

            // 9) 편집 후 저장: 녹화 원본에 워터마크 포함 + 편집기 초기 내보내기 폭 전달
            doneKind = null; donePath = null;
            Store.S.afterRecord = "editor";
            Store.S.gifResizeOn = true; Store.S.gifResizeW = 360; Store.S.gifResizeH = 240;
            Store.Save();
            var gsEd = GifFloatSession.Open(rect);
            gsEd.StartRecording();
            await Until(() => Recorder.Current != null, 3000);
            await Wait(1200);
            gsEd.StopRecording(false);
            await Until(() => doneKind != null, 30000);

            int redInMp4 = 0;
            if (donePath != null && File.Exists(donePath))
            {
                var framePng = Path.Combine(Store.WorkDir, "rec-ed-frame.png");
                await FfmpegService.RunAsync(new[] { "-hide_banner", "-y", "-i", donePath, "-frames:v", "1", framePng }, timeoutMs: 15000);
                if (File.Exists(framePng)) redInMp4 = CountRedPixels(framePng);
            }
            var ed = App.Find("editor");
            bool edReady = ed != null && await Until(() => ed.Ready, 30000);
            string initW = "";
            if (edReady)
            {
                await Js(ed, Prep);
                initW = Sn(await Js(ed, "(async () => { await __until(() => file && /^GIF녹화_/.test(file.name) && v.readyState >= 1, 20000); await new Promise(r => setTimeout(r, 200)); return $('width').value; })()"));
                ed.Close();
            }
            Check("편집 후 저장: 녹화 원본 워터마크 픽셀 일치 + 편집기 초기 내보내기 폭(360) 반영",
                doneKind == "record-editor" && redInMp4 > 40 && initW == "360",
                $"kind={doneKind} redPx={redInMp4} editorWidth={initW}");

            // 10) 녹화 중 [취소] 버튼 클릭 시 컨트롤 바·프레임·세션·녹화 전부 종료(잔존 창 0)
            var gsCancel = GifFloatSession.Open(rect);
            gsCancel.StartRecording();
            await Until(() => Recorder.Current != null && gsCancel.Bar.IsRecordingView, 3000);
            await Wait(400);
            bool cancelClicked = gsCancel.Bar.PressRecButton("취소");
            await Wait(300);
            Check("녹화 중 [취소] 클릭 시 컨트롤 바·프레임·세션·녹화 전부 종료(잔존 창 0)",
                cancelClicked && Recorder.Current == null && GifFloatSession.Current == null
                && !Application.OpenForms.OfType<GifControlBar>().Any()
                && !Application.OpenForms.OfType<GifFrameForm>().Any()
                && !Busy.IsBusy,
                $"clicked={cancelClicked} bars={Application.OpenForms.OfType<GifControlBar>().Count()} frames={Application.OpenForms.OfType<GifFrameForm>().Count()}");
        }
        finally
        {
            GifFloatSession.TestRegisterHook = null;
            GifFloatSession.TestUnregisterHook = null;
            GifFloatSession.Current?.Cancel();
            CaptureOverlay.TestGrab = null;
        }
    }

    static int CountRedPixels(string imagePath)
    {
        using var bmp = new Bitmap(imagePath);
        int count = 0;
        int limX = Math.Min(bmp.Width, 240), limY = Math.Min(bmp.Height, 120);
        for (int y = 0; y < limY; y++)
            for (int x = 0; x < limX; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.R > 160 && c.G < 90 && c.B < 90) count++;
            }
        return count;
    }

    static async Task WatermarkTest()
    {
        UseTestFolders();
        // 중립 배경(보라 픽셀 0)
        CaptureOverlay.TestGrab = r =>
        {
            var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            using var g = Graphics.FromImage(b);
            g.Clear(Color.FromArgb(0x28, 0x28, 0x28));
            return b;
        };

        try
        {
            // 1) 투명 PNG 로고 생성 (40×20 초록색, 왼쪽 반은 반투명 α=128)
            var logoFile = Path.Combine(Store.WorkDir, "test-logo.png");
            using (var lb = new Bitmap(40, 20, PixelFormat.Format32bppArgb))
            {
                for (int y = 0; y < 20; y++)
                    for (int x = 0; x < 40; x++)
                        lb.SetPixel(x, y, Color.FromArgb(x < 20 ? 128 : 255, 0x20, 0xD0, 0x60));
                lb.Save(logoFile, ImageFormat.Png);
            }

            // 2) 9방향 앵커·여백·크기·투명도 픽셀 검증
            bool allAnchorsOk = true;
            var canvas = new Size(300, 200);
            for (int anc = 0; anc < 9; anc++)
            {
                var cfg = new WatermarkSettings
                {
                    logoEnabled = true, logoPath = logoFile, logoScale = 100, logoAlpha = 255,
                    logoAnchor = anc, logoMarginX = 12, logoMarginY = 16,
                };
                using var layer = WatermarkRenderer.RenderLayer(canvas, cfg, out bool miss);
                var (ex, ey) = WatermarkRenderer.AnchorPos(anc, 300, 200, 40, 20, 12, 16);
                var pOpaque = layer.GetPixel(ex + 30, ey + 10);
                var pSemi = layer.GetPixel(ex + 10, ey + 10);
                if (miss || pOpaque.A < 250 || pOpaque.G < 180 || pSemi.A < 100 || pSemi.A > 155) allAnchorsOk = false;
            }
            Check("로고 PNG 9방향 앵커·여백·알파 채널 정확성", allAnchorsOk);

            // 3) 크기 비율(50% / 200%) + 투명도 + 글자(외곽선·각도·누락 로고 폴백)
            var scaleCfg = new WatermarkSettings { logoEnabled = true, logoPath = logoFile, logoScale = 200, logoAlpha = 128, logoAnchor = 0, logoMarginX = 5, logoMarginY = 5 };
            using (var scaled = WatermarkRenderer.RenderLayer(canvas, scaleCfg, out bool miss2))
            {
                var pIn = scaled.GetPixel(75, 35); // 200% → 80×40, (5+70, 5+30)
                var pOut = scaled.GetPixel(95, 50);
                Check("로고 크기 비율(200%)·투명도(128) 픽셀 검증", !miss2 && pIn.A is > 100 and < 155 && pOut.A == 0, $"inA={pIn.A} outA={pOut.A}");
            }

            var txt0 = new WatermarkSettings { textEnabled = true, text = "CapStudio", textColor = "#E53935", outlineColor = "#4A0E0E", outlineWidth = 2, textAlpha = 220, textAnchor = 4, textAngle = 0 };
            var txt45 = txt0.Clone(); txt45.textAngle = 45;
            using var l0 = WatermarkRenderer.CreateLayer(canvas, txt0, out _);
            using var l45 = WatermarkRenderer.CreateLayer(canvas, txt45, out _);
            Check("글자 워터마크(색·외곽선·투명도·회전 각도 0° vs 45° 바운딩 변화)",
                l0 != null && l45 != null && l45.DirtyBounds.Height > l0.DirtyBounds.Height + 10,
                $"0deg={l0?.DirtyBounds} 45deg={l45?.DirtyBounds}");

            var missCfg = new WatermarkSettings { logoEnabled = true, logoPath = @"Z:\no-such-logo-file.png", textEnabled = true, text = "Fallback" };
            using (var lMiss = WatermarkRenderer.CreateLayer(canvas, missCfg, out bool missingFlag))
            {
                Check("로고 파일 누락 시 예외 없이 missing=true 보고 및 글자 정상 합성", missingFlag && lMiss != null && lMiss.HasPixels);
            }

            // 4) 1080p 및 4K(3840×2160) 캐시 AlphaBlend 프레임당 처리 시간 실측 (목표 < 2.0ms, 권장 < 1.0ms)
            var benchCfg = new WatermarkSettings
            {
                logoEnabled = true, logoPath = logoFile, logoScale = 150, logoAlpha = 230, logoAnchor = 2, logoMarginX = 24, logoMarginY = 24,
                textEnabled = true, text = "CapStudio 4K Benchmark", textColor = "#E53935", fontFamily = "Pretendard",
                fontSize = 22, fontBold = true, outlineColor = "#4A0E0E", outlineWidth = 2, textAlpha = 230, textAnchor = 8, textMarginX = 24, textMarginY = 24, textAngle = -10,
            };
            var (avg1080, p95_1080) = BenchWatermark(new Size(1920, 1080), benchCfg, 100);
            var (avg4k, p95_4k) = BenchWatermark(new Size(3840, 2160), benchCfg, 100);
            Note("bench1080pAvgMs", avg1080); Note("bench1080pP95Ms", p95_1080);
            Note("bench4kAvgMs", avg4k); Note("bench4kP95Ms", p95_4k);
            Check("워터마크 캐시 합성 프레임당 처리 시간(목표 < 2.0ms: 1080p·4K)",
                avg1080 < 2.0 && avg4k < 2.0,
                $"1080p avg={avg1080:F3}ms p95={p95_1080:F3}ms | 4K avg={avg4k:F3}ms p95={p95_4k:F3}ms");

            // 5) 로고 설정 창(ui/watermark.html) WebView2 UI 감사 + 미리보기 응답 속도 + 저장 영속성
            Store.S.gifWatermark = new WatermarkSettings();
            Store.S.gifWatermarkOn = false;
            Store.Save();

            var wm = await OpenReady("watermark");
            await Js(wm, "watermarkTest.ready");
            Check("로고 설정 창 열림 시 Updates.Reason 차단", Updates.Reason() == "로고 설정 창 열림", Updates.Reason());

            await AuditPage(wm, "watermark-logo", "#pickLogo");
            await HierCheck(wm, "로고 설정(이미지 탭)", needPrimary: true, disable: "#pickLogo");

            var pv1 = await Js(wm, "(async () => { const t0 = performance.now(); await watermarkTest.setDraft({ logoEnabled: true, logoPath: " + Q(logoFile) + ", logoScale: 120, logoAlpha: 220, logoAnchor: 2, logoMarginX: 16, logoMarginY: 16 }); return { dt: Math.round(performance.now() - t0), m: watermarkTest.metrics() }; })()");
            Check("로고 설정 미리보기 갱신 150ms 이내 + C# 투명 PNG 수신",
                Dn(pv1["dt"]) < 150 && Dn(pv1["m"]["overlaySrcLen"]) > 200 && !B(pv1["m"]["lastLogoMissing"]),
                pv1.ToJsonString());

            // 글자 탭 전환 + 감사 + 폰트 선택 + 적용 저장
            await Js(wm, "watermarkTest.setTab('text')");
            await Wait(250);
            await AuditPage(wm, "watermark-text", "#pickFont");
            Dialogs.TestAnswers.Enqueue("Malgun Gothic|18|1|1");
            await Js(wm, "document.getElementById('pickFont').click()");
            await Wait(300);
            await Js(wm, "(() => { const e = id => document.getElementById(id); e('textEnabled').checked = true; e('textEnabled').dispatchEvent(new Event('change')); e('wmText').value = 'DemoMark'; e('wmText').dispatchEvent(new Event('input')); e('textAngle').value = '-12'; e('textAngle').dispatchEvent(new Event('change')); })()");
            await Wait(150);
            await Js(wm, "document.getElementById('btnApply').click()");
            bool closed = await Until(() => App.Find("watermark") == null, 5000);
            Check("로고 설정 적용·저장·창 닫힘·Updates.Reason 해제",
                closed && Updates.Reason() == null
                && Store.S.gifWatermarkOn
                && Store.S.gifWatermark.logoEnabled && Store.S.gifWatermark.logoPath == logoFile
                && Store.S.gifWatermark.textEnabled && Store.S.gifWatermark.text == "DemoMark"
                && Store.S.gifWatermark.fontFamily == "Malgun Gothic" && Store.S.gifWatermark.fontSize == 18 && Store.S.gifWatermark.fontBold && Store.S.gifWatermark.fontItalic
                && Store.S.gifWatermark.textAngle == -12,
                $"closed={closed} text={Store.S.gifWatermark.text} font={Store.S.gifWatermark.fontFamily} {Store.S.gifWatermark.fontSize}");
        }
        finally
        {
            App.Find("watermark")?.Close();
            CaptureOverlay.TestGrab = null;
        }
    }

    static (double avgMs, double p95Ms) BenchWatermark(Size size, WatermarkSettings cfg, int iterations)
    {
        using var layer = WatermarkRenderer.CreateLayer(size, cfg, out _);
        IntPtr screen = W.GetDC(IntPtr.Zero);
        IntPtr mem = W.CreateCompatibleDC(screen);
        var bi = new W.BITMAPINFOHEADER { biSize = 40, biWidth = size.Width, biHeight = -size.Height, biPlanes = 1, biBitCount = 32 };
        IntPtr dib = W.CreateDIBSection(screen, ref bi, 0, out _, IntPtr.Zero, 0);
        IntPtr old = W.SelectObject(mem, dib);
        try
        {
            // 워밍업 5회
            for (int i = 0; i < 5; i++) layer.Draw(mem);
            var times = new double[iterations];
            for (int i = 0; i < iterations; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                layer.Draw(mem);
                times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            return (Math.Round(times.Average(), 3), Math.Round(times[(int)(iterations * 0.95)], 3));
        }
        finally
        {
            W.SelectObject(mem, old);
            W.DeleteObject(dib);
            W.DeleteDC(mem);
            W.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
