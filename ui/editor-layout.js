// CapStudio 영상·GIF 편집기 배치(2026-12-20 Head 항목 453, 2026-12-21 항목 471 표준 경량 영상 편집기 재정렬).
// 원본 editor.html의 요소는 지우지 않고 자리만 옮기거나 숨긴다(이벤트·id 그대로 → 원본 기능·window.gifStudioDesktop 16개 메서드 무회귀).
//  머리 1줄(파일 정보 · 불러오기 · 내보내기) | 미리보기(남은 높이 전부, 왼쪽 아래 3초 알림) | 재생 바(타임코드 | 재생 묶음 | 전체 씬·음소거)
//  | 타임라인 도크(동작 1줄 · 중간 삭제 서랍 · 눈금자 + 썸네일 위 트림 손잡이)   ·   오른쪽 인스펙터: 편집 · 텍스트 · 씬 · 내보내기
// 모양은 editor-cui.css(CUI 다크). 긴 설명 글은 ⓘ 말풍선으로 옮긴다.
(function () {
  'use strict';
  const $ = id => document.getElementById(id);
  addEventListener('error', e => { if (/editor-layout\.js/.test(e.filename || '')) window.__csLayoutError = e.message + ' @' + e.lineno; });
  const v = $('video');
  if (!v || !document.querySelector('.app')) return;
  const el = (tag, props, ...kids) => { const n = document.createElement(tag); if (props) for (const k in props) { if (k === 'class') n.className = props[k]; else if (k === 'text') n.textContent = props[k]; else if (k === 'html') n.innerHTML = props[k]; else n.setAttribute(k, props[k]); } n.append(...kids); return n; };
  const SVG = d => `<svg class="cs-ic" viewBox="0 0 24 24" aria-hidden="true">${d}</svg>`;
  const ICON = {
    editor: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M10 9.5v5l4-2.5z"/>',
    projects: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
    history: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>',
    about: '<path d="M4 7h10M18 7h2M4 17h4M12 17h8"/><circle cx="16" cy="7" r="2"/><circle cx="10" cy="17" r="2"/>',
    launcher: '<path d="M4 8a2 2 0 0 1 2-2h2l1.5-2h5L16 6h2a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/><circle cx="12" cy="12.5" r="3.5"/>',
    csMux: '<path d="M4 14v-2a8 8 0 0 1 16 0v2"/><rect x="3" y="14" width="4" height="6" rx="1.5"/><rect x="17" y="14" width="4" height="6" rx="1.5"/>',
    csSettings: '<circle cx="12" cy="12" r="3"/><path d="M12 2.8v2.4M12 18.8v2.4M4.2 7.5l2.1 1.2M17.7 15.3l2.1 1.2M4.2 16.5l2.1-1.2M17.7 8.7l2.1-1.2"/>',
    film: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M7 4v16M17 4v16M3 9h4M3 15h4M17 9h4M17 15h4"/>',
  };

  // ---------- 글꼴·바탕 ----------
  document.body.classList.add('cs-shell');
  // 글꼴은 editor-cui.css가 앱에 실린 fonts/pretendard.css를 불러온다

  // ---------- 색 이모지 지우기(원본 글이 나중에 다시 써도 지운다) ----------
  const EMOJI = /[\u{1F300}-\u{1FAFF}\u{2600}-\u{27BF}\u{2B50}\u{2B55}\u{23E9}-\u{23FA}\u{231A}\u{231B}\u{2328}\u{23CF}\u{FE0F}\u{200D}]\s?/gu;
  const LABEL_SEL = 'button,label,summary,h2,h3,option,.nav,.quick-export-label,.logo,#empty,#exportSafetyNotice,.cs-ph,b,strong';
  const SKIP_SEL = '.scene-name-tag,.history-detail,#projectList .history-item b,#csCrop,#layerSelect'; // 쓰는 사람이 쓴 글은 그대로
  function cleanNode(t) {
    const p = t.parentElement; if (!p || !p.closest(LABEL_SEL) || p.closest(SKIP_SEL)) return;
    const s = t.nodeValue, n = s.replace(EMOJI, '');
    if (n !== s) t.nodeValue = /^\s/.test(s) && n.trim() ? ' ' + n.trimStart() : n.trimStart();
  }
  function cleanTree(root) { const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT); for (let t; (t = w.nextNode());) cleanNode(t); }

  // ---------- ⓘ 말풍선(편집기 전용, capstudio-ext의 .cs-i와 같은 모양) ----------
  const tip = el('div', { class: 'cs-tip', role: 'tooltip', id: 'csLayoutTip' }); document.body.append(tip);
  let tipTimer = 0, tipAt = null, lastShown = 0;
  function info(text) {
    const i = el('span', { class: 'cs-i', tabindex: '0', role: 'img', 'aria-label': text, text: 'i' }); i.dataset.tip = text;
    // label·summary 안에 있어도 누르면 체크박스가 바뀌거나 칸이 접히지 않게 하고 말풍선만 연다
    i.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); showTip(i); });
    return i;
  }
  function showTip(i) {
    if (tipAt === i) return; hideTip(); tipAt = i;
    tipTimer = setTimeout(() => {
      tip.textContent = i.dataset.tip; tip.style.left = '0px'; tip.style.top = '0px';
      const r = i.getBoundingClientRect(), w = tip.offsetWidth, h = tip.offsetHeight;
      tip.style.left = Math.min(Math.max(8, r.left + r.width / 2 - w / 2), innerWidth - w - 8) + 'px';
      tip.style.top = (r.bottom + 8 + h < innerHeight - 8 ? r.bottom + 8 : Math.max(8, r.top - 8 - h)) + 'px';
      tip.classList.add('on');
    }, Date.now() - lastShown < 400 ? 0 : 480);
  }
  function hideTip() { clearTimeout(tipTimer); if (tip.classList.contains('on')) lastShown = Date.now(); tip.classList.remove('on'); tipAt = null; }
  document.addEventListener('pointerover', e => { if (e.pointerType === 'touch') return; const i = e.target.closest && e.target.closest('.cs-i[data-tip]'); if (i && !i.closest('#csGifBox,#csCropRow,#csCutRow')) showTip(i); else if (tipAt) hideTip(); });
  document.addEventListener('focusin', e => { const i = e.target.closest && e.target.closest('.cs-i[data-tip]'); if (i && i.matches(':focus-visible') && !i.closest('#csGifBox,#csCropRow,#csCutRow')) showTip(i); });
  document.addEventListener('focusout', hideTip);
  document.addEventListener('pointerdown', hideTip, true);
  document.addEventListener('scroll', hideTip, true);
  document.addEventListener('keydown', e => { if (e.key === 'Escape') hideTip(); });

  // ---------- 옆 메뉴 ----------
  const side = document.querySelector('.side');
  const logo = document.querySelector('.logo'); if (logo) logo.textContent = 'CapStudio';
  const NAV_NAME = { editor: '영상 편집', projects: '프로젝트', history: '히스토리', about: '편집기 설정', csMux: '오디오 합성', csSettings: '앱 설정' };
  const EXT_NAME = [[/캡처/, '캡처·녹화', 'launcher']]; // 이 창의 화면이 아니라 실행 창을 여는 단추
  let firstExt = null;
  side.querySelectorAll('.nav').forEach(b => {
    let name, icon;
    if (b.dataset.tab) { name = NAV_NAME[b.dataset.tab] || b.textContent.trim(); icon = ICON[b.dataset.tab] || ICON.editor; }
    else { const m = EXT_NAME.find(([re]) => re.test(b.textContent)); if (!m) return; name = m[1]; icon = ICON[m[2]]; if (!firstExt) firstExt = b; }
    b.innerHTML = SVG(icon) + `<span class="cs-nl">${name}</span>`; b.title = name; b.setAttribute('aria-label', name);
  });
  if (firstExt) firstExt.before(el('div', { class: 'cs-side-sep', role: 'separator' }));
  const aboutH = document.querySelector('#about>h2'); if (aboutH) aboutH.textContent = '편집기 설정';

  // 영상 편집이 아닌 칸에서는 인스펙터를 접고 가운데를 넓게 쓴다
  function syncTab() { const a = side.querySelector('.nav.active[data-tab]'); document.body.classList.toggle('cs-tab-other', !!a && a.dataset.tab !== 'editor'); if (!a || a.dataset.tab === 'editor') requestAnimationFrame(fit); }
  side.querySelectorAll('.nav[data-tab]').forEach(b => b.addEventListener('click', () => setTimeout(syncTab, 0)));

  // ---------- 머리 1줄: 파일 정보 | 영상 불러오기 · 내보내기 ----------
  const ed = $('editor');
  const head = ed.querySelector(':scope>.top');
  const headLeft = head.querySelector(':scope>div');
  const openBtn = $('openBtn');
  openBtn.classList.remove('primary'); openBtn.textContent = '영상 불러오기';
  headLeft.append($('fileInfo'));
  const goExport = el('button', { type: 'button', id: 'csGoExport', text: '내보내기' });
  head.append(goExport);

  // ---------- 빈 화면 ----------
  const empty = $('empty');
  empty.innerHTML = SVG(ICON.film) + '<strong>영상을 불러와 시작</strong><span>파일을 여기로 끌어다 놓기</span>';
  const emptyOpen = el('button', { type: 'button', class: 'primary', id: 'csEmptyOpen', text: '영상 불러오기' });
  emptyOpen.addEventListener('click', () => openBtn.click());
  empty.append(emptyOpen);

  // ---------- 알림(#message): 미리보기 왼쪽 아래 3초 토스트(항목 471). 머리 줄·타임라인을 가리지 않는다 ----------
  const stage = $('drop');
  const msg = $('message'); msg.classList.add('cs-toast'); msg.dataset.open = 'false'; stage.append(msg);
  let toastT = 0;
  const toast = () => { const on = !!msg.textContent.trim(); clearTimeout(toastT); msg.dataset.open = String(on); if (on) toastT = setTimeout(() => { msg.dataset.open = 'false'; }, 3000); };
  new MutationObserver(toast).observe(msg, { childList: true, characterData: true, subtree: true });
  toast();

  // ---------- 공통: 시간·잠금 ----------
  const dur = () => (Number.isFinite(v.duration) && v.duration > 0 ? v.duration : 0);
  const clamp01 = x => Math.min(1, Math.max(0, x));
  const pct = t => { const D = dur(); return D ? clamp01(t / D) * 100 : 0; };
  // 화면의 모든 시간 표기: 분:초.백분의 일초(예 00:09.12)
  const fmtExact = t => { const c = Math.round(Math.max(0, t) * 100), m = Math.floor(c / 6000), s = (c - m * 6000) / 100; return String(m).padStart(2, '0') + ':' + s.toFixed(2).padStart(5, '0'); };
  // 원본 스크립트의 전역 let(busy·allPreview·scenes)은 이름으로 읽는다(없으면 false)
  const exporting = () => { try { return typeof busy !== 'undefined' && !!busy; } catch (e) { return false; } };
  const previewingAll = () => { try { return typeof allPreview !== 'undefined' && !!allPreview; } catch (e) { return false; } };
  const seekEl = $('seek');
  // 영상이 없거나, 변환 중이거나, 전체 씬 미리보기 중이면 타임라인 조작을 받지 않는다(원본 단추가 꺼지는 조건과 같음)
  const locked = () => !dur() || seekEl.disabled || exporting() || previewingAll();
  const sIn = $('start'), eIn = $('end');
  const bounds = () => { const D = dur(), s = Math.max(0, +sIn.value || 0), e = Math.min(D, +eIn.value || D); return { s, e: Math.max(s, e) }; };

  // ---------- 재생 바(항목 471): 왼쪽 타임코드 | 가운데 구간 시작 · 0.1초 · 재생 · 0.1초 · 구간 끝 | 오른쪽 전체 씬 미리보기 · 음소거 ----------
  const transport = ed.querySelector(':scope>.controls');
  const ICO = {
    jumpS: '<path d="M6 6v12"/><path d="M18 6l-9 6 9 6z" fill="currentColor" stroke="none"/>',
    jumpE: '<path d="M18 6v12"/><path d="M6 6l9 6-9 6z" fill="currentColor" stroke="none"/>',
    undo: '<path d="M9 14L4 9l5-5"/><path d="M4 9h11a5 5 0 0 1 0 10h-3"/>',
    redo: '<path d="M15 14l5-5-5-5"/><path d="M20 9H9a5 5 0 0 0 0 10h3"/>',
    vol: '<path d="M11 5L6 9H3v6h3l5 4z"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/><path d="M18.5 6a8.5 8.5 0 0 1 0 12"/>',
    mute: '<path d="M11 5L6 9H3v6h3l5 4z"/><path d="M16 9l5 6M21 9l-5 6"/>',
  };
  const iconBtn = (b, d, name) => { b.innerHTML = SVG(d); b.title = name; b.setAttribute('aria-label', name.replace(/ \(.*$/, '')); b.classList.add('cs-ghost', 'cs-icbtn'); return b; };
  // 왼쪽: 누르면 시간 입력 칸(원본 '정확한 위치로 이동' 칸·단추를 id·이벤트째 옮김). Enter 이동 · Esc 취소
  const tc = el('button', { type: 'button', class: 'cs-tc', id: 'csTc', title: '눌러서 시간 입력 (Enter 이동 · Esc 취소)' });
  const tcNow = el('span', { id: 'csTcNow', text: '00:00.00' }), tcTot = el('span', { class: 'cs-tc-tot', id: 'csTcTot', text: ' / 00:00.00' });
  tc.append(tcNow, tcTot);
  const exact = $('exactSeekTime'), exactGo = $('exactSeekGo'), ess = $('exactSeekStatus'), essDefault = ess.textContent.trim();
  exact.placeholder = '00:15.50 또는 15.5';
  const tcEdit = el('span', { class: 'cs-tc-edit', id: 'csTcEdit' }, exact, exactGo, ess); tcEdit.hidden = true;
  // 잘못 입력했을 때의 알림만 보인다(형식 안내·'이동: …' 결과 글은 숨김)
  const essOk = () => { const t = ess.textContent.trim(); return !t || t === essDefault || /^이동:/.test(t); };
  const syncEss = () => { ess.hidden = essOk(); };
  syncEss(); new MutationObserver(syncEss).observe(ess, { childList: true, characterData: true, subtree: true });
  function tcOpen(on) {
    if (on && (locked() || exactGo.disabled)) return;
    tc.hidden = on; tcEdit.hidden = !on;
    if (on) { ess.textContent = essDefault; exact.value = fmtExact(v.currentTime || 0); exact.focus(); exact.select(); }
  }
  tc.addEventListener('click', () => tcOpen(true));
  // 원본 Enter·이동 처리(goExactSeek)가 먼저 돈 뒤, 이동했으면 닫고 잘못 입력했으면 칸을 둔다
  const tcAfter = () => setTimeout(() => { if (!tcEdit.hidden && essOk()) { tcOpen(false); tc.focus(); } }, 0);
  exact.addEventListener('keydown', e => {
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); tcOpen(false); tc.focus(); }
    else if (e.key === 'Enter') tcAfter();
  });
  exactGo.addEventListener('click', tcAfter);
  tcEdit.addEventListener('focusout', e => { if (!tcEdit.contains(e.relatedTarget)) setTimeout(() => { if (!tcEdit.contains(document.activeElement)) tcOpen(false); }, 120); });
  // 가운데: 구간 시작 · 0.1초 뒤로 · 재생(주요) · 0.1초 앞으로 · 구간 끝 (원본 단추를 id·이벤트째 옮김)
  const play = $('play');
  iconBtn($('jumpClipStart'), ICO.jumpS, '구간 시작으로 이동'); iconBtn($('jumpClipEnd'), ICO.jumpE, '구간 끝으로 이동');
  for (const id of ['stepBack', 'stepForward']) $(id).classList.add('cs-ghost', 'cs-step');
  $('stepBack').title = '0.1초 뒤로 (←)'; $('stepForward').title = '0.1초 앞으로 (→)';
  play.title = '재생 / 일시정지 (Space)';
  // 원본이 '▶ 재생'·'⏸ 일시정지' 글을 다시 쓰면 글자 기호는 빼고 아이콘(CSS)으로 그린다
  function playLabel() { const t = play.textContent, n = /일시정지/.test(t) ? '일시정지' : '재생'; play.classList.toggle('cs-playing', n === '일시정지'); if (t !== n) play.textContent = n; }
  new MutationObserver(playLabel).observe(play, { childList: true, characterData: true, subtree: true }); playLabel();
  // 오른쪽: 전체 씬 미리보기(씬 2개 이상일 때만 보조 단추로 드러남) · 미리보기 음소거(실제 <video> muted)
  const playAll = $('playAll'); playAll.textContent = '전체 씬 미리보기'; $('stopAll').textContent = '전체 미리보기 종료';
  const syncMany = () => { let n = 0; try { n = typeof scenes !== 'undefined' ? scenes.length : 0; } catch (e) { } playAll.classList.toggle('cs-ghost', n < 2); };
  const origRender = window.renderScenes;
  if (typeof origRender === 'function') window.renderScenes = function () { const r = origRender.apply(this, arguments); try { syncMany(); } catch (e) { } return r; };
  syncMany();
  const mute = el('button', { type: 'button', class: 'cs-ghost cs-icbtn', id: 'csMute', 'aria-pressed': 'false' });
  const syncMute = () => { mute.setAttribute('aria-pressed', String(v.muted)); mute.innerHTML = SVG(v.muted ? ICO.mute : ICO.vol); const n = v.muted ? '음소거 해제' : '미리보기 음소거'; mute.title = n; mute.setAttribute('aria-label', n); };
  mute.addEventListener('click', () => { v.muted = !v.muted; });
  v.addEventListener('volumechange', syncMute); syncMute();
  const tbar = el('div', { class: 'cs-tbar', id: 'csTbar' },
    el('div', { class: 'cs-tb-l' }, tc, tcEdit),
    el('div', { class: 'cs-tb-c', role: 'group', 'aria-label': '재생' }, $('jumpClipStart'), $('stepBack'), play, $('stepForward'), $('jumpClipEnd')),
    el('div', { class: 'cs-tb-r' }, playAll, mute));
  // 전체 씬 미리보기 중에만 보이는 줄(이전 씬 · 종료 · 다음 씬 · 진행 글 · 전체 재생 위치). 원본이 각 요소를 켜고 끈다
  const allRow = el('div', { class: 'cs-allrow', id: 'csAllRow' }, $('allPrevScene'), $('stopAll'), $('allNextScene'), $('allPreviewStatus'), $('allTimeline'));
  // 진행 글('전체 미리보기 종료' 등)만 남았을 때는 줄을 접는다
  const syncAllRow = () => { allRow.hidden = ![...allRow.children].some(n => n.id !== 'allPreviewStatus' && n.style.display !== 'none'); };
  new MutationObserver(syncAllRow).observe(allRow, { subtree: true, childList: true, characterData: true, attributes: true, attributeFilter: ['style'] });
  transport.prepend(tbar); transport.append(allRow); syncAllRow();
  $('clock').hidden = true; // 정수 초 시계는 타임코드(MM:SS.cc)가 대신한다(요소·id는 그대로)

  // ---------- 타임라인 도크(항목 471): 1줄 동작 줄 · 중간 삭제 서랍 · 눈금자 + 썸네일(트림 손잡이 겹침) ----------
  const tl = ed.querySelector('.timeline');
  const tlTop = tl.querySelector(':scope>.top'); tlTop.hidden = true; // 옛 '타임라인' 제목·안내 글(요소는 그대로)
  const grid2 = tl.querySelector('.grid2'); if (grid2) grid2.hidden = true; // 원본 시작·끝(초) 칸은 숨기고 아래 MM:SS.cc 칸이 읽고 쓴다
  const tn = $('thumbNote'); if (tn) tn.hidden = true;
  // 동작 줄: 실행 취소 · 다시 실행 | 시작 지정 · 끝 지정 | 중간 삭제 | 정밀 이동 ▾ ...... 선택 구간 00:00.00 ~ 00:00.00 (0.00초) ⓘ
  const undo = iconBtn($('undoEdit'), ICO.undo, '실행 취소 (Ctrl+Z)'), redo = iconBtn($('redoEdit'), ICO.redo, '다시 실행 (Ctrl+Y)');
  $('setStart').textContent = '시작 지정 (I)'; $('setStart').title = '현재 위치를 구간 시작으로 (I)';
  $('setEnd').textContent = '끝 지정 (O)'; $('setEnd').title = '현재 위치를 구간 끝으로 (O)';
  const markGrp = el('span', { class: 'cs-grp', role: 'group', 'aria-label': '현재 위치를 구간 시작·끝으로' }, $('setStart'), $('setEnd'));
  // 중간 삭제: 누르면 아래로 서랍이 열림(높이 전환). 지정한 구간은 썸네일 위 붉은 음영
  const cutToggle = el('button', { type: 'button', class: 'cs-ghost cs-keep', id: 'csCutToggle', 'aria-expanded': 'false', 'aria-controls': 'csCutDrawer', text: '중간 삭제' });
  const cutRow = $('csCutRow');
  if ($('csCutA')) { const g = el('span', { class: 'cs-grp', role: 'group', 'aria-label': '삭제 구간 지정' }); $('csCutA').before(g); g.append($('csCutA'), $('csCutB')); }
  const drawerBar = el('div', { class: 'cs-drawer-bar', id: 'csTlRow3' }, el('span', { class: 'cs-tlabel', text: '중간 구간' }));
  if (cutRow) drawerBar.append(cutRow);
  const drawer = el('div', { class: 'cs-drawer', id: 'csCutDrawer', 'data-open': 'false' }, el('div', { class: 'cs-drawer-in' }, drawerBar));
  const setCutOpen = on => { drawer.dataset.open = String(!!on); cutToggle.setAttribute('aria-expanded', String(!!on)); };
  // 정밀 이동: ±1초·±5초(원본 단추를 옮김) + 시간 직접 입력. 바깥을 누르거나 Esc면 닫힘
  const fineBtn = el('button', { type: 'button', class: 'cs-ghost', id: 'csFineBtn', 'aria-expanded': 'false', 'aria-controls': 'csFinePop', 'aria-haspopup': 'dialog', text: '정밀 이동 ▾' });
  const fineIn = el('input', { type: 'text', id: 'csFineInput', inputmode: 'decimal', placeholder: '00:15.50 또는 15.5', 'aria-label': '이동할 시간' });
  const fineGo = el('button', { type: 'button', id: 'csFineGo', text: '이동' });
  const fineMsg = el('span', { class: 'cs-pop-msg', id: 'csFineMsg', role: 'status' });
  for (const id of ['jumpBack5', 'jumpBack1', 'jumpForward1', 'jumpForward5']) $(id).classList.add('cs-ghost');
  const finePop = el('div', { class: 'cs-pop', id: 'csFinePop', role: 'dialog', 'aria-label': '정밀 이동', 'data-open': 'false' },
    el('div', { class: 'cs-pop-h' }, el('span', { text: '재생 위치 이동' }), el('span', { class: 'cs-pop-k', text: 'Shift+←/→ 1초' })),
    el('div', { class: 'cs-pop-row cs-grp', role: 'group', 'aria-label': '재생 위치 이동' }, $('jumpBack5'), $('jumpBack1'), $('jumpForward1'), $('jumpForward5')),
    el('div', { class: 'cs-pop-row' }, fineIn, fineGo), fineMsg);
  const setFineOpen = on => { finePop.dataset.open = String(!!on); fineBtn.setAttribute('aria-expanded', String(!!on)); if (on) { fineMsg.textContent = ''; fineIn.value = fmtExact(v.currentTime || 0); } };
  fineBtn.addEventListener('click', () => { const on = finePop.dataset.open !== 'true'; setFineOpen(on); if (on) setTimeout(() => { fineIn.focus(); fineIn.select(); }, 30); });
  cutToggle.addEventListener('click', () => { setFineOpen(false); setCutOpen(drawer.dataset.open !== 'true'); });
  // 직접 이동은 원본 이동 처리(goExactSeek)를 그대로 쓴다: 같은 시간 형식·같은 검사
  function fineSeek() {
    if (locked()) return;
    exact.value = fineIn.value; ess.textContent = essDefault;
    if (typeof goExactSeek === 'function') goExactSeek(); else exactGo.click();
    const t = ess.textContent.trim();
    if (/^이동:/.test(t)) { setFineOpen(false); fineBtn.focus(); } else if (t !== essDefault) fineMsg.textContent = t;
  }
  fineGo.addEventListener('click', fineSeek);
  fineIn.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); fineSeek(); } else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); setFineOpen(false); fineBtn.focus(); } });
  document.addEventListener('pointerdown', e => { if (finePop.dataset.open === 'true' && !e.target.closest('.cs-pop-anchor')) setFineOpen(false); }, true);
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && finePop.dataset.open === 'true') setFineOpen(false); });
  // Tab 등으로 초점이 팝오버 밖으로 나가면 닫는다
  const fineAnchor = el('div', { class: 'cs-pop-anchor' }, fineBtn, finePop);
  fineAnchor.addEventListener('focusout', e => { if (!fineAnchor.contains(e.relatedTarget)) setTimeout(() => { if (!fineAnchor.contains(document.activeElement)) setFineOpen(false); }, 120); });
  // 선택 구간 표시·직접 수정: MM:SS.cc 또는 초. 값은 원본 #start·#end에 쓰고 원본 이벤트를 그대로 보낸다(실행 취소 기록 포함)
  const inT = el('input', { type: 'text', class: 'cs-rin', id: 'csInText', inputmode: 'decimal', 'aria-label': '구간 시작 시간', title: '구간 시작 (Enter 적용)' });
  const outT = el('input', { type: 'text', class: 'cs-rin', id: 'csOutText', inputmode: 'decimal', 'aria-label': '구간 끝 시간', title: '구간 끝 (Enter 적용)' });
  const durPill = el('span', { class: 'cs-dur', id: 'csDur', text: '0.00초' });
  const readout = el('div', { class: 'cs-range', id: 'csRange', role: 'group', 'aria-label': '선택 구간' }, inT, el('span', { class: 'cs-tilde', text: '~', 'aria-hidden': 'true' }), outT, durPill,
    info('썸네일 양 끝 손잡이를 끌어 구간 시작·끝을 조절. 눈금자·썸네일 안쪽이나 흰 재생 위치 선을 누르고 끌면 그 시점으로 이동'));
  const MIN = 0.1;
  const boxOf = which => (which === 'in' ? sIn : eIn);
  // 원본 실행 취소는 #start·#end의 focusin(시작)과 change(기록)를 본다
  const beginBound = which => boxOf(which).dispatchEvent(new FocusEvent('focusin', { bubbles: true }));
  function setBound(which, t, commit) {
    const D = dur(); if (!D || !Number.isFinite(t)) return;
    const { s, e } = bounds(), box = boxOf(which);
    const n = which === 'in' ? Math.max(0, Math.min(t, e - MIN)) : Math.min(D, Math.max(t, s + MIN));
    box.value = n.toFixed(2);
    box.dispatchEvent(new Event('input', { bubbles: true }));
    if (commit) box.dispatchEvent(new Event('change', { bubbles: true }));
  }
  for (const [box, which] of [[inT, 'in'], [outT, 'out']]) {
    const apply = () => { if (locked()) return syncTl(true); const t = typeof parseExactSeek === 'function' ? parseExactSeek(box.value) : NaN; if (!Number.isFinite(t)) return syncTl(true); beginBound(which); setBound(which, t, true); syncTl(true); };
    box.addEventListener('change', apply);
    box.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); box.blur(); } else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); box.value = ''; box.blur(); syncTl(true); } });
  }
  // 시작·끝 지정(I·O)도 실행 취소에 남긴다: 원본 클릭 처리 전에 기록 시작, 뒤에 기록(값이 그대로면 원본이 건너뜀)
  markGrp.addEventListener('click', e => { const b = e.target.closest('#setStart,#setEnd'); if (b && !locked()) beginBound(b.id === 'setStart' ? 'in' : 'out'); }, true);
  for (const [id, which] of [['setStart', 'in'], ['setEnd', 'out']]) markGrp.querySelector('#' + id).addEventListener('click', () => boxOf(which).dispatchEvent(new Event('change', { bubbles: true })));
  const bar = el('div', { class: 'cs-tlbar', id: 'csTlBar' }, undo, redo, el('span', { class: 'cs-sep', 'aria-hidden': 'true' }), markGrp, cutToggle,
    fineAnchor, el('div', { class: 'cs-tlbar-r' }, readout));
  tl.prepend(bar); bar.after(drawer);
  // 옛 단추 줄(원본 .controls 2줄)은 단추를 다 옮긴 뒤 숨긴다. #durationInfo는 숨은 줄에 그대로 둔다
  for (const n of tl.querySelectorAll(':scope>.controls')) n.hidden = true;

  // ---------- 단추 위계(항목 466 유지): 주요 흰 바탕 · 보조 · 미세 조작 묶음 · 위험 붉은 글자 ----------
  // 주요(.primary)는 칸마다 주인공 하나: 재생 막대 '재생', 머리 '내보내기', 내보내기 칸 실행 단추, 영역 자르기 '적용'(켜졌을 때만 밝음)
  play.classList.add('primary'); goExport.classList.add('primary');
  for (const id of ['addScenes', 'exportSelectedProjects']) { const b = $(id); if (b) b.classList.remove('primary'); }
  // 위험·초기화: 이름이 삭제·초기화·해제·기본값 복원으로 끝나는 단추(씬·히스토리·프로젝트 목록처럼 나중에 생기는 단추 포함). '중간 삭제'(서랍 열기)는 뺀다
  const DANGER = /(삭제|초기화|해제|기본값 복원)$/;
  function tagDanger(root) {
    const list = root.matches && root.matches('button') ? [root] : [...(root.querySelectorAll ? root.querySelectorAll('button') : [])];
    for (const b of list) if (!b.closest('.cs-grp,.side,.cs-itabs,[role=tablist],.cs-keep')) b.classList.toggle('cs-danger', DANGER.test(b.textContent.trim()));
  }

  // ---------- 눈금자·세로 격자·관통 플레이헤드·구간 음영·트림 손잡이·시간 말풍선 ----------
  // 눈금자·썸네일·손잡이가 같은 좌표를 쓴다: 좌우 PAD(CSS --tl-pad) 안쪽 너비 W에서 x = PAD + 비율 × W
  const PAD = 14; // 양 끝 여백: 00:00·끝 시각에 플레이헤드가 붙어 있어도 잡을 자리가 남음
  const lane = el('div', { class: 'cs-tlane', id: 'csTlLane' });
  const ruler = el('div', { class: 'cs-ruler', id: 'csRuler', 'aria-hidden': 'true' });
  const ov = el('div', { class: 'cs-tlov', id: 'csTlOverlay', 'aria-hidden': 'true' });
  const gridEl = el('div', { class: 'cs-tlgrid' });
  const shadeL = el('div', { class: 'cs-shade', id: 'csShadeL' }), shadeR = el('div', { class: 'cs-shade', id: 'csShadeR' });
  const cutShade = el('div', { class: 'cs-cutshade', id: 'csCutShade' });
  const hoverLine = el('div', { class: 'cs-hover', id: 'csHoverLine' });
  const needle = el('div', { class: 'cs-playhead', id: 'csPlayhead' });
  const ttip = el('div', { class: 'cs-ttip', id: 'csTimeTip', 'aria-hidden': 'true' });
  ov.append(gridEl, shadeL, shadeR, cutShade, hoverLine, needle);
  // 머리·손잡이에는 title을 두지 않는다(Windows 기본 툴팁이 썸네일·머리를 가림). 설명은 구간 ⓘ 말풍선
  // 플레이헤드 잡기 영역(폭 22px, 머리·세로선 전체): 근처를 누르고 끌면 잡은 자리 그대로 따라온다. 트림 손잡이보다 아래 층
  const grabL = el('div', { class: 'cs-grabl', 'aria-hidden': 'true' });
  const grab = el('div', { class: 'cs-grab', id: 'csPlayGrab' });
  grabL.append(grab);
  // 트림 손잡이 칸: 칸 전체는 누르기를 통과시키고(썸네일 클릭 이동) 양 끝 손잡이(폭 14px)만 누르기를 받는다
  const trim = el('div', { class: 'cs-trim', id: 'csTrim' });
  const trimFrame = el('div', { class: 'cs-trim-frame', id: 'csTrimFrame' });
  const hS = el('div', { class: 'cs-trim-h cs-s', id: 'csTrimStart', role: 'slider', tabindex: '0', 'aria-label': '구간 시작 손잡이' });
  const hE = el('div', { class: 'cs-trim-h cs-e', id: 'csTrimEnd', role: 'slider', tabindex: '0', 'aria-label': '구간 끝 손잡이' });
  trimFrame.append(hS, hE); trim.append(trimFrame);
  const strip = $('thumbStrip'), rangesEl = tl.querySelector('.timeline-ranges');
  // 원본 재생 위치 막대(#seek)·구간 막대(.timeline-ranges)는 눈금자·손잡이가 대신하고 숨긴다(id·이벤트 그대로)
  strip.before(lane); lane.append(ruler, strip, seekEl, rangesEl, ov, grabL, trim, ttip);
  const cutBand = rangesEl.querySelector('.cs-cut-band');

  // 눈금 글: 1초 넘는 간격은 분:초, 그보다 촘촘하면 소수 한 자리
  const fmtTick = (t, step) => { const d = step < 1 ? 10 : 1, n = Math.round(t * d), m = Math.floor(n / (60 * d)), s = (n - m * 60 * d) / d; return String(m).padStart(2, '0') + ':' + (step < 1 ? s.toFixed(1).padStart(4, '0') : String(s).padStart(2, '0')); };
  const STEPS = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];
  const SUB = { 0.1: 5, 0.2: 4, 0.5: 5, 1: 5, 2: 4, 5: 5, 10: 5, 15: 3, 30: 3, 60: 4, 120: 4, 300: 5, 600: 5, 900: 3, 1800: 3, 3600: 4 };
  let rulerKey = '', rulerStep = 0;
  function drawRuler() {
    const D = dur(), W = lane.clientWidth - PAD * 2;
    const key = D && W > 40 ? D.toFixed(3) + '|' + W : '';
    if (key === rulerKey) return; rulerKey = key;
    ruler.replaceChildren(); gridEl.replaceChildren(); rulerStep = 0;
    if (!key) return;
    const pps = W / D, major = STEPS.find(s => s * pps >= 64) || STEPS[STEPS.length - 1], minor = major / SUB[major];
    rulerStep = major;
    const showMinor = minor * pps >= 6, step = showMinor ? minor : major, per = Math.round(major / step);
    const tickF = document.createDocumentFragment(), gridF = document.createDocumentFragment();
    for (let k = 0; k * step <= D + 1e-6 && k < 4000; k++) {
      const t = k * step, x = t / D * 100, mj = k % per === 0;
      tickF.append(el('span', { class: mj ? 'cs-tick mj' : 'cs-tick', style: `left:${x}%` }));
      if (!mj) continue;
      if (k) gridF.append(el('span', { class: 'cs-gl', style: `left:${x}%` }));
      if (t / D * W <= W - 34) tickF.append(el('span', { class: 'cs-tlab', style: `left:${x}%`, text: fmtTick(t, major) }));
    }
    ruler.append(tickF); gridEl.append(gridF);
  }
  let lastSig = '';
  function syncTl(force) {
    drawRuler();
    const D = dur(), on = !!D && v.style.display !== 'none', lock = locked();
    lane.classList.toggle('cs-on', on);
    const t = v.currentTime || 0;
    // 타임코드·구간 칸은 영상이 없어도 맞춘다
    const { s, e } = on ? bounds() : { s: 0, e: 0 };
    tcNow.textContent = fmtExact(t); tcTot.textContent = ' / ' + fmtExact(D);
    // 변환·전체 씬 미리보기 중에는 시간 입력·정밀 이동도 잠근다(열려 있던 칸은 닫음)
    tc.disabled = inT.disabled = outT.disabled = fineBtn.disabled = !on || lock;
    if (tc.disabled && !tcEdit.hidden) tcOpen(false);
    if (fineBtn.disabled && finePop.dataset.open === 'true') setFineOpen(false);
    if (document.activeElement !== inT) inT.value = on ? fmtExact(s) : '';
    if (document.activeElement !== outT) outT.value = on ? fmtExact(e) : '';
    durPill.textContent = (on ? e - s : 0).toFixed(2) + '초';
    if (!on) { lastSig = ''; return; }
    const band = cutBand && cutBand.style.display === 'block' ? [cutBand.style.left, cutBand.style.width] : null;
    const st = strip.offsetTop, sh = strip.offsetHeight;
    const sig = [D, s, e, t, band, st, sh, lock].join('|');
    if (sig === lastSig && !force) return; lastSig = sig;
    lane.style.setProperty('--st', st + 'px'); lane.style.setProperty('--sh', sh + 'px');
    shadeL.style.width = pct(s) + '%'; shadeR.style.width = (100 - pct(e)) + '%';
    trimFrame.style.left = pct(s) + '%'; trimFrame.style.width = Math.max(0, pct(e) - pct(s)) + '%';
    trim.classList.toggle('cs-lock', lock); lane.classList.toggle('cs-lock', lock);
    // 구간이 손잡이 두 개 폭보다 좁으면 손잡이를 구간 바깥으로 내보내 서로 겹치지 않게 한다
    trim.classList.toggle('cs-tight', (pct(e) - pct(s)) / 100 * (lane.clientWidth - PAD * 2) < 30);
    for (const [h, val, lo, hi] of [[hS, s, 0, e], [hE, e, s, D]]) { h.setAttribute('aria-valuemin', lo.toFixed(2)); h.setAttribute('aria-valuemax', hi.toFixed(2)); h.setAttribute('aria-valuenow', val.toFixed(2)); h.setAttribute('aria-valuetext', fmtExact(val)); h.setAttribute('aria-disabled', String(lock)); }
    needle.style.left = grab.style.left = pct(t) + '%';
    cutShade.classList.toggle('on', !!band); if (band) { cutShade.style.left = band[0]; cutShade.style.width = band[1]; }
    if (drag === 'play') timeTip(t);
  }
  // 시간 말풍선: 눈금자 위쪽 바깥(플레이헤드 머리·눈금을 가리지 않음)에 뜬다. 양 끝에서는 칸 밖으로 안 나감
  let drag = null, tipHide = 0;
  function timeTip(t) {
    const D = dur(); if (!D) return;
    clearTimeout(tipHide); ttip.textContent = fmtExact(t); ttip.classList.add('on');
    const W = lane.clientWidth - PAD * 2, w = ttip.offsetWidth, x = PAD + clamp01(t / D) * W;
    ttip.style.left = Math.min(Math.max(0, x - w / 2), lane.clientWidth - w) + 'px';
  }
  const tipOff = ms => { clearTimeout(tipHide); tipHide = setTimeout(() => { if (!drag) ttip.classList.remove('on'); }, ms); };
  const tRaw = clientX => { const r = lane.getBoundingClientRect(); return (clientX - r.left - PAD) / (r.width - PAD * 2) * dur(); };
  const tAt = clientX => Math.min(dur(), Math.max(0, tRaw(clientX)));
  lane.addEventListener('pointermove', ev => {
    if (!dur() || drag || ev.pointerType === 'touch') return;
    if (ev.target === grab) { hoverLine.classList.remove('on'); needle.classList.add('cs-hot'); timeTip(v.currentTime || 0); return; }
    needle.classList.remove('cs-hot');
    const t = tAt(ev.clientX); hoverLine.style.left = pct(t) + '%'; hoverLine.classList.add('on'); timeTip(t);
  });
  lane.addEventListener('pointerleave', () => { hoverLine.classList.remove('on'); if (!drag) { needle.classList.remove('cs-hot'); tipOff(0); } });
  // 눈금자·썸네일 안쪽을 누르거나 끌면 그 시점으로 이동(재생은 멈춤)
  function scrubFrom(node) {
    node.addEventListener('pointerdown', ev => {
      if (ev.button !== 0 || locked() || ev.target.closest('.cs-trim-h')) return;
      if (node === strip && !strip.querySelector('.thumb')) return;
      ev.preventDefault(); drag = 'play'; hoverLine.classList.remove('on');
      try { node.setPointerCapture(ev.pointerId); } catch (e) { }
      if (!v.paused) v.pause();
      const go = x => { const t = tAt(x); v.currentTime = t; timeTip(t); syncTl(); };
      go(ev.clientX);
      node.onpointermove = m => go(m.clientX);
      node.onpointerup = node.onpointercancel = () => { node.onpointermove = node.onpointerup = node.onpointercancel = null; drag = null; tipOff(700); };
    });
  }
  scrubFrom(ruler); scrubFrom(strip);
  // 플레이헤드 직접 끌기: 누른 자리와 플레이헤드 사이 거리를 유지(누르는 순간 튀지 않음)
  grab.addEventListener('pointerdown', ev => {
    if (ev.button !== 0 || locked()) return;
    ev.preventDefault(); ev.stopPropagation();
    const off = tRaw(ev.clientX) - (v.currentTime || 0);
    drag = 'play'; hoverLine.classList.remove('on'); needle.classList.add('cs-hot'); grab.classList.add('cs-drag');
    try { grab.setPointerCapture(ev.pointerId); } catch (e) { }
    if (!v.paused) v.pause();
    timeTip(v.currentTime || 0);
    grab.onpointermove = m => { const t = Math.min(dur(), Math.max(0, tRaw(m.clientX) - off)); v.currentTime = t; timeTip(t); syncTl(); };
    grab.onpointerup = grab.onpointercancel = () => { grab.onpointermove = grab.onpointerup = grab.onpointercancel = null; grab.classList.remove('cs-drag'); needle.classList.remove('cs-hot'); drag = null; tipOff(700); };
  });
  // 원본 썸네일 단추의 '그 장면 시작으로 이동'은 마우스로 누를 때 누른 자리 이동으로 대신한다(키보드 Enter는 원본 그대로)
  strip.addEventListener('click', e => { if (e.detail > 0 && e.target.closest('.thumb')) e.stopPropagation(); }, true);
  // 썸네일 말풍선: 원본 'X.XX초로 이동'을 그 장면 시작 시각(MM:SS.cc)으로. 키보드 Enter는 원본대로 그 시각으로 이동
  const thumbTitles = () => {
    for (const b of strip.querySelectorAll('.thumb')) {
      const m = /([\d.]+)\s*초/.exec(b.title || ''); if (!m) continue;
      const t = fmtExact(+m[1]); b.title = t; b.setAttribute('aria-label', t + ' 위치로 이동');
    }
  };
  new MutationObserver(thumbTitles).observe(strip, { childList: true, subtree: true, attributes: true, attributeFilter: ['title'] }); thumbTitles();
  // 전체 씬 미리보기 시각도 MM:SS.cc: 원본 previewClock(정수 초)이 쓴 뒤 같은 계산으로 다시 쓴다
  const origClock = window.previewClock;
  const allLabel = $('allSeekLabel'), allStat = $('allPreviewStatus');
  if (allLabel) allLabel.textContent = '00:00.00 / 00:00.00';
  if (typeof origClock === 'function') window.previewClock = function () {
    const r = origClock.apply(this, arguments);
    try {
      const total = previewDuration(), seg = allPreviewSegments[allPreviewIndex];
      const cur = Math.min(allPreviewElapsed + Math.max(0, (v.currentTime - seg.start) / seg.speed), total);
      const ok = Number.isFinite(total);
      allStat.textContent = allStat.textContent.replace(/^전체 \S+ \/ \S+/, '전체 ' + fmtExact(ok ? cur : allPreviewElapsed) + ' / ' + (ok ? fmtExact(total) : '--:--.--'));
      if (ok && total > 0) allLabel.textContent = fmtExact(cur) + ' / ' + fmtExact(total);
    } catch (e) { }
    return r;
  };
  // 트림 손잡이: 끌기(잡은 자리와 경계 사이 거리 유지) · 화살표 0.1초(Shift 1초). 끝나면 원본 실행 취소에 한 번 기록
  function bindHandle(h, which) {
    const box = boxOf(which);
    h.addEventListener('pointerdown', ev => {
      if (ev.button !== 0 || locked()) return;
      ev.preventDefault(); ev.stopPropagation();
      const off = tAt(ev.clientX) - (+box.value || (which === 'in' ? 0 : dur()));
      beginBound(which); drag = which; h.classList.add('cs-drag'); hoverLine.classList.remove('on');
      try { h.setPointerCapture(ev.pointerId); } catch (e) { }
      if (!v.paused) v.pause();
      timeTip(+box.value || 0); h.focus({ preventScroll: true });
      h.onpointermove = m => { setBound(which, tAt(m.clientX) - off); timeTip(+box.value); syncTl(); };
      h.onpointerup = h.onpointercancel = () => {
        h.onpointermove = h.onpointerup = h.onpointercancel = null; h.classList.remove('cs-drag'); drag = null;
        box.dispatchEvent(new Event('change', { bubbles: true })); tipOff(700); syncTl(true);
      };
    });
    h.addEventListener('keydown', e => {
      if ((e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') || e.ctrlKey || e.altKey || e.metaKey) return;
      e.preventDefault(); e.stopPropagation(); if (locked()) return;
      const { s, e: en } = bounds(), cur = which === 'in' ? s : en;
      beginBound(which); setBound(which, cur + (e.key === 'ArrowRight' ? 1 : -1) * (e.shiftKey ? 1 : 0.1), true);
      timeTip(+box.value); tipOff(700); syncTl(true);
    });
  }
  bindHandle(hS, 'in'); bindHandle(hE, 'out');
  // 재생 중에는 매 프레임, 멈춰 있으면 0.15초마다 값이 바뀌었는지만 본다
  let looping = false;
  const frame = () => { syncTl(); if (!v.paused && !document.hidden) requestAnimationFrame(frame); else looping = false; };
  const loop = () => { if (!looping && !v.paused && !document.hidden) { looping = true; requestAnimationFrame(frame); } };
  v.addEventListener('play', loop);
  document.addEventListener('visibilitychange', loop);
  for (const n of ['timeupdate', 'seeked', 'loadedmetadata', 'durationchange', 'emptied', 'pause']) v.addEventListener(n, () => syncTl());
  for (const id of ['start', 'end']) $(id).addEventListener('input', () => syncTl());
  setInterval(() => { if (!document.hidden && v.paused) syncTl(); }, 150);
  new ResizeObserver(() => { rulerKey = ''; lastSig = ''; syncTl(); }).observe(lane);
  // 서랍이 열리고 닫히는 동안 미리보기 크기가 따라간다(ResizeObserver) · 끝나면 좌표를 다시 잰다
  drawer.addEventListener('transitionend', () => { lastSig = ''; syncTl(); });

  // ---------- 오른쪽 인스펙터 ----------
  const panel = document.querySelector('aside.panel');
  const tabs = el('div', { class: 'cs-itabs', role: 'tablist', 'aria-label': '편집 도구' });
  const PANES = [['edit', '편집'], ['text', '텍스트'], ['scene', '씬'], ['export', '내보내기']];
  const pane = {}, tabBtn = {};
  for (const [k, name] of PANES) {
    const b = el('button', { type: 'button', role: 'tab', id: 'csTab-' + k, 'aria-controls': 'csPane-' + k, 'aria-selected': 'false', tabindex: '-1', text: name });
    b.addEventListener('click', () => select(k, true));
    tabs.append(b); tabBtn[k] = b;
    pane[k] = el('div', { class: 'cs-ipane', role: 'tabpanel', id: 'csPane-' + k, 'aria-labelledby': 'csTab-' + k });
  }
  tabs.addEventListener('keydown', e => {
    const keys = PANES.map(p => p[0]), i = keys.indexOf(current);
    const n = e.key === 'ArrowRight' ? i + 1 : e.key === 'ArrowLeft' ? i - 1 : e.key === 'Home' ? 0 : e.key === 'End' ? keys.length - 1 : null;
    if (n == null) return; e.preventDefault(); const k = keys[(n + keys.length) % keys.length]; select(k, true); tabBtn[k].focus();
  });
  const panelKids = [...panel.children];
  panel.prepend(tabs);
  for (const [k] of PANES) panel.append(pane[k]);

  // 편집: 회전·반전·속도·색 보정·영역 자르기 + 단축키
  pane.edit.append($('panelVideo'));
  const sh = ed.querySelector('details.shortcut-help'); if (sh) pane.edit.append(sh);
  // 원본 단축키 표에 없던 실행 취소·다시 실행, 시간 입력·정밀 이동 닫기(Esc)를 더한다
  const sg = sh && sh.querySelector('.shortcut-grid');
  if (sg) sg.append(el('span', { html: '<kbd>Ctrl</kbd> + <kbd>Z</kbd> / <kbd>Y</kbd> 실행 취소 / 다시 실행' }), el('span', { html: '<kbd>Esc</kbd> 시간 입력·정밀 이동 닫기' }));
  // 텍스트
  pane.text.append($('panelText'));
  // 씬
  pane.scene.append($('sceneTools'));
  // 내보내기: GIF·영상 하위 칸 + 맨 위 내보내기 단추
  for (const n of panelKids) if (n.id !== 'message') pane.export.append(n);
  // 주요 단추는 칸마다 '선택 씬' 하나(GIF·영상 칸은 한 번에 하나만 보임)
  $('exportMp4').classList.add('primary');
  for (const id of ['exportAllMp4', 'exportWebm', 'exportAllWebm', 'convertAll']) $(id).classList.remove('primary');
  $('convert').classList.add('primary');
  const gifBtns = el('div', { class: 'cs-xbtns', id: 'csGifExport' }), vidBtns = el('div', { class: 'cs-xbtns', id: 'csVideoExport' });
  $('gifSettingsTitle').after(gifBtns);
  $('videoSettingsTitle').after(vidBtns);
  gifBtns.append($('convert'), $('convertAll'));
  vidBtns.append($('exportMp4'), $('exportAllMp4'), $('exportWebm'), $('exportAllWebm'));
  const qe = ed.querySelector('.quick-export'); if (qe) qe.hidden = true;
  // 원본 GIF 칸은 'FPS' 이름 아래에 색상 처리 칸이 끼어 있다 → FPS 입력을 이름 바로 아래로
  const fpsIn = $('fps'), fpsLabel = [...$('gifSettingsPanel').querySelectorAll('label')].find(l => /프레임 속도/.test(l.textContent));
  if (fpsIn && fpsLabel) { fpsLabel.htmlFor = 'fps'; fpsLabel.after(fpsIn); }
  const toolTabs = ed.querySelector('.tool-tabs'); if (toolTabs) toolTabs.hidden = true;

  let current = '';
  const KEY = 'capstudio-editor-pane';
  // 영상 내보내기 중에는 진행 표시·취소 단추가 있는 '내보내기' 칸에 머문다
  function select(k, user) {
    if (!pane[k]) k = 'edit';
    if (k === current) return;
    if (current === 'export' && exporting()) return;
    current = k;
    for (const [p] of PANES) { const on = p === k; tabBtn[p].setAttribute('aria-selected', String(on)); tabBtn[p].tabIndex = on ? 0 : -1; pane[p].classList.toggle('on', on); }
    // 원본 도구 탭과 맞춘다: 텍스트 칸일 때만 미리보기에서 글자를 끌 수 있다
    const t = $(k === 'text' ? 'tabText' : 'tabVideo'); if (t && t.getAttribute('aria-selected') !== 'true') t.click();
    if (user) try { localStorage.setItem(KEY, k); } catch (e) { }
    hideTip();
  }
  goExport.addEventListener('click', () => { select('export', true); tabBtn.export.focus(); });
  // 원본 도구 탭이 단축키 등으로 바뀌면 인스펙터도 따라간다
  $('tabText') && $('tabText').addEventListener('click', () => { if (current !== 'text') select('text'); });
  let saved = 'edit'; try { saved = localStorage.getItem(KEY) || 'edit'; } catch (e) { }
  select(saved);

  // ---------- 긴 설명 글 → ⓘ ----------
  let tips = 0, dropped = 0; const droppedText = [];
  const ANCHOR = 'label,h2,h3,summary,b,strong,.cs-ph';
  // 이 화면 CSS가 숨긴 이름(display:none)에 붙이면 ⓘ도 안 보인다
  const shown = h => !h.hidden && getComputedStyle(h).display !== 'none';
  function anchorFor(p) {
    if (p.parentElement && p.parentElement.matches('details')) return p.parentElement.querySelector('summary');
    // 단추 줄(.controls) 하나는 건너뛰어 그 위 이름(예: '내 GIF 출력 프리셋')에 붙인다
    for (let s = p.previousElementSibling, n = 0, skipped = false; s && n < 3; s = s.previousElementSibling, n++) {
      if (!skipped && s.matches('.controls') && !s.querySelector(ANCHOR)) { skipped = true; continue; }
      if (s.hidden || getComputedStyle(s).display === 'none') continue;
      if (s.matches(ANCHOR)) { if (shown(s)) return s; continue; }
      const inner = [...s.querySelectorAll(ANCHOR)].filter(x => !x.closest('.cs-xbtns') && shown(x));
      if (inner.length) return inner[inner.length - 1];
      if (s.matches('.controls,.cs-xbtns,div[role=status],[id$=Progress]')) break;
    }
    return null;
  }
  // 바로 앞에 이름이 없으면 그 글을 품은 칸의 제목(앞쪽에 있는 h2·h3·.cs-ph·summary)
  function headingFor(p) {
    for (let box = p.parentElement; box && box !== document.body; box = box.parentElement) {
      const hs = [...box.querySelectorAll('h2, h3, .cs-ph, :scope > summary, :scope > b')].filter(h => !h.closest('.cs-xbtns,.controls') && shown(h))
        .filter(h => h.compareDocumentPosition(p) & Node.DOCUMENT_POSITION_FOLLOWING);
      if (hs.length) return hs[hs.length - 1];
      if (box.matches('.cs-ipane,.section,aside,main')) break;
    }
    return null;
  }
  function moveHints(root) {
    root.querySelectorAll('p.hint,p.scene-help,.scene-help').forEach(p => {
      if (p.id || p.getAttribute('role') || p.dataset.csDone) return;
      p.dataset.csDone = '1';
      const text = p.textContent.replace(/\s+/g, ' ').trim(); if (!text) return;
      const a = anchorFor(p) || headingFor(p);
      if (!a) { dropped++; droppedText.push(text.slice(0, 40)); return; } // 붙일 곳이 없으면 글을 그대로 둔다
      const had = [...a.children].find(x => x.matches('.cs-i[data-tip]') && x.dataset.csLayout);
      if (had) { had.dataset.tip += '\n' + text; had.setAttribute('aria-label', had.dataset.tip); }
      else { const i = info(text); i.dataset.csLayout = '1'; a.append(i); }
      tips++; p.hidden = true;
    });
  }
  moveHints(document.querySelector('.app'));
  const ch = document.querySelector('#convertDialog .hint'); if (ch && !ch.id) ch.hidden = true;

  // ---------- 미리보기 크기: 남은 칸에 맞춰 영상 비율 그대로 키우고 줄인다(회전 포함) ----------
  let fitW = 0, fitH = 0;
  function fit() {
    if (!v.videoWidth || !v.videoHeight || v.style.display === 'none') return;
    const cw = stage.clientWidth - 16, ch = stage.clientHeight - 16; if (cw < 40 || ch < 40) return;
    const rot = typeof rotation === 'number' && rotation % 180 !== 0;
    const vw = rot ? v.videoHeight : v.videoWidth, vh = rot ? v.videoWidth : v.videoHeight;
    const k = Math.min(cw / vw, ch / vh);
    let w = Math.max(1, Math.floor(vw * k)), h = Math.max(1, Math.floor(vh * k));
    if (rot) [w, h] = [h, w];
    if (w === fitW && h === fitH) return;
    fitW = w; fitH = h; v.style.width = w + 'px'; v.style.height = h + 'px';
    dispatchEvent(new Event('resize')); // 원본 글자 미리보기·영역 자르기 상자가 다시 자리를 잡는다
  }
  new ResizeObserver(() => fit()).observe(stage);
  v.addEventListener('loadedmetadata', () => { fitW = fitH = 0; requestAnimationFrame(fit); });
  for (const id of ['rotate', 'flip', 'resetEdit', 'undoEdit', 'redoEdit']) { const b = $(id); if (b) b.addEventListener('click', () => setTimeout(() => { fitW = fitH = 0; fit(); }, 0)); }
  new MutationObserver(() => requestAnimationFrame(fit)).observe(v, { attributes: true, attributeFilter: ['style'] });

  // ---------- 하위 탭(GIF·영상 출력, 히스토리 종류) ----------
  // 원본은 고른 탭에 primary를 붙인다. 주요 단추는 화면에 하나라서 primary를 빼고 '고름' 표시(cs-on)로 바꾼다
  for (const [a, b] of [['gifTab', 'videoTab'], ['historyGifTab', 'historyVideoTab']]) {
    const A = $(a), B = $(b); if (!A || !B) continue;
    const sync = () => {
      for (const [x, y] of [[A, B], [B, A]]) if (x.classList.contains('primary')) { x.classList.remove('primary'); x.classList.add('cs-on'); y.classList.remove('cs-on'); }
      if (!A.classList.contains('cs-on') && !B.classList.contains('cs-on')) A.classList.add('cs-on');
    };
    sync();
    for (const x of [A, B]) new MutationObserver(sync).observe(x, { attributes: true, attributeFilter: ['class'] });
  }

  // ---------- 마무리 ----------
  cleanTree(document.body);
  tagDanger(document.body);
  new MutationObserver(list => {
    for (const m of list) {
      if (m.type === 'characterData') { cleanNode(m.target); const b = m.target.parentElement && m.target.parentElement.closest('button'); if (b) tagDanger(b); }
      else {
        for (const n of m.addedNodes) { if (n.nodeType === 3) cleanNode(n); else if (n.nodeType === 1) { cleanTree(n); tagDanger(n); if (n.matches('p.hint,.scene-help') || n.querySelector('p.hint,.scene-help')) moveHints(n.parentElement || n); } }
        const b = m.target.closest && m.target.closest('button'); if (b) tagDanger(b);
      }
    }
  }).observe(document.body, { subtree: true, childList: true, characterData: true });
  syncTab();
  requestAnimationFrame(fit);
  syncTl();

  // 시험·다른 창 연결용
  window.csLayout = {
    select: k => select(k, false),
    pane: () => current,
    fit,
    state: () => ({ pane: current, tips, dropped, droppedText, fit: [fitW, fitH] }),
    // 타임라인 좌표 확인용: 눈금 간격·눈금 수·플레이헤드 중심·트림 테두리 양 끝의 화면 x(px)와 기대값
    timeline: () => {
      const D = dur(), lr = lane.getBoundingClientRect(), W = lr.width - PAD * 2, r10 = x => Math.round(x * 10) / 10, cx = n => { const r = n.getBoundingClientRect(); return r.width ? r10(r.left + r.width / 2) : null; };
      const want = t => D ? r10(lr.left + PAD + t / D * W) : null, fr = trimFrame.getBoundingClientRect(), sr = strip.getBoundingClientRect();
      const hit = (x, y) => { const e = document.elementFromPoint(x, y); return e ? (e.closest('.cs-trim-h') ? e.closest('.cs-trim-h').id : e.closest('.thumb') ? 'thumb' : e.id || e.tagName) : null; };
      return { on: lane.classList.contains('cs-on'), D, step: rulerStep, ticks: ruler.querySelectorAll('.cs-tick').length, labels: [...ruler.querySelectorAll('.cs-tlab')].map(x => x.textContent), grid: gridEl.children.length,
        needle: cx(needle), needleWant: want(v.currentTime), inX: fr.width ? r10(fr.left) : null, inWant: want(+$('start').value), outX: fr.width ? r10(fr.right) : null, outWant: want(+$('end').value),
        hS: [hS.getBoundingClientRect().left, hS.getBoundingClientRect().width].map(r10), hE: [hE.getBoundingClientRect().right, hE.getBoundingClientRect().width].map(r10),
        // 썸네일 줄 가운데 높이에서: 시작 손잡이 가운데 · 끝 손잡이 가운데 · 구간 가운데(썸네일이 받아야 함)
        hitS: hit(cx(hS), sr.top + sr.height / 2), hitE: hit(cx(hE), sr.top + sr.height / 2), hitMid: hit((fr.left + fr.right) / 2, sr.top + sr.height / 2), tight: trim.classList.contains('cs-tight'),
        // 플레이헤드 잡기 영역 · 머리 · 눈금자 · 시간 말풍선의 화면 사각형(left, top, right, bottom)
        grab: (r => [r.left, r.top, r.right, r.bottom].map(r10))(grab.getBoundingClientRect()), ruler: (r => [r.left, r.top, r.right, r.bottom].map(r10))(ruler.getBoundingClientRect()),
        head: (r => r10(r.top))(needle.getBoundingClientRect()), lane: [lr.left, lr.right].map(r10),
        tipBox: ttip.classList.contains('on') ? (r => [r.left, r.top, r.right, r.bottom].map(r10))(ttip.getBoundingClientRect()) : null,
        stripH: r10(sr.height), seekShown: seekEl.getClientRects().length > 0, rangesShown: rangesEl.getClientRects().length > 0, thumbLabels: [...strip.querySelectorAll('.thumb span')].filter(x => x.getClientRects().length && getComputedStyle(x).display !== 'none').length,
        cut: cutShade.classList.contains('on'), tip: ttip.classList.contains('on') ? ttip.textContent : '' };
    },
    // 안 B 배치 확인용: 재생 바 3칸 · 동작 줄 · 서랍 · 팝오버 · 토스트 상태
    nle: () => ({ tc: tcNow.textContent + tcTot.textContent, tcEdit: !tcEdit.hidden, drawer: drawer.dataset.open === 'true', drawerH: Math.round(drawer.getBoundingClientRect().height), fine: finePop.dataset.open === 'true', muted: v.muted, mutePressed: mute.getAttribute('aria-pressed'),
      toast: msg.dataset.open === 'true', toastIn: stage.contains(msg), inText: inT.value, outText: outT.value, dur: durPill.textContent, playAllGhost: playAll.classList.contains('cs-ghost'), allRow: !allRow.hidden }),
    setCutOpen, setFineOpen, timeTip, tAt, fmtExact,
  };
})();
