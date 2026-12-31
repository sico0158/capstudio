// CapStudio 편집기 추가 기능. 원본 editor.html은 그대로 두고, 이 파일이 화면에 버튼을 넣고 원본 함수에 연결한다.
//  1) 녹화가 끝난 영상 받기(loadVideo)   2) 영상 영역 자르기(자유·16:9·1:1)   3) 타임라인 중간 구간 삭제
//  4) FFmpeg 2-pass GIF(5MB·10MB 프리셋, FFmpeg가 없으면 원본 인코더)   5) 변환 뒤 파일 복사·폴더 열기
//  6) 오디오 합성(mux.html)·앱 설정(settings.html)을 새 창 없이 이 창의 화면으로(iframe). 편집 화면은 숨기기만 해서 편집 상태가 그대로 남는다
// 원본 스크립트의 전역(scenes, activeScene, file, busy, rotation, flipped, v, $ …)을 이름으로 그대로 쓴다.
(function () {
  'use strict';
  const cs = window.capStudio;
  if (!cs) return; // 일반 브라우저에서 열면 원본 그대로 동작

  const KEY = 'capstudio-editor-v1';
  const prefs = Object.assign({ engine: 'ffmpeg', preset: '' }, (() => { try { return JSON.parse(localStorage.getItem(KEY) || '{}'); } catch (e) { return {}; } })());
  const savePrefs = () => { try { localStorage.setItem(KEY, JSON.stringify(prefs)); } catch (e) { } };
  const el = (tag, props, ...kids) => { const n = document.createElement(tag); if (props) for (const k in props) { if (k === 'style') n.style.cssText = props[k]; else if (k in n) n[k] = props[k]; else n.setAttribute(k, props[k]); } n.append(...kids); return n; };
  const clamp = (x, a, b) => Math.max(a, Math.min(b, x));
  // 시간 표기는 편집기 화면 전체와 같은 분:초.백분의 일초(예 00:03.50)
  const sec = t => { const c = Math.round(Math.max(0, t) * 100), m = Math.floor(c / 6000), s = (c - m * 6000) / 100; return String(m).padStart(2, '0') + ':' + s.toFixed(2).padStart(5, '0'); };

  // ---------- 재생 중단은 오류가 아님(항목 643) ----------
  // play()가 실제로 시작되기 전(탐색 중 등)에 멈추거나 다른 영상을 불러오면 브라우저가 AbortError로 알린다. 원본은 이것도 '재생 실패'로 알리므로
  // 미리보기 <video>에서만 중단을 정상 끝으로 돌려준다. 못 여는 영상(NotSupportedError) 같은 진짜 실패는 그대로 알린다
  v.play = function () { return HTMLMediaElement.prototype.play.call(v).catch(e => { if (!e || e.name !== 'AbortError') throw e; }); };

  // ---------- 모양 ----------
  document.head.append(el('style', { textContent: `
.cs-i{display:inline-flex;align-items:center;justify-content:center;width:16px;height:16px;border-radius:50%;border:1px solid #6b7390;color:#b9c0d8;font-size:11px;line-height:1;cursor:help;margin-left:6px;flex:0 0 auto;user-select:none}
.cs-tip{position:fixed;z-index:9999;max-width:280px;padding:8px 10px;border-radius:8px;background:#262a3a;border:1px solid #4a5170;color:#e9ebf5;font-size:12px;line-height:1.5;box-shadow:0 8px 24px #0008;pointer-events:none;opacity:0;transform:translateY(3px);transition:opacity .12s ease-out,transform .12s ease-out}
.cs-tip.on{opacity:1;transform:none}
.cs-box{margin:10px 0;padding:10px;border:1px solid #526278;border-radius:9px}
.cs-box label{display:flex;align-items:center}
.cs-state{font-size:12px;color:#b3b9cc;margin-top:8px;overflow-wrap:anywhere}
.cs-bar{height:6px;border-radius:4px;background:#2a2f42;overflow:hidden;margin-top:8px;display:none}
.cs-fold{overflow:hidden;max-height:0;opacity:0;transition:max-height .18s ease,opacity .18s ease}
.cs-fold.cs-open{max-height:120px;opacity:1}
@media (prefers-reduced-motion:reduce){.cs-fold{transition:none}}
.cs-bar>i{display:block;height:100%;width:0;background:#8f78ff;transition:width .15s linear}
#csCrop{position:absolute;z-index:6;touch-action:none;cursor:crosshair}
#csCrop .cs-crop-box{position:absolute;border:1.5px solid #fff;box-shadow:0 0 0 9999px rgba(4,6,12,.62);cursor:move}
#csCrop .cs-crop-size{position:absolute;left:0;top:-24px;padding:2px 7px;border-radius:5px;background:#111522;color:#fff;font-size:11px;white-space:nowrap}
#csCrop .cs-h{position:absolute;width:12px;height:12px;background:#fff;border:1px solid #1b1e2b;border-radius:2px}
#csCrop .cs-h[data-h=nw]{left:-7px;top:-7px;cursor:nwse-resize}#csCrop .cs-h[data-h=ne]{right:-7px;top:-7px;cursor:nesw-resize}
#csCrop .cs-h[data-h=sw]{left:-7px;bottom:-7px;cursor:nesw-resize}#csCrop .cs-h[data-h=se]{right:-7px;bottom:-7px;cursor:nwse-resize}
#csCrop .cs-h[data-h=n]{left:calc(50% - 6px);top:-7px;cursor:ns-resize}#csCrop .cs-h[data-h=s]{left:calc(50% - 6px);bottom:-7px;cursor:ns-resize}
#csCrop .cs-h[data-h=w]{left:-7px;top:calc(50% - 6px);cursor:ew-resize}#csCrop .cs-h[data-h=e]{right:-7px;top:calc(50% - 6px);cursor:ew-resize}
.cs-cut-band{position:absolute;top:10px;height:7px;background:#ff6b6b;border-radius:5px;pointer-events:none;display:none;opacity:.9}
#csDoneRow{display:none}
` }));

  // ⓘ 안내: 이름 옆 동그라미에 마우스를 올리면 한 줄 풍선
  const tipEl = el('div', { className: 'cs-tip', role: 'tooltip' }); document.body.append(tipEl);
  let tipTimer = 0;
  function info(text) {
    const i = el('span', { className: 'cs-i', textContent: 'i', tabIndex: 0 }); i.dataset.tip = text; i.setAttribute('aria-label', text);
    const show = () => { clearTimeout(tipTimer); tipTimer = setTimeout(() => { tipEl.textContent = text; const r = i.getBoundingClientRect(); tipEl.style.left = clamp(r.left - 20, 8, innerWidth - 296) + 'px'; tipEl.style.top = '0px'; tipEl.classList.add('on'); const h = tipEl.offsetHeight; tipEl.style.top = (r.bottom + 8 + h > innerHeight ? r.top - h - 8 : r.bottom + 8) + 'px'; }, 350); };
    const hide = () => { clearTimeout(tipTimer); tipEl.classList.remove('on'); };
    i.addEventListener('mouseenter', show); i.addEventListener('mouseleave', hide); i.addEventListener('focus', show); i.addEventListener('blur', hide);
    return i;
  }

  // ---------- 이름·옆 메뉴 ----------
  const logo = document.querySelector('.logo'); if (logo) logo.innerHTML = 'Cap <b>Studio</b>';
  const side = document.querySelector('.side');
  if (side) {
    const add = (text, fn) => { const b = el('button', { className: 'nav', type: 'button', textContent: text }); b.onclick = fn; side.append(b); return b; };
    add('📸 캡처·녹화', () => cs.openWindow('launcher'));
    add('🎧 오디오 합성', () => openPage('mux')).dataset.tab = 'csMux';
    add('🛠 앱 설정', () => openPage('settings')).dataset.tab = 'csSettings';
  }

  // ---------- 6) 오디오 합성·앱 설정 화면 ----------
  // 원본 탭과 같은 방식(.nav·.section의 active)이라 원본 탭을 누르면 이 화면도 같이 내려간다. 화면은 처음 볼 때 한 번만 만들고 계속 둔다
  const PAGES = { mux: { id: 'csMux', title: '오디오 합성' }, settings: { id: 'csSettings', title: '앱 설정' } };
  const NAV_VIEW = { csMux: 'mux', csSettings: 'settings' };
  const inner = name => { const f = $(PAGES[name].id).firstChild; return (f && f.contentWindow && f.contentWindow.csPage) || null; };
  for (const name in PAGES) document.querySelector('.main').append(el('section', { className: 'section cs-page', id: PAGES[name].id }));
  let view = 'editor';
  function openPage(name) {
    const box = $(PAGES[name].id), nav = side.querySelector(`[data-tab="${PAGES[name].id}"]`);
    if (box.classList.contains('active')) return;
    document.querySelectorAll('.nav,.section').forEach(x => x.classList.remove('active'));
    nav.classList.add('active'); box.classList.add('active');
    if (!box.firstChild) box.append(el('iframe', { src: name + '.html', title: PAGES[name].title }));
  }
  // 어떤 길로 바뀌었든(메뉴 누르기, 원본의 showEditor·Ctrl+S, 프로그램 요청) 메뉴 단추의 click이 지나가므로 여기 한 곳에서 맞춘다
  function syncView() {
    const nav = side.querySelector('.nav.active'); if (!nav) return;
    const next = NAV_VIEW[nav.dataset.tab] || nav.dataset.tab, was = view; if (next === was) return;
    view = next;
    if (PAGES[was]) {
      const p = inner(was); if (p && p.leave) p.leave();
      if (document.activeElement && document.activeElement.tagName === 'IFRAME') { document.activeElement.blur(); window.focus(); } // 숨은 화면에 초점이 남으면 편집기 단축키가 안 듣는다
    }
    if (PAGES[next]) {
      // 안 보이는 화면에서 소리가 나거나 재생 위치가 흘러가지 않게 멈춘다. 내보내는 중에는 재생이 곧 녹화라 건드리지 않는다
      if (!busy) { if (allPreview) stopAllPreview(); else v.pause(); }
      const p = inner(next); if (p && p.enter) p.enter(); // 처음 만드는 중이면 화면이 스스로 불러온다
    } else if (PAGES[was]) {
      // 앱 설정에서 바꿨을 수 있는 것: FFmpeg 설치·경로, 저장 폴더
      if (!ff.installing && !busy) refreshFf();
      window.gifStudioDesktop.getExportFolders().then(d => { $('gifExportFolder').value = d.gif || ''; $('videoExportFolder').value = d.video || ''; }).catch(() => { });
    }
    cs.viewChanged(view);
  }
  if (side) side.addEventListener('click', syncView);
  function showView(name) {
    if (PAGES[name]) side.querySelector(`[data-tab="${PAGES[name].id}"]`).click();
    else if (PAGES[view]) showEditor();
  }
  // 내보내는 동안 원본이 왼쪽 메뉴를 전부 막는다. 트레이로 들어온 안쪽 화면에서는 진행 상황과 취소 단추가 있는 편집 화면으로 돌아갈 수 있게 한다
  addEventListener('click', e => { if (busy && PAGES[view] && e.isTrusted && e.target.closest('.side [data-tab="editor"]')) { e.preventDefault(); e.stopImmediatePropagation(); showView('editor'); } }, true);
  cs.on('showView', m => showView(m.name));
  cs.on('applying', m => { document.querySelector('.app').inert = !!m.on; });
  // 이 화면이 보이는 동안 메뉴 단추에 초점이 있어도 편집기 단축키(실행 취소·프로젝트 저장)가 안 보이는 편집 내용을 바꾸지 않게 한다
  addEventListener('keydown', e => { if (PAGES[view] && (e.ctrlKey || e.metaKey) && ['z', 'y', 's'].includes(e.key.toLowerCase())) { e.preventDefault(); e.stopImmediatePropagation(); } }, true);

  // 끄면 잃는 작업: 불러온 씬, 불러오는 중인 녹화 영상, 오디오 합성에서 고른 파일
  let loading = 0, importing = 0;
  function reportWork() {
    const m = inner('mux');
    cs.workChanged([scenes.length || loading ? '편집 중인 영상 있음' : '', m && m.hasWork() ? '오디오 합성 작업 있음' : '', importing ? '프로젝트 가져오는 중' : ''].filter(Boolean).join(' · '));
  }
  { // 백업 가져오기는 프로젝트를 하나씩 저장한다. 도중에 꺼지면 일부만 남는다
    const pick = $('projectBackupFile'), original = pick.onchange;
    pick.onchange = async e => { importing++; reportWork(); try { await original.call(pick, e); } finally { importing--; reportWork(); } };
  }
  new MutationObserver(reportWork).observe($('sceneList'), { childList: true });

  function fold(node, on, display) {
    if (!node) return;
    clearTimeout(node._foldTimer);
    if (on) {
      if (getComputedStyle(node).display !== 'none' && node.classList.contains('cs-open')) return;
      node.classList.add('cs-fold'); node.style.display = display || 'block'; void node.offsetHeight; node.classList.add('cs-open');
    } else {
      if (getComputedStyle(node).display === 'none') return;
      node.classList.add('cs-fold'); node.classList.remove('cs-open');
      node._foldTimer = setTimeout(() => { node.style.display = 'none'; }, 200);
    }
  }

  // ---------- FFmpeg 상태 ----------
  const ff = { ok: false, where: '', installing: false };
  // 앱 설정에서 설치가 끝났을 때. 내보내는 중이면 끝난 뒤에 다시 읽는다
  function ffChanged() { if (busy) setTimeout(ffChanged, 500); else if (!ff.installing) refreshFf(); }
  async function refreshFf() {
    try { const r = await cs.ffmpegInfo(); ff.ok = !!r.ok; ff.where = r.where || ''; } catch (e) { ff.ok = false; }
    renderFf();
  }
  function renderFf() {
    const s = $('csFfState'), b = $('csFfInstall'); if (!s) return;
    if (ff.installing) return;
    s.textContent = ff.ok ? 'FFmpeg 사용 가능 · ' + ff.where : 'FFmpeg 없음 · 기본 인코더로 변환';
    fold(b, !ff.ok, 'block'); b.textContent = 'FFmpeg 설치';
  }
  const useFfmpeg = () => prefs.engine === 'ffmpeg' && ff.ok;

  // ---------- GIF 설정 칸 ----------
  const gifPanel = $('gifSettingsPanel');
  if (gifPanel) {
    const engine = el('select', { id: 'csGifEngine', style: 'width:100%;max-width:none' },
      el('option', { value: 'ffmpeg', textContent: 'FFmpeg 2-pass' }), el('option', { value: 'js', textContent: '기본 인코더' }));
    const preset = el('select', { id: 'csGifPreset', style: 'width:100%;max-width:none' },
      el('option', { value: '', textContent: '제한 없음' }), el('option', { value: '5', textContent: '5MB · 640px · 15fps' }), el('option', { value: '10', textContent: '10MB · 960px · 15fps' }));
    const bar = el('div', { className: 'cs-bar', id: 'csFfBar' }, el('i'));
    const install = el('button', { id: 'csFfInstall', type: 'button', textContent: 'FFmpeg 설치', style: 'width:100%;margin-top:8px;display:none' });
    const box = el('div', { className: 'cs-box', id: 'csGifBox' },
      el('label', { htmlFor: 'csGifEngine' }, '변환 엔진', info('FFmpeg는 선택 씬 GIF를 더 빠르고 선명하게 변환. 전체 씬 GIF와 FFmpeg가 없을 때는 기본 인코더 사용')), engine,
      el('label', { htmlFor: 'csGifPreset', style: 'margin-top:10px' }, '용량 프리셋', info('정한 용량을 넘으면 가로 크기와 FPS를 줄여 최대 2번 다시 변환. FFmpeg 변환에만 적용')), preset,
      el('div', { className: 'cs-state', id: 'csFfState', role: 'status', textContent: 'FFmpeg 확인 중' }), bar, install);
    const title = $('gifSettingsTitle'); title ? title.after(box) : gifPanel.prepend(box);
    engine.value = prefs.engine === 'js' ? 'js' : 'ffmpeg'; preset.value = ['5', '10'].includes(prefs.preset) ? prefs.preset : '';
    engine.onchange = () => { prefs.engine = engine.value; savePrefs(); };
    preset.onchange = () => {
      prefs.preset = preset.value; savePrefs();
      if (preset.value) { $('width').value = preset.value === '5' ? '640' : '960'; $('fps').value = '15'; for (const id of ['width', 'fps']) $(id).dispatchEvent(new Event('change', { bubbles: true })); }
    };
    // 가로·FPS를 직접 바꾸면 프리셋 표시는 그대로 두되 목표 용량만 남는다
    install.onclick = async () => {
      if (ff.installing) { cs.cancelJob('ffmpeg-install'); return; }
      ff.installing = true; install.textContent = '설치 취소'; fold(bar, true, 'block'); bar.firstChild.style.width = '0%';
      const off = cs.on('ffmpegInstall', m => { $('csFfState').textContent = 'FFmpeg ' + m.label + ' ' + Math.round((m.p || 0) * 100) + '%'; bar.firstChild.style.width = Math.round((m.p || 0) * 100) + '%'; });
      let fail = '';
      try { await cs.installFfmpeg(); } catch (e) { if (!e.cancelled) fail = e.message; }
      off(); ff.installing = false; fold(bar, false);
      await refreshFf();
      if (view === 'settings') { const p = inner('settings'); if (p && p.recheck) p.recheck(); }
      if (fail) $('csFfState').textContent = 'FFmpeg 설치 실패: ' + fail;
    };
  }

  // ---------- 변환 완료 창: 파일 복사 · 폴더 열기 ----------
  let lastOutput = '';
  const doneRow = el('div', { className: 'controls', id: 'csDoneRow' });
  const copyBtn = el('button', { type: 'button', id: 'csCopyFile', textContent: '파일 복사', style: 'flex:1' });
  const pathBtn = el('button', { type: 'button', id: 'csCopyPath', textContent: '경로 복사', style: 'flex:1' });
  const showBtn = el('button', { type: 'button', id: 'csShowFile', textContent: '폴더 열기', style: 'flex:1' });
  doneRow.append(copyBtn, pathBtn, showBtn);
  pathBtn.onclick = async () => { try { await cs.copyText(lastOutput); $('status').textContent = '파일 경로를 복사했습니다.'; } catch (e) { $('status').textContent = e.message; } };
  const card = document.querySelector('#convertDialog .convert-dialog-card');
  if (card) card.querySelector('.controls').before(doneRow);
  copyBtn.onclick = async () => { try { await cs.copyFileToClipboard(lastOutput); $('status').textContent = '파일을 복사했습니다. 붙여넣기(Ctrl+V)로 첨부할 수 있습니다.'; } catch (e) { $('status').textContent = e.message; } };
  showBtn.onclick = () => cs.showInFolder(lastOutput);
  // 원본 함수에 끼워 넣기: 변환을 시작하면 버튼을 감추고, 저장된 파일이 생기면 끝날 때 보여 준다
  const origOpen = window.openConvertDialog, origFinish = window.finishConvertDialog, origSave = window.saveBlobToConfiguredFolder;
  window.openConvertDialog = function () { lastOutput = ''; clearTimeout(doneRow._foldTimer); doneRow.classList.remove('cs-open'); doneRow.style.display = 'none'; return origOpen.apply(this, arguments); };
  window.finishConvertDialog = function () { const r = origFinish.apply(this, arguments); fold(doneRow, !!lastOutput, 'flex'); return r; };
  window.saveBlobToConfiguredFolder = async function (blob, name, kind) { const p = await origSave.apply(this, arguments); if (p && kind === 'gif') lastOutput = p; return p; };
  cs.on('download', m => { if (m.path && /\.gif$/i.test(m.path)) { lastOutput = m.path; if ($('closeConvertDialog').style.display !== 'none') fold(doneRow, true, 'flex'); } });

  // ---------- 편집기 설정의 자동 저장 경로: 폴더 열기 · 위치 변경 ----------
  for (const [kind, cap] of [['gif', 'Gif'], ['video', 'Video']]) {
    const pick = $('pick' + cap + 'ExportFolder'); if (!pick) continue;
    pick.textContent = '위치 변경';
    pick.before(el('button', { type: 'button', id: 'csOpen' + cap + 'Folder', textContent: '폴더 열기', onclick: async () => {
      const say = t => { $('exportFolderStatus').textContent = t; };
      if (!$(kind + 'ExportFolder').value) { say('저장 폴더 미설정'); return; }
      try { say(''); await cs.openFolder(kind, true); } catch (e) { say('폴더 열기 실패: ' + e.message); }
    } }));
  }

  // ---------- 1) 녹화가 끝난 영상 받기 ----------
  async function waitIdle() { for (let i = 0; i < 600 && busy; i++) await new Promise(r => setTimeout(r, 100)); }
  async function loadFromProgram(m) {
    loading++; reportWork();
    try {
      await waitIdle();
      if (allPreview) stopAllPreview(false);
      say('녹화 영상을 불러오는 중...');
      const blob = await (await fetch(m.url)).blob();
      const f = new File([blob], m.name || 'recording.mp4', { type: 'video/mp4', lastModified: Date.now() });
      cs.registerPath(f, m.path);
      showEditor();
      load(f);
      if (m.kind === 'gif') {
        $('gifTab').click();
        if (m.resizeWidth > 0) {
          const applyW = () => {
            const wIn = $('width'); if (!wIn) return;
            const val = String(m.resizeWidth);
            if (!Array.from(wIn.options).some(o => o.value === val)) {
              let custom = wIn.querySelector('option[data-cs-custom]');
              if (!custom) { custom = document.createElement('option'); custom.dataset.csCustom = '1'; wIn.append(custom); }
              custom.value = val; custom.textContent = val;
            }
            wIn.value = val;
            wIn.dispatchEvent(new Event('change', { bubbles: true }));
          };
          v.addEventListener('loadedmetadata', applyW, { once: true });
          applyW();
        }
      } else if (m.kind === 'mp4') $('videoTab').click();
      cs.notify('videoLoaded');
    } catch (e) { say('녹화 영상을 불러오지 못했습니다: ' + e.message); cs.notify('videoLoadFailed'); }
    finally { loading--; reportWork(); }
  }
  cs.on('loadVideo', loadFromProgram);

  // 원본 파일의 실제 경로(끌어다 놓은 파일은 그 경로, 히스토리에서 되살린 파일은 임시 사본)
  const sourcePathOf = f => window.mp4AudioSourcePath(f);

  // ---------- 2) 영상 영역 자르기 ----------
  /** 화면에 보이는 방향의 상자(0~1) → 원본 픽셀 [x,y,w,h]. 회전·좌우 반전을 거꾸로 푼다 */
  function mapCrop(box, rot, flip, vw, vh) {
    const pts = [[box.x - .5, box.y - .5], [box.x + box.w - .5, box.y + box.h - .5]].map(([dx, dy]) => {
      let sx, sy;
      switch (rot) { case 90: sx = dy; sy = -dx; break; case 180: sx = -dx; sy = -dy; break; case 270: sx = -dy; sy = dx; break; default: sx = dx; sy = dy; }
      if (flip) sx = -sx;
      return [sx + .5, sy + .5];
    });
    const x0 = clamp(Math.min(pts[0][0], pts[1][0]), 0, 1), x1 = clamp(Math.max(pts[0][0], pts[1][0]), 0, 1);
    const y0 = clamp(Math.min(pts[0][1], pts[1][1]), 0, 1), y1 = clamp(Math.max(pts[0][1], pts[1][1]), 0, 1);
    let x = Math.round(x0 * vw), y = Math.round(y0 * vh), w = Math.round((x1 - x0) * vw), h = Math.round((y1 - y0) * vh);
    w -= w % 2; h -= h % 2;
    x = clamp(x, 0, Math.max(0, vw - w)); y = clamp(y, 0, Math.max(0, vh - h));
    return [x, y, w, h];
  }
  const crop = { on: false, box: null, ratio: 0, el: null, boxEl: null, sizeEl: null };
  function displayRect() { const d = $('drop').getBoundingClientRect(), r = v.getBoundingClientRect(); return { x: r.left - d.left, y: r.top - d.top, w: r.width, h: r.height }; }
  function fitRatio(b, R, D) {
    if (!R) return b;
    const cx = b.x + b.w / 2, cy = b.y + b.h / 2;
    let w = b.w * D.w, h = w / R;
    const k = Math.min(1, 2 * Math.min(cx, 1 - cx) * D.w / w, 2 * Math.min(cy, 1 - cy) * D.h / h); w *= k; h *= k;
    return { x: cx - w / D.w / 2, y: cy - h / D.h / 2, w: w / D.w, h: h / D.h };
  }
  function resizeBox(s, handle, dx, dy, R, D) {
    const minW = Math.min(.5, 24 / D.w), minH = Math.min(.5, 24 / D.h);
    let l = s.x, t = s.y, r = s.x + s.w, b = s.y + s.h;
    if (handle === 'move') { const nx = clamp(s.x + dx, 0, 1 - s.w), ny = clamp(s.y + dy, 0, 1 - s.h); return { x: nx, y: ny, w: s.w, h: s.h }; }
    if (handle.includes('w')) l = clamp(l + dx, 0, r - minW);
    if (handle.includes('e')) r = clamp(r + dx, l + minW, 1);
    if (handle.includes('n')) t = clamp(t + dy, 0, b - minH);
    if (handle.includes('s')) b = clamp(b + dy, t + minH, 1);
    if (R) {
      let w = (r - l) * D.w, h = (b - t) * D.h;
      if (handle === 'n' || handle === 's') w = h * R; else h = w / R;
      const ax = handle.includes('w') ? r : handle.includes('e') ? l : (l + r) / 2;
      const ay = handle.includes('n') ? b : handle.includes('s') ? t : (t + b) / 2;
      const availW = (handle.includes('w') ? ax : handle.includes('e') ? 1 - ax : 2 * Math.min(ax, 1 - ax)) * D.w;
      const availH = (handle.includes('n') ? ay : handle.includes('s') ? 1 - ay : 2 * Math.min(ay, 1 - ay)) * D.h;
      const k = Math.min(1, availW / w, availH / h); w *= k; h *= k;
      const nw = w / D.w, nh = h / D.h;
      l = handle.includes('w') ? ax - nw : handle.includes('e') ? ax : ax - nw / 2;
      t = handle.includes('n') ? ay - nh : handle.includes('s') ? ay : ay - nh / 2;
      r = l + nw; b = t + nh;
    }
    return { x: l, y: t, w: r - l, h: b - t };
  }
  function layoutCrop() {
    if (!crop.on) return;
    const D = displayRect();
    Object.assign(crop.el.style, { left: D.x + 'px', top: D.y + 'px', width: D.w + 'px', height: D.h + 'px' });
    const b = crop.box;
    Object.assign(crop.boxEl.style, { left: b.x * D.w + 'px', top: b.y * D.h + 'px', width: b.w * D.w + 'px', height: b.h * D.h + 'px' });
    const px = mapCrop(b, rotation, flipped, v.videoWidth, v.videoHeight);
    const rotated = rotation % 180 !== 0;
    crop.sizeEl.textContent = (rotated ? px[3] : px[2]) + ' × ' + (rotated ? px[2] : px[3]);
    crop.sizeEl.style.top = b.y * D.h < 28 ? '4px' : '-24px';
  }
  function syncCropButtons() {
    const sc = activeScene >= 0 ? scenes[activeScene] : null, lock = busy || allPreview || !file;
    $('csCropStart').disabled = lock || crop.on; $('csCropRatio').disabled = lock;
    $('csCropApply').disabled = !crop.on || busy; $('csCropCancel').disabled = !crop.on || busy;
    $('csCropReset').disabled = lock || crop.on || !(sc && sc.cropOrigin);
  }
  function startCrop() {
    if (crop.on || busy || allPreview || !file || !v.videoWidth) return;
    if (!ff.ok) { say('영역 자르기에는 FFmpeg가 필요합니다. GIF 설정의 FFmpeg 설치를 누르세요.'); return; }
    v.pause();
    crop.on = true; crop.ratio = ratioOf($('csCropRatio').value);
    crop.el = el('div', { id: 'csCrop' }); crop.boxEl = el('div', { className: 'cs-crop-box' }); crop.sizeEl = el('div', { className: 'cs-crop-size' });
    crop.boxEl.append(crop.sizeEl); for (const h of ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w']) { const d = el('div', { className: 'cs-h' }); d.dataset.h = h; crop.boxEl.append(d); }
    crop.el.append(crop.boxEl); $('drop').append(crop.el);
    crop.box = fitRatio({ x: .1, y: .1, w: .8, h: .8 }, crop.ratio, displayRect());
    crop.el.addEventListener('pointerdown', cropPointer);
    layoutCrop(); syncCropButtons(); say('자를 영역을 정한 뒤 적용을 누르세요.');
  }
  function endCrop() { if (!crop.on) return; crop.on = false; crop.el.remove(); crop.el = null; syncCropButtons(); }
  function ratioOf(vv) { return vv === '16:9' ? 16 / 9 : vv === '1:1' ? 1 : 0; }
  function cropPointer(e) {
    if (busy) return;
    e.preventDefault();
    const D = displayRect(), o = crop.el.getBoundingClientRect();
    let handle = e.target.dataset && e.target.dataset.h ? e.target.dataset.h : e.target === crop.el ? 'new' : 'move';
    let start = { ...crop.box };
    if (handle === 'new') { const px = clamp((e.clientX - o.left) / D.w, 0, 1), py = clamp((e.clientY - o.top) / D.h, 0, 1); start = { x: px, y: py, w: 0, h: 0 }; handle = 'se'; }
    const x0 = e.clientX, y0 = e.clientY;
    const move = ev => { crop.box = resizeBox(start, handle, (ev.clientX - x0) / D.w, (ev.clientY - y0) / D.h, crop.ratio, D); layoutCrop(); };
    const up = () => { removeEventListener('pointermove', move); removeEventListener('pointerup', up); removeEventListener('pointercancel', up); };
    addEventListener('pointermove', move); addEventListener('pointerup', up); addEventListener('pointercancel', up);
  }
  function lockAll(on) { busy = on; renderScenes(); syncCropButtons(); syncCutButtons(); if (!on) { $('convert').disabled = !file; $('convertAll').disabled = !scenes.length; } else { $('convert').disabled = true; $('convertAll').disabled = true; } }
  function swapSceneFile(sc, f) {
    saveSceneEdits();
    const settings = sc.settings; sc.file = f; sc.thumb = null;
    sceneSwitching = true; pendingRestore = settings || null;
    try { load(f); } finally { sceneSwitching = false; }
    renderScenes();
  }
  async function applyCrop() {
    if (!crop.on || busy || activeScene < 0) return false;
    const sc = scenes[activeScene], px = mapCrop(crop.box, rotation, flipped, v.videoWidth, v.videoHeight);
    if (px[2] >= v.videoWidth - 1 && px[3] >= v.videoHeight - 1) { say('영역이 영상 전체와 같습니다.'); return false; }
    if (px[2] < 16 || px[3] < 16) { say('자르기 영역이 너무 작습니다.'); return false; }
    const source = sc.file;
    endCrop(); lockAll(true); say('영역 자르는 중 0%');
    const off = cs.on('cropProgress', m => say('영역 자르는 중 ' + Math.round((m.p || 0) * 100) + '%'));
    let ok = false;
    try {
      const path = await sourcePathOf(source);
      const r = await cs.cropVideo({ sourcePath: path, crop: px, id: 'crop' });
      const blob = await (await fetch(r.url)).blob();
      const f = new File([blob], r.name, { type: 'video/mp4', lastModified: Date.now() });
      cs.registerPath(f, r.path);
      busy = false;
      if (!sc.cropOrigin) sc.cropOrigin = source;
      swapSceneFile(sc, f);
      say('영역을 잘랐습니다: ' + r.width + ' × ' + r.height); ok = true;
    } catch (e) { say(e.cancelled ? '영역 자르기를 취소했습니다.' : e.message); }
    finally { off(); lockAll(false); }
    return ok;
  }
  function resetCrop() {
    if (busy || allPreview || activeScene < 0) return;
    const sc = scenes[activeScene]; if (!sc.cropOrigin) return;
    const f = sc.cropOrigin; delete sc.cropOrigin;
    swapSceneFile(sc, f); syncCropButtons(); say('자르기를 해제했습니다.');
  }
  const videoTools = document.querySelector('#panelVideo .edit-tools');
  if (videoTools) {
    const ratio = el('select', { id: 'csCropRatio', style: 'width:auto;max-width:120px', title: '자르기 비율' },
      el('option', { value: 'free', textContent: '자유 비율' }), el('option', { value: '16:9', textContent: '16:9' }), el('option', { value: '1:1', textContent: '1:1' }));
    ratio.setAttribute('aria-label', '자르기 비율');
    const row = el('div', { className: 'controls', id: 'csCropRow' },
      el('button', { id: 'csCropStart', type: 'button', textContent: '⛶ 영역 자르기' }), ratio,
      el('button', { id: 'csCropApply', type: 'button', className: 'primary', textContent: '적용', disabled: true }),
      el('button', { id: 'csCropCancel', type: 'button', textContent: '취소', disabled: true }),
      el('button', { id: 'csCropReset', type: 'button', textContent: '자르기 해제', disabled: true }),
      info('선택한 씬의 화면 일부만 남김. 원본 파일은 그대로이고 자르기 해제로 복구'));
    videoTools.querySelector('.controls').after(row);
    $('csCropStart').onclick = startCrop; $('csCropApply').onclick = applyCrop; $('csCropCancel').onclick = () => { endCrop(); say('영역 자르기를 취소했습니다.'); }; $('csCropReset').onclick = resetCrop;
    ratio.onchange = () => { if (crop.on) { crop.ratio = ratioOf(ratio.value); crop.box = fitRatio(crop.box, crop.ratio, displayRect()); layoutCrop(); } };
    addEventListener('resize', layoutCrop);
    for (const id of ['rotate', 'flip', 'resetEdit']) $(id).addEventListener('click', () => { if (crop.on) setTimeout(layoutCrop, 0); });
    document.addEventListener('keydown', e => { if (crop.on && e.key === 'Escape') { endCrop(); say('영역 자르기를 취소했습니다.'); } });
  }

  // ---------- 3) 타임라인 중간 구간 삭제 ----------
  const cut = { a: null, b: null };
  const band = el('div', { className: 'cs-cut-band' });
  const ranges = document.querySelector('.timeline-ranges'); if (ranges) ranges.append(band);
  function syncCutButtons() {
    if (!$('csCutA')) return;
    const lock = busy || allPreview || !file || activeScene < 0;
    $('csCutA').disabled = lock; $('csCutB').disabled = lock;
    const ready = cut.a != null && cut.b != null && Math.abs(cut.b - cut.a) >= .05;
    $('csCutApply').disabled = lock || !ready; $('csCutClear').disabled = lock || (cut.a == null && cut.b == null);
    const lo = Math.min(cut.a ?? cut.b ?? 0, cut.b ?? cut.a ?? 0), hi = Math.max(cut.a ?? cut.b ?? 0, cut.b ?? cut.a ?? 0);
    $('csCutInfo').textContent = cut.a == null && cut.b == null ? '' : ready ? '삭제 구간 ' + sec(lo) + ' ~ ' + sec(hi) : '삭제 시작 ' + sec(cut.a ?? cut.b);
    if (ready && v.duration) { band.style.display = 'block'; band.style.left = lo / v.duration * 100 + '%'; band.style.width = (hi - lo) / v.duration * 100 + '%'; } else band.style.display = 'none';
  }
  function clearCut() { cut.a = cut.b = null; syncCutButtons(); }
  /** 선택 구간 안의 a~b를 지운다. 가운데면 씬을 앞·뒤 둘로 나누고, 끝에 붙어 있으면 구간만 줄인다 */
  function applyCut() {
    if (busy || allPreview || activeScene < 0 || !scenes[activeScene] || !file || cut.a == null || cut.b == null) return false;
    const index = activeScene, sc = scenes[index];
    const duration = Number.isFinite(v.duration) && v.duration > 0 ? v.duration : sc.duration;
    if (!Number.isFinite(duration) || duration <= 0) { sceneMessage('영상 길이를 확인한 뒤 다시 시도해 주세요.'); return false; }
    saveSceneEdits();
    const settings = sc.settings || defaultSceneSettings();
    const start = Math.max(0, Number(settings.start) || 0), endValue = Number(settings.end), end = endValue > start ? Math.min(duration, endValue) : duration;
    const a = clamp(Math.min(cut.a, cut.b), start, end), b = clamp(Math.max(cut.a, cut.b), start, end);
    if (b - a < .05) { sceneMessage('삭제 구간이 선택 구간 밖에 있거나 너무 짧습니다.'); return false; }
    const head = a - start >= .05, tail = end - b >= .05;
    if (!head && !tail) { sceneMessage('선택 구간 전체는 삭제할 수 없습니다. 씬 삭제를 쓰세요.'); return false; }
    const fix = n => Number(n.toFixed(3));
    if (head && tail) {
      const before = JSON.parse(JSON.stringify(settings)), after = JSON.parse(JSON.stringify(settings));
      before.start = start; before.end = fix(a); after.start = fix(b); after.end = fix(end);
      const base = sc.title || '씬 ' + (index + 1);
      sc.title = base + ' (앞)'; sc.settings = before;
      const next = { file: sc.file, title: base + ' (뒤)', settings: after, thumb: sc.thumb, duration };
      if (sc.cropOrigin) next.cropOrigin = sc.cropOrigin;
      scenes.splice(index + 1, 0, next);
      $('start').value = String(before.start); $('end').value = String(before.end);
      sceneMessage(sec(a) + ' ~ ' + sec(b) + ' 구간을 삭제했습니다. 씬이 앞·뒤 두 개로 나뉘었습니다.');
    } else if (head) {
      settings.end = fix(a); sc.settings = settings; $('end').value = String(settings.end);
      sceneMessage(sec(a) + ' 뒤를 삭제했습니다.');
    } else {
      settings.start = fix(b); sc.settings = settings; $('start').value = String(settings.start);
      sceneMessage(sec(b) + ' 앞을 삭제했습니다.');
    }
    $('start').dispatchEvent(new Event('input')); // 원본의 구간 표시 갱신
    if (v.currentTime < +$('start').value || v.currentTime > +$('end').value) v.currentTime = +$('start').value;
    clearCut(); renderScenes();
    return true;
  }
  const timeline = document.querySelector('.timeline');
  if (timeline) {
    const row = el('div', { className: 'controls', id: 'csCutRow', style: 'margin-top:10px' },
      el('button', { id: 'csCutA', type: 'button', textContent: '삭제 시작 지정', disabled: true }),
      el('button', { id: 'csCutB', type: 'button', textContent: '삭제 끝 지정', disabled: true }),
      el('button', { id: 'csCutApply', type: 'button', textContent: '✂ 구간 삭제', disabled: true }),
      el('button', { id: 'csCutClear', type: 'button', textContent: '지정 해제', disabled: true }),
      info('재생 위치로 시작과 끝을 지정하면 그 사이를 삭제. 가운데를 삭제하면 씬이 앞·뒤 두 개로 나뉨'),
      el('span', { className: 'small', id: 'csCutInfo', role: 'status' }));
    timeline.append(row);
    $('csCutA').onclick = () => { cut.a = Number(v.currentTime.toFixed(3)); syncCutButtons(); };
    $('csCutB').onclick = () => { cut.b = Number(v.currentTime.toFixed(3)); syncCutButtons(); };
    $('csCutApply').onclick = applyCut; $('csCutClear').onclick = clearCut;
  }
  // 영상이 바뀌면(다른 씬·새 파일) 지정한 것을 지운다. 버튼 상태는 원본이 씬 목록을 다시 그릴 때 같이 맞춘다
  v.addEventListener('loadedmetadata', () => { clearCut(); endCrop(); syncCropButtons(); });
  v.addEventListener('emptied', () => { clearCut(); endCrop(); });
  const origRender = window.renderScenes;
  window.renderScenes = function () { const r = origRender.apply(this, arguments); try { syncCropButtons(); syncCutButtons(); } catch (e) { } return r; };

  // ---------- 4) FFmpeg 2-pass GIF (선택 씬) ----------
  let gifJob = '';
  $('cancel').addEventListener('click', () => { if (gifJob) cs.cancelJob(gifJob); });
  const toPng = c => new Promise((res, rej) => c.toBlob(b => b ? res(b) : rej(new Error('프레임을 만들지 못했습니다.')), 'image/png'));
  const DITHER = { ordered: 'sierra2_4a', floyd: 'floyd_steinberg', none: 'none' };
  async function runFfmpegGif() {
    if (!file || busy) return null;
    const start = +$('start').value, end = +$('end').value, fps = +$('fps').value, max = +$('maxframes').value, w = +$('width').value;
    if (!Number.isFinite(start) || !Number.isFinite(end) || start < 0 || end <= start || end > v.duration + .02) { say('시작/끝 시간을 확인하세요.'); return null; }
    if (!Number.isInteger(fps) || fps < 1 || fps > 60) { say('FPS는 1~60 사이 정수여야 합니다.'); return null; }
    const speed = +$('speed').value, n = Math.ceil((end - start) / speed * fps);
    if (n > max) { say(`선택 구간은 약 ${n}프레임입니다. 최대 ${max}프레임 이하로 구간을 줄이거나 제한을 늘리세요.`); return null; }
    const rotated = rotation % 180 !== 0;
    const h = Math.max(2, Math.round(w * (rotated ? v.videoWidth / v.videoHeight : v.videoHeight / v.videoWidth)));
    const rw = rotated ? h : w, rh = rotated ? w : h;
    const editRotation = rotation, editFlip = flipped, outputFilter = editFilter(), textConfig = getAllTextConfigs();
    if (textConfig.some(t => t.text && (!Number.isFinite(t.start) || !Number.isFinite(t.end) || t.start < 0 || t.end < t.start || t.end > v.duration + .02))) { say('텍스트 표시 시작·종료 시간을 확인하세요.'); return null; }
    const hasText = textConfig.some(t => t.text);
    const plain = editRotation === 0 && !editFlip && !hasText && ['brightness', 'contrast', 'saturation'].every(id => +$(id).value === 100);
    if (!$('saveOriginal').checked) {
      if (!confirm('⚠️ 편집 영상을 저장하지 않으면 히스토리에서 바로 다시 편집할 수 없습니다.\n\n나중에 원본 파일을 직접 다시 선택하면 편집 설정을 복원할 수 있습니다.\n\n편집 영상 없이 변환을 계속할까요?')) return null;
    }
    const lockIds = ['rotate', 'flip', 'resetEdit', 'speed', 'openBtn', 'file', 'start', 'end', 'rangeStart', 'rangeEnd', ...adjustments, ...textIds, 'layerSelect', 'addLayer', 'deleteLayer'];
    startOutputJob('선택 씬 GIF'); busy = true; cancelled = false; v.pause();
    $('convert').disabled = true; $('convertAll').disabled = true; lockIds.forEach(id => $(id).disabled = true);
    openConvertDialog();
    const jobId = gifJob = 'gif-' + Date.now(); let framesId = null, result = null;
    const base = plain ? 0 : 55; // 프레임을 그려 넘기는 방식은 앞 55%가 프레임 준비
    const off = cs.on('gifProgress', m => { if (m.id !== jobId) return; $('progress').style.width = Math.round(base + (100 - base) * (m.p || 0)) + '%'; $('status').textContent = m.label; });
    try {
      const name = outputFilename('gif', file.name.replace(/\.[^.]+$/, ''), 'gif');
      const args = { id: jobId, width: w, fps, loop: $('loop').checked, dither: DITHER[$('gifDither').value] || 'sierra2_4a', targetMb: +prefs.preset || 0, outputName: name };
      if (plain) {
        $('status').textContent = '원본 영상 확인 중...';
        args.sourcePath = await sourcePathOf(file); args.start = start; args.end = end; args.speed = speed;
      } else {
        // 회전·반전·색 보정·글자가 있으면 화면과 똑같이 그린 프레임을 넘긴다
        const c = document.createElement('canvas'); c.width = w; c.height = h; const ctx = c.getContext('2d');
        const drawEdited = () => { ctx.save(); ctx.clearRect(0, 0, w, h); ctx.translate(w / 2, h / 2); ctx.rotate(editRotation * Math.PI / 180); ctx.scale(editFlip ? -1 : 1, 1); ctx.filter = outputFilter; ctx.drawImage(v, -rw / 2, -rh / 2, rw, rh); ctx.restore(); drawOverlay(ctx, w, h, v.currentTime, textConfig); };
        framesId = (await cs.beginFrames()).id;
        for (let i = 0; i < n; i++) {
          if (cancelled) throw new Error('변환이 취소되었습니다.');
          await seekTo(Math.min(end - .0001, start + i * speed / fps)); drawEdited();
          await cs.putFrame(framesId, i, await toPng(c));
          $('progress').style.width = Math.round((i + 1) / n * base) + '%'; $('status').textContent = `프레임 준비 ${i + 1}/${n}`;
        }
        args.framesId = framesId; args.speed = 1;
      }
      if (cancelled) throw new Error('변환이 취소되었습니다.');
      const r = await cs.exportGifFfmpeg(args); framesId = null;
      const blob = await (await fetch(r.url)).blob(), link = URL.createObjectURL(blob);
      const outH = Math.max(2, Math.round(r.width * h / w));
      const project = captureProject(start, end), originalBlob = $('saveOriginal').checked ? file : null;
      const record = { id: Date.now(), name: r.name || name, project, sourceName: file.name, sourceSize: file.size, sourceLastModified: file.lastModified, originalSaved: !!originalBlob, size: blob.size, date: new Date().toLocaleString('ko-KR'), fps: r.fps, width: r.width, height: outH, frames: Math.ceil((end - start) / speed * r.fps), speed, rotation: editRotation, flipped: editFlip, filter: outputFilter, text: hasText ? '여러 텍스트' : '' };
      history.unshift({ ...record, originalBlob, link }); renderHistory();
      try { await dbWrite({ ...record, blob, originalBlob }); }
      catch (storageError) {
        if (originalBlob) { try { history[0].originalBlob = null; history[0].originalSaved = false; await dbWrite({ ...record, originalSaved: false, blob }); say('편집 영상이 너무 커서 히스토리에는 GIF와 편집 설정만 저장했습니다.'); } catch (e2) { say('히스토리 저장에 실패했습니다: ' + e2.message); } }
        else say('GIF는 저장했지만 히스토리 영구 저장에 실패했습니다: ' + storageError.message);
      }
      recordOutputJob('선택 씬 GIF', blob, record.name);
      lastOutput = r.output; result = r;
      $('progress').style.width = '100%'; $('status').textContent = '완료! GIF 파일을 저장했습니다.';
      const mb = (blob.size / 1048576).toFixed(2);
      say(`완료: ${mb} MB · ${r.width}px · ${r.fps}fps · ${r.seconds}초` + (r.tries > 1 ? ` · 용량 맞춤 ${r.tries - 1}회` : '') + (r.overTarget ? ' · 목표 용량 초과' : ''));
    } catch (e) { const msg = e.cancelled ? '변환이 취소되었습니다.' : e.message; $('status').textContent = msg; say(msg); }
    finally {
      off(); gifJob = '';
      if (framesId) cs.endFrames(framesId).catch(() => { });
      busy = false; $('convert').disabled = false; $('convertAll').disabled = scenes.length === 0; lockIds.forEach(id => $(id).disabled = false);
      finishConvertDialog(); refreshLayerSelect();
    }
    return result;
  }
  // 선택 씬 GIF 버튼: FFmpeg를 쓸 수 있으면 원본 변환 대신 이쪽으로 보낸다(원본 인코더는 FFmpeg가 없을 때·직접 고를 때 그대로 쓴다)
  document.addEventListener('click', e => {
    const b = e.target instanceof Element ? e.target.closest('#convert') : null;
    if (!b || b.disabled || !useFfmpeg()) return;
    e.stopImmediatePropagation(); e.preventDefault(); runFfmpegGif();
  }, true);

  // ---------- 첫 MP4 내보내기 준비 ----------
  // 창을 새로 켠 뒤 H.264 인코더를 처음 쓰면 데이터가 약 3초 늦게 나와서, 그보다 짧은 영상은 원본 내보내기가 '녹화된 영상 데이터가 없습니다'로 실패한다.
  // 첫 MP4 단추에서만 작은 그림을 먼저 녹화해 데이터가 실제로 나온 뒤(최대 8초) 원래 내보내기를 이어서 부른다
  let mp4Ready = false; // 창마다 한 번만 준비한다
  async function warmMp4() {
    const mime = mp4Mime(); if (!mime) return 0;
    const c = document.createElement('canvas'); c.width = 320; c.height = 180; const g = c.getContext('2d'); let n = 0, total = 0, draw = 0, limit = 0, stream = null, r = null;
    const paint = () => { g.fillStyle = n++ % 2 ? '#222' : '#ddd'; g.fillRect(0, 0, 320, 180); };
    const t0 = performance.now(); paint();
    try {
      stream = c.captureStream(30); r = new MediaRecorder(stream, { mimeType: mime, videoBitsPerSecond: 1000000 });
      await new Promise(done => {
        limit = setTimeout(done, 8000); r.onerror = () => done();
        r.ondataavailable = e => { total += e.data.size; if (total > 500) done(); }; // 처음 나오는 36바이트는 파일 머리뿐이라 그다음 조각까지 본다
        r.start(100); draw = setInterval(paint, 33);
      });
    } catch (e) { /* 준비만 못 한 것이라 원래 내보내기가 결과를 알린다 */ }
    finally { clearInterval(draw); clearTimeout(limit); if (r && r.state !== 'inactive') try { r.stop(); } catch (e) { } if (stream) stream.getTracks().forEach(t => t.stop()); }
    return Math.round(performance.now() - t0);
  }
  document.addEventListener('click', async e => {
    const b = e.target instanceof Element ? e.target.closest('#exportMp4,#exportAllMp4') : null;
    if (!b || b.disabled || mp4Ready || busy || allPreview || !file || !mp4Mime()) return;
    e.stopImmediatePropagation(); e.preventDefault(); mp4Ready = true;
    const ids = ['exportMp4', 'exportAllMp4', 'exportWebm', 'exportAllWebm', 'convert', 'convertAll'], was = ids.map(id => $(id).disabled);
    busy = true; ids.forEach(id => $(id).disabled = true); say('MP4 인코더를 준비하는 중입니다. 처음 한 번만 몇 초 걸립니다.');
    try { lastWarm = await warmMp4(); }
    finally { busy = false; ids.forEach((id, i) => $(id).disabled = was[i]); }
    b.onclick(); // 원본 내보내기(단추를 다시 누르면 이 처리로 돌아오므로 바로 부른다)
  }, true);
  let lastWarm = -1;

  // ---------- 시험·창 사이 연결용 ----------
  window.capStudioExt = {
    reportWork, ffChanged, view: () => view,
    mapCrop, resizeBox, fitRatio, refreshFf, runFfmpegGif, loadFromProgram,
    startCrop, endCrop, applyCrop, resetCrop, setCropBox: b => { crop.box = b; layoutCrop(); }, cropState: () => ({ on: crop.on, box: crop.box, ratio: crop.ratio }),
    setCut: (a, b) => { cut.a = a; cut.b = b; syncCutButtons(); }, applyCut, clearCut,
    state: () => ({ ffOk: ff.ok, ffWhere: ff.where, engine: prefs.engine, preset: prefs.preset, useFfmpeg: useFfmpeg(), lastOutput, busy, mp4Warm: lastWarm }),
  };

  refreshFf().then(() => { syncCropButtons(); syncCutButtons(); });
  addEventListener('focus', () => { if (!ff.installing && !busy) refreshFf(); });
  // 트레이·실행 창에서 바로 연 첫 화면(editor.html#settings). 첫 그리기 가림이 풀리기 전이라 편집 화면이 먼저 보이지 않는다
  if (PAGES[location.hash.slice(1)]) showView(location.hash.slice(1)); else cs.viewChanged(view);
})();
