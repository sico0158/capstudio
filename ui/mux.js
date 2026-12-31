// CapStudio 오디오 합성(mux.html): MP4 하나에 오디오를 잘라 원하는 시점에 놓고, 싱크를 맞춰 미리 본 뒤 합성한다.
// 오른쪽 전체 파형에서 구간을 자르고(st.clips[i].start~end), 아래 MP4 타임라인에서 놓을 시점(at)을 정한다. 조각은 배열로 두지만 1차 화면은 하나만 다룬다.
// 파형·합성·미리듣기 음원은 프로그램(src/MuxService.cs)이 FFmpeg로 만든다. 미리보기 소리는 영상·음원 둘을 WebAudio로 섞어 합성 결과와 같은 규칙(모드·볼륨·페이드)으로 들려준다.
(function () {
  'use strict';
  const api = window.gifStudioDesktop, cs = window.capStudio, $ = id => document.getElementById(id);
  const ext = () => window.parent !== window && window.parent.capStudioExt || null;
  const clamp = (x, a, b) => Math.max(a, Math.min(b, x));
  const MIN = 0.05;            // 가장 짧은 조각(초)
  const v = $('v'), a = $('a');

  // ---------- 시간 표기: 분:초.1/100초 (편집기와 같음) ----------
  const fmt = t => { const c = Math.round(Math.max(0, t || 0) * 100), m = Math.floor(c / 6000); return String(m).padStart(2, '0') + ':' + ((c - m * 6000) / 100).toFixed(2).padStart(5, '0'); };
  /** "1:12.5"·"72.5"·"1:02:03" → 초. 못 읽으면 null */
  function parse(s) {
    const m = /^\s*(?:(?:(\d+):)?(\d+):)?(\d+(?:\.\d*)?)\s*$/.exec(String(s).replace(',', '.')); if (!m) return null;
    return (+m[1] || 0) * 3600 + (+m[2] || 0) * 60 + +m[3];
  }
  const round = t => Math.round(t * 1000) / 1000;

  // ---------- 상태 ----------
  const FIRST = { mode: 'mix', origVol: 100 };
  const st = {
    video: null,               // { path, name, url, dur, w, h, hasAudio, peaks }
    audio: null,               // { path, name, dur, peaks, ready, src }  src: 지금 들을 수 있는 주소(원본 또는 미리듣기 WAV)
    clips: [],                 // { start, end, at, vol, fadeIn, fadeOut }
    mode: FIRST.mode, origVol: FIRST.origVol,
    t: 0, playing: false, solo: false, until: null, hearOrig: true, hearAdd: true,
    out: null, outUsed: false, target: null, result: null, running: false, ff: null,
  };
  let auto = true;             // 구간을 아직 손대지 않음: 영상이 바뀌면 영상 길이에 다시 맞춘다
  let reqV = 0, reqA = 0;      // 불러오기 요청 번호: 마지막에 고른 파일만 받는다
  let seqV = 0, noVideo = false; // 지금 파일 번호: 검사를 통과해 실제로 바뀔 때만 올린다(거절된 파일이 앞 파일의 준비를 끊지 않게)
  let file = null;             // 실행 취소 기록이 가리키는 오디오. 삭제해도 여기 남아 준비(파형·미리듣기)를 끝내고, 되돌리면 그대로 돌아온다
  const clip = () => st.clips[0] || null;
  const dur = () => st.video ? st.video.dur : 0;
  const mode = () => st.video && !st.video.hasAudio ? 'mute' : st.mode;
  /** 영상 끝까지만 들리는 실제 길이 */
  const shown = c => c ? Math.max(0, st.video ? Math.min(c.end - c.start, dur() - c.at) : c.end - c.start) : 0;
  const cutOff = c => !!c && !!st.video && c.end - c.start > dur() - c.at + 0.011;

  // ---------- 실행 취소(자르기·위치·소리 설정·오디오 삭제) ----------
  // 파일을 새로 불러오면 기록을 비우므로 기록 안의 오디오는 늘 file 하나다. 기록에는 있고 없음만 적는다
  const snap = () => JSON.stringify({ audio: !!st.audio, clips: st.clips, mode: st.mode, origVol: st.origVol });
  let past = [], next = [], last = snap();
  function commit() { const s = snap(); if (s === last) return; past.push(last); if (past.length > 100) past.shift(); next = []; last = s; syncUndo(); }
  function restart() { past = []; next = []; last = snap(); file = st.audio; syncUndo(); }
  function step(from, to) { if (!from.length || st.running) return; to.push(last); last = from.pop(); const s = JSON.parse(last), swap = s.audio !== !!st.audio; stopSolo(); Object.assign(st, s, { audio: s.audio ? file : null }); auto = false; if (swap) { attach(); changed(); } render(); syncUndo(); }
  function syncUndo() { $('undo').disabled = !past.length; $('redo').disabled = !next.length; }

  // ---------- 파일 ----------
  function changed() { const e = ext(); if (e) e.reportWork(); }
  const fail = e => { if (!(e && e.cancelled)) csUi.toast((e && e.message) || String(e), 'bad'); };
  const bytes = b64 => { const s = atob(b64), o = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) o[i] = s.charCodeAt(i); return o; };
  function fit() {             // 처음 놓을 때: 영상에 들어가는 만큼만 자른다
    const c = clip(); if (!c || !st.audio) return;
    if (st.video) c.at = clamp(c.at, 0, Math.max(0, dur() - MIN));
    if (auto) { c.start = 0; c.end = st.video ? Math.min(st.audio.dur, dur() - c.at) : st.audio.dur; }
  }
  async function loadVideo(path) {
    if (!path || st.running) return false; const req = ++reqV;
    try {
      const i = await cs.mediaInfo(path); if (req !== reqV || st.running) return false;
      if (!/\.mp4$/i.test(i.path) || !i.hasVideo) throw new Error('MP4 영상이 아닙니다.');
      if (!(i.duration > 0)) throw new Error('영상 길이를 읽지 못했습니다.');
      const my = ++seqV; pause(); stopSolo(); noVideo = false; pending = null;
      st.video = { path: i.path, name: i.name, url: i.url, dur: i.duration, w: i.width, h: i.height, hasAudio: i.hasAudio, peaks: null };
      st.t = 0; st.result = null; if (st.out) { st.out = folder(st.out) + '\\' + audioName(i.path); st.outUsed = true; } // 고른 폴더는 지키고 이름은 새 영상에 맞춘다
      v.src = i.url; fit(); restart(); render(); changed(); refreshTarget(); film(my);
      if (i.hasAudio) cs.mediaPeaks(i.path, 'video').then(p => { if (my === seqV && st.video) { st.video.peaks = bytes(p.peaks); drawWaves(); } }, () => { });
      return true;
    } catch (e) { if (req === reqV) fail(e); return false; }
  }
  /** 소리 칸(a)을 지금 오디오에 맞춘다: 없거나 아직 준비 중이면 비운다 */
  function attach() {
    const src = st.audio && st.audio.src; if (src ? a.getAttribute('src') === src : !a.getAttribute('src')) return;
    a.pause(); if (src) a.src = src; else { a.removeAttribute('src'); a.load(); }
  }
  /** 정확한 위치로 듣는 WAV로 바꾼다. 도중에 오디오를 삭제해도 끝까지 만들어 둔다(되돌리면 바로 들림) */
  function toWav(A) {
    if (A.wav || A !== file) return; A.wav = true; A.ready = false; A.src = null; attach(); render();
    cs.audioPreview(A.path, A.dur).then(r => { if (A !== file) return; A.src = r.url; A.ready = true; attach(); render(); }, e => { if (A !== file) return; A.ready = null; render(); if (st.audio === A) fail(e); });
  }
  a.onerror = () => { if (st.audio && a.getAttribute('src')) toWav(st.audio); };
  async function loadAudio(path) {
    if (!path || st.running) return false; const req = ++reqA; let A = null;
    try {
      const i = await cs.mediaInfo(path); if (req !== reqA || st.running) return false;
      if (!i.hasAudio) throw new Error('소리가 없는 파일입니다.');
      pause(); stopSolo(); auto = true;
      const old = clip() || { at: 0, vol: 100, fadeIn: 0, fadeOut: 0 };
      if (!st.audio && st.video && st.t > 0 && st.t < dur() - MIN) old.at = round(st.t); // 재생 위치를 먼저 잡아 뒀으면 거기에
      // MP3·AAC는 브라우저가 위치를 어림으로 찾아 싱크가 틀어진다. 정확한 WAV로 바꿔 듣는다(그 밖의 형식도 못 틀면 바꿔 듣는다)
      A = st.audio = { path: i.path, name: i.name, dur: i.duration || 1, peaks: null, ready: i.exact, src: i.exact ? i.url : null, wav: false }; st.result = null;
      st.clips = [{ ...old, start: 0, end: A.dur }]; fit(); restart(); a.removeAttribute('src'); attach(); render(); changed();
      const p = await cs.mediaPeaks(i.path, 'audio'); if (A !== file) return false;
      const c = clip(), was = A.dur;
      A.dur = p.duration; A.peaks = bytes(p.peaks); // 길이는 실제로 풀린 소리로 다시 잡는다(가변 비트레이트 파일은 머리글 길이가 틀림)
      const cut = x => { if (Math.abs(x.end - was) < 0.02 || x.end > A.dur) x.end = A.dur; x.start = Math.min(x.start, Math.max(0, x.end - MIN)); };
      if (c) { if (auto) fit(); else cut(c); }
      const cap = s => { const o = JSON.parse(s); o.clips.forEach(cut); return JSON.stringify(o); };
      if (!past.length && !next.length) restart(); else { past = past.map(cap); next = next.map(cap); last = snap(); } // 머리글 길이로 남은 기록도 실제 길이 안으로
      render(); if (!i.exact) toWav(A);
      return true;
    } catch (e) {
      if (!A) { if (req === reqA) fail(e); }
      else if (A === file) { if (st.audio) fail(e); if (!A.peaks && !(e && e.cancelled)) { st.audio = null; st.clips = []; restart(); attach(); render(); changed(); } }
      return false;
    }
  }
  /** 추가 오디오만 삭제: MP4·재생 위치·저장 위치·원본 소리 설정은 그대로, 실행 취소로 되돌린다 */
  function removeAudio() { if (!st.audio || st.running) return; stopSolo(); st.audio = null; st.clips = []; attach(); render(); commit(); changed(); }
  const pickable = () => { if (st.ff === false) { csUi.toast('FFmpeg를 먼저 설치하세요.', 'warn'); return false; } return !st.running; };
  async function pickVideo() { if (pickable()) try { await loadVideo(await api.pickVideo()); } catch (e) { fail(e); } }
  async function pickAudio() { if (pickable()) try { await loadAudio(await api.pickAudio()); } catch (e) { fail(e); } }
  function clear() {
    pause(); stopSolo(); reqV++; reqA++; seqV++; v.removeAttribute('src'); v.load();
    Object.assign(st, { video: null, audio: null, clips: [], t: 0, out: null, outUsed: false, target: null, result: null, ...FIRST }); auto = true; noVideo = false; pending = null;
    attach(); restart(); render(); changed();
  }

  // 저장 위치: 따로 고르지 않으면 앱 설정의 영상 저장 폴더
  async function refreshTarget() {
    if (!st.video || st.out && !st.outUsed) { drawOut(); return; } const p = st.video.path;
    try { const t = await cs.muxTarget(p, st.out); if (st.video && st.video.path === p) st.target = t.output; } catch (e) { st.target = null; }
    drawOut();
  }
  const base = p => p.split(/[\\/]/).pop(), folder = p => p.replace(/[\\/][^\\/]*$/, ''), audioName = p => base(p).replace(/\.mp4$/i, '_audio.mp4');
  const goal = () => st.out && !st.outUsed ? st.out : st.target; // 다음에 실제로 저장될 자리
  function drawOut() {
    const o = goal(), n = $('outName'), parts = o ? o.split(/[\\/]/) : [];
    n.textContent = o ? parts.slice(-2).join('\\') : '저장 위치 없음'; if (o) n.dataset.tt = o; else delete n.dataset.tt;
    $('outOpen').disabled = !o;
  }

  // 끌어다 놓기: 오디오 칸이나 오디오 파일이면 추가 오디오, 나머지 MP4는 영상
  const zone = e => e.target.closest && e.target.closest('#audioSec,#aLane') ? $('audioSec') : $('preview');
  const over = z => { for (const id of ['preview', 'audioSec']) $(id).toggleAttribute('data-over', $(id) === z); };
  const hasFiles = e => e.dataTransfer && [...e.dataTransfer.types].includes('Files');
  for (const t of ['dragenter', 'dragover']) addEventListener(t, e => { if (!hasFiles(e)) return; e.preventDefault(); e.dataTransfer.dropEffect = st.running ? 'none' : 'copy'; if (!st.running) over(zone(e)); });
  addEventListener('dragleave', e => { if (!e.relatedTarget) over(null); });
  addEventListener('drop', async e => {
    e.preventDefault(); over(null); if (!e.dataTransfer || !pickable()) return;
    const onAudio = zone(e) === $('audioSec'), files = [...e.dataTransfer.files];
    for (let i = 0; i < 60 && files.some(f => !cs.pathOf(f)); i++) await new Promise(r => setTimeout(r, 50)); // 실제 경로는 프로그램이 알려 준다
    let gotV = false, gotA = false;
    for (const f of files) {
      const p = cs.pathOf(f); if (!p) { csUi.toast('파일 경로를 확인하지 못했습니다.', 'bad'); continue; }
      const asVideo = /\.mp4$/i.test(p) && !onAudio;
      if (asVideo ? gotV : gotA) continue; if (asVideo) gotV = true; else gotA = true;
      await (asVideo ? loadVideo(p) : loadAudio(p));
    }
  });

  async function openRecent() {
    const pop = $('recentPop'), list = (await cs.getRecent(20).catch(() => [])).filter(r => r.kind === 'video' && /\.mp4$/i.test(r.path));
    pop.replaceChildren(...list.map(r => {
      const b = document.createElement('button'), n = document.createElement('span'), t = document.createElement('span'); b.type = 'button'; n.textContent = r.name; t.className = 'num'; t.textContent = (r.time || '').slice(5, 16);
      b.append(n, t); b.onclick = e => { closeRecent(!e.detail); if (pickable()) loadVideo(r.path); }; return b;
    }));
    if (!list.length) { const p = document.createElement('p'); p.textContent = '최근 MP4 없음'; pop.append(p); }
    pop.dataset.open = ''; $('recentBtn').setAttribute('aria-expanded', 'true');
  }
  /** back: 키보드로 닫았을 때만 단추로 초점을 돌려준다(마우스로 고른 뒤에는 Space가 재생이어야 함) */
  function closeRecent(back) { if (back && $('recentPop').contains(document.activeElement)) $('recentBtn').focus(); delete $('recentPop').dataset.open; $('recentBtn').setAttribute('aria-expanded', 'false'); }

  // ---------- 미리보기 소리 ----------
  let g = null;                // { ctx, orig, add, out }
  function graph() {
    if (g) return g;
    const ctx = new AudioContext(), orig = ctx.createGain(), add = ctx.createGain(), out = ctx.createGain();
    ctx.createMediaElementSource(v).connect(orig); ctx.createMediaElementSource(a).connect(add); orig.connect(out); add.connect(out);
    const limit = new DynamicsCompressorNode(ctx, { threshold: -0.5, ratio: 20, knee: 0, attack: 0.002, release: 0.05 }); out.connect(limit); limit.connect(ctx.destination); // 합성의 alimiter처럼 넘치는 소리만 누른다
    return g = { ctx, orig, add, out, limit };
  }
  /** 조각 안 x초 자리의 페이드 배율 */
  function fade(c, x) { const n = shown(c); return clamp(Math.min(c.fadeIn > 0 ? x / Math.min(c.fadeIn, n / 2) : 1, c.fadeOut > 0 ? (n - x) / Math.min(c.fadeOut, n / 2) : 1), 0, 1); }
  function gains() {
    if (!g) return; const c = clip(), x = c ? st.t - c.at : -1, on = !!c && x >= 0 && x < shown(c), m = mode(), set = (n, val) => n.gain.setTargetAtTime(val, g.ctx.currentTime, 0.004);
    set(g.orig, !st.hearOrig || m === 'mute' || (m === 'replace' && on) ? 0 : st.origVol / 100);
    if (st.solo) set(g.add, c ? c.vol / 100 * fade(c, a.currentTime - c.start) : 0);
    else set(g.add, st.hearAdd && on ? c.vol / 100 * fade(c, x) : 0);
  }
  const swallow = e => { if (e && e.name !== 'AbortError') fail(e); }; // 시작 전에 멈춘 것은 실패가 아니다
  // 추가 오디오를 영상 시각에 맞춘다: 크게 어긋나면 옮기고, 조금 어긋나면 속도로 따라잡는다
  let movedAt = 0;
  function sync() {
    const c = clip(); if (!c || !a.getAttribute('src')) return;
    const x = st.t - c.at, on = x >= 0 && x < shown(c), want = c.start + Math.max(0, x);
    if (!st.playing || !on) {
      if (!a.paused) a.pause();
      if (st.playing && x < 0 && x > -0.6 && !a.seeking && Math.abs(a.currentTime - c.start) > 0.005) a.currentTime = c.start; // 곧 나올 소리는 미리 자리를 잡아 둔다
      return;
    }
    const now = performance.now();
    if (a.paused) { if (Math.abs(a.currentTime - want) > 0.03) { a.currentTime = want; movedAt = now; } a.playbackRate = 1; a.play().catch(swallow); return; }
    if (a.seeking) return; const off = a.currentTime - want;
    if (Math.abs(off) > 0.12 && now - movedAt > 400) { a.currentTime = want + 0.02; movedAt = now; a.playbackRate = 1; }
    else a.playbackRate = Math.abs(off) > 0.015 ? clamp(1 - off * 0.8, 0.92, 1.08) : 1;
  }
  let raf = 0;
  function tick() {
    cancelAnimationFrame(raf); if (!st.playing && !st.solo) return;
    if (st.solo) { const c = clip(); if (!c || a.currentTime >= c.start + (c.end - c.start) - 0.01 || a.ended) { stopSolo(); return; } }
    else { if (!v.seeking && pending === null) st.t = Math.min(v.currentTime, dur()); if (v.ended || (st.until !== null && st.t >= st.until)) { pause(); return; } sync(); }
    gains(); drawTime(); raf = requestAnimationFrame(tick);
  }
  v.addEventListener('timeupdate', () => { if (st.playing) tick(); }); // 창이 가려져 화면 그리기가 멈춰도 소리는 맞춘다
  async function play(until) {
    if (!st.video || noVideo || st.playing) return; stopSolo();
    if (st.t >= dur() - 0.05) seek(0);
    st.until = until === undefined ? null : until; st.playing = true;
    try { await graph().ctx.resume(); } catch (e) { }
    if (!st.playing) return; gains(); sync(); drawPlay(); v.play().catch(e => { if (e && e.name !== 'AbortError') { pause(); fail(e); } }); tick();
  }
  function pause() { if (st.playing) { st.playing = false; st.until = null; v.pause(); a.pause(); a.playbackRate = 1; if (!v.seeking && pending === null) st.t = Math.min(v.currentTime, dur()); } drawPlay(); drawTime(); }
  async function solo() {
    const c = clip(); if (st.solo) { stopSolo(); return; } if (!c || !a.getAttribute('src')) return; pause(); st.solo = true; drawPlay();
    try { await graph().ctx.resume(); } catch (e) { }
    if (!st.solo) return; a.playbackRate = 1; a.currentTime = c.start; await new Promise(r => { if (!a.seeking) r(); else { a.addEventListener('seeked', r, { once: true }); setTimeout(r, 1500); } });
    if (!st.solo) return; gains(); a.play().catch(swallow); tick();
  }
  function stopSolo() { if (!st.solo) return; st.solo = false; a.pause(); drawPlay(); drawTime(); }

  let pending = null;          // 이동 중에 또 들어온 위치는 마지막 것만
  function seek(t) {
    if (!st.video) return; stopSolo(); st.t = clamp(t, 0, dur());
    if (!noVideo) { if (v.seeking || v.readyState < 1) pending = st.t; else v.currentTime = st.t; }
    if (st.playing) { gains(); sync(); } drawTime();
  }
  const flush = () => { if (pending !== null) { const t = pending; pending = null; v.currentTime = t; } };
  v.addEventListener('seeked', flush); v.addEventListener('loadedmetadata', flush);
  v.addEventListener('error', () => { if (!v.getAttribute('src')) return; noVideo = true; pause(); render(); });

  // ---------- 그리기 ----------
  function css(name) { return getComputedStyle(document.documentElement).getPropertyValue(name).trim(); }
  function canvas(id) {
    const c = $(id), w = c.clientWidth, h = c.clientHeight, k = Math.min(2, devicePixelRatio || 1); if (!w || !h) return null;
    c.width = Math.round(w * k); c.height = Math.round(h * k); const x = c.getContext('2d'); x.scale(k, k); return { x, w, h };
  }
  function wave(id, peaks, color, from, to, top) {
    const c = canvas(id); if (!c || !peaks || !peaks.length) return;
    const n = Math.max(1, Math.floor(c.w / 3)), i0 = from * peaks.length, i1 = to * peaks.length; c.x.fillStyle = color;
    for (let i = 0; i < n; i++) {
      let m = 0; const s = Math.floor(i0 + (i1 - i0) * i / n), e = Math.max(s + 1, Math.ceil(i0 + (i1 - i0) * (i + 1) / n)); for (let k = s; k < e && k < peaks.length; k++) if (peaks[k] > m) m = peaks[k];
      const h = Math.max(1.5, m / top * (c.h - 4)); c.x.fillRect(i * c.w / n, (c.h - h) / 2, 2, h);
    }
  }
  const topOf = p => { let m = 24; if (p) for (const x of p) if (x > m) m = x; return m; }; // 작은 소리도 보이게 그 파일에서 가장 큰 값에 맞춘다
  function drawWaves() {
    if (st.video) wave('origWave', st.video.peaks, 'rgba(242,242,242,.55)', 0, 1, topOf(st.video.peaks));
    const c = clip(); if (!c || !st.audio) return; const top = topOf(st.audio.peaks), D = st.audio.dur;
    wave('fullWave', st.audio.peaks, css('--fg-2'), 0, 1, top);
    wave('clipWave', st.audio.peaks, '#e6f3fc', c.start / D, (c.start + shown(c)) / D, top);
  }
  // 썸네일: 숨은 영상을 띄엄띄엄 옮겨 한 장씩 그린다
  let filmShots = [];
  async function film(my) {
    filmShots = []; drawFilm(); const src = st.video, t = document.createElement('video'); t.muted = true; t.preload = 'auto'; t.src = src.url;
    const wait = (name, ms) => new Promise(r => { t.addEventListener(name, r, { once: true }); t.addEventListener('error', r, { once: true }); setTimeout(r, ms); });
    await wait('loadeddata', 8000); const n = 10;
    for (let i = 0; i < n && my === seqV && t.videoWidth; i++) {
      const p = wait('seeked', 4000), f = new Promise(r => { t.requestVideoFrameCallback(r); }); t.currentTime = src.dur * (i + 0.5) / n; await p; await Promise.race([f, new Promise(r => setTimeout(r, 200))]); if (my !== seqV) break; // 이동이 끝나도 그림은 조금 늦게 바뀐다
      const c = document.createElement('canvas'); c.height = 100; c.width = Math.max(1, Math.round(100 * t.videoWidth / t.videoHeight)); c.getContext('2d').drawImage(t, 0, 0, c.width, c.height); filmShots.push(c); drawFilm();
    }
    t.removeAttribute('src'); t.load();
  }
  function drawFilm() {
    const c = canvas('film'); if (!c || !filmShots.length) return; const n = 10, w = c.w / n;
    filmShots.forEach((s, i) => { const k = Math.max(w / s.width, c.h / s.height), sw = w / k, sh = c.h / k; c.x.globalAlpha = .75; c.x.drawImage(s, (s.width - sw) / 2, (s.height - sh) / 2, sw, sh, i * w, 0, w - 1, c.h); });
  }
  function drawRuler() {
    const r = $('ruler'), D = dur(), w = r.clientWidth; r.replaceChildren(); if (!D || !w) return;
    const big = [.1, .2, .5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600, 7200].find(s => s / D * w >= 64) || 14400, sub = big / 5, box = document.createDocumentFragment();
    for (let i = 0; i * sub <= D + 1e-6; i++) {
      const t = i * sub, x = t / D * w, maj = i % 5 === 0, k = document.createElement('i'); k.className = 'tick' + (maj ? ' maj' : ''); k.style.left = x + 'px'; box.append(k);
      if (maj && x < w - 18) { const l = document.createElement('span'); l.className = 'tick-l'; l.textContent = big < 1 ? fmt(t) : fmt(t).slice(0, -3); l.style.left = Math.max(16, x) + 'px'; box.append(l); }
    }
    r.append(box);
  }
  const pct = x => (x * 100) + '%';
  function drawTime() {
    const D = dur(); $('tc').firstChild.nodeValue = fmt(st.t) + ' '; $('head').hidden = !D;
    if (D) $('head').style.left = ($('ruler').offsetLeft + st.t / D * $('ruler').clientWidth) + 'px';
    const p = $('trimPos'); p.hidden = !(st.solo || st.playing && !a.paused) || !st.audio; if (!p.hidden) p.style.left = pct(clamp(a.currentTime / st.audio.dur, 0, 1));
  }
  function drawPlay() {
    const on = st.playing; $('playText').textContent = on ? '일시정지' : '재생'; $('play').setAttribute('aria-label', on ? '일시정지' : '재생'); $('playIcon').setAttribute('d', on ? 'M7 5h3.6v14H7zM13.4 5H17v14h-3.6z' : 'M7 4.5v15l12-7.5z');
    $('solo').textContent = st.solo ? '정지' : st.audio && st.audio.ready === false ? '준비 중' : '미리듣기';
  }
  const put = (id, val) => { const e = $(id); if (document.activeElement !== e || e.dataset.edit !== '1') e.value = val; };
  function render() {
    const V = st.video, A = st.audio, c = clip(), D = dur(), len = shown(c), over = cutOff(c), m = mode(), busy = st.running;
    $('meta').textContent = V ? `${V.name} · ${V.w}×${V.h} · ${fmt(D)}` : 'MP4 없음'; if (V) $('meta').dataset.tt = V.path; else delete $('meta').dataset.tt;
    const badge = $('origBadge'); badge.hidden = !V; if (V) { badge.textContent = V.hasAudio ? '원본 소리 있음' : '원본 소리 없음'; badge.className = 'badge ' + (V.hasAudio ? 'ok' : 'warn'); }
    $('dropVideo').hidden = !!V; v.hidden = !V || noVideo; $('noPreview').hidden = !V || !noVideo;
    $('tc').lastChild.textContent = '/ ' + fmt(D); $('vDur').textContent = fmt(D); $('cDur').textContent = fmt(len);
    // 자르기
    $('audioBtn').textContent = A ? '변경' : '불러오기'; $('audioDel').hidden = !A; $('dropAudio').hidden = !!A; $('audioBox').hidden = !A; $('aWait').hidden = !A || !!A.peaks;
    if (A) { $('aName').textContent = A.name; $('aName').dataset.tt = A.path; $('aTotal').textContent = fmt(A.dur); }
    put('aStart', c ? fmt(c.start) : ''); put('aEnd', c ? fmt(c.end) : ''); put('at', c ? fmt(c.at) : '');
    if (c) {
      const l = c.start / A.dur, r = c.end / A.dur;
      $('dimL').style.cssText = `left:0;width:${pct(l)}`; $('dimR').style.cssText = `left:${pct(r)};right:0`; $('sel').style.cssText = `left:${pct(l)};width:${pct(r - l)}`;
      $('trimL').style.left = pct(l); $('trimR').style.left = pct(r); $('trimCut').hidden = !over; if (over) $('trimCut').style.cssText = `left:${pct((c.start + len) / A.dur)};width:${pct((c.end - c.start - len) / A.dur)}`;
      for (const [id, val, min, max] of [['trimL', c.start, 0, c.end - MIN], ['trimR', c.end, c.start + MIN, A.dur], ['clip', c.at, 0, Math.max(0, D - MIN)]]) { const e = $(id); e.setAttribute('aria-valuemin', min.toFixed(2)); e.setAttribute('aria-valuemax', max.toFixed(2)); e.setAttribute('aria-valuenow', val.toFixed(2)); e.setAttribute('aria-valuetext', fmt(val)); }
    }
    // 배치
    const on = !!(V && c); $('clip').hidden = !on; $('clipCut').hidden = !over; $('mask').hidden = !(on && m === 'replace');
    if (on) {
      const e = $('clip'); e.style.left = pct(c.at / D); e.style.width = pct(len / D); e.classList.toggle('tight', len / D * $('aLane').clientWidth < 44);
      $('clipName').textContent = `${A.name} (${fmt(c.start)} ~ ${fmt(c.start + len)})`; $('mask').style.left = pct(c.at / D); $('mask').style.width = pct(len / D);
    }
    const s = $('sum'); s.replaceChildren(); if (on) { const x = document.createElement('span'); x.className = 'x'; x.textContent = `삽입 ${fmt(c.at)} · 길이 ${fmt(len)} (끝 ${fmt(c.at + len)})` + (over ? ' · ' : ''); s.append(x); if (over) { const b = document.createElement('b'); b.textContent = '영상 끝에서 자동 자름'; s.append(b); } }
    // 소리
    for (const b of $('mode').children) { b.setAttribute('aria-pressed', String(b.dataset.mode === m)); b.disabled = busy || !!V && !V.hasAudio && b.dataset.mode !== 'mute'; }
    const noOrig = m === 'mute'; $('origRow').setAttribute('aria-disabled', String(noOrig)); $('origVol').disabled = noOrig || busy; $('origVol').value = st.origVol; $('origVolN').textContent = st.origVol + '%';
    $('addVol').value = c ? c.vol : 100; $('addVolN').textContent = (c ? c.vol : 100) + '%'; for (const k of ['fadeIn', 'fadeOut']) $(k).value = String(c ? c[k] : 0);
    // 켜고 끄기
    const off = (list, x) => list.forEach(id => { $(id).disabled = x; });
    off(['toStart', 'back', 'play', 'fwd'], !V || noVideo); off(['toAt'], !on || noVideo); off(['playClip'], !on || noVideo || !A.ready); off(['placeHere', 'atNow'], !on || busy); off(['at', 'aStart', 'aEnd', 'addVol', 'fadeIn', 'fadeOut'], !c || busy); off(['solo'], !c || !A.ready);
    off(['hearOrig'], !V || !V.hasAudio); off(['hearAdd'], !c); off(['videoBtn', 'audioBtn', 'audioDel', 'recentBtn', 'saveBtn'], busy); $('saveBtn').disabled = busy || !V; $('reset').disabled = busy || !(V || A);
    $('hearOrig').setAttribute('aria-pressed', String(st.hearOrig)); $('hearAdd').setAttribute('aria-pressed', String(st.hearAdd));
    $('run').disabled = busy || !on || st.ff !== true; $('run').textContent = busy ? '합성 중' : '합성 내보내기'; $('stop').hidden = !busy;
    $('barFold').classList.toggle('on', busy); $('doneFold').classList.toggle('on', !!st.result && !busy); $('ffFold').classList.toggle('on', st.ff === false);
    $('undo').disabled = busy || !past.length; $('redo').disabled = busy || !next.length;
    drawRuler(); drawWaves(); drawFilm(); drawOut(); drawPlay(); drawTime(); gains();
  }

  // ---------- 바꾸기 ----------
  function setStart(t) { const c = clip(); auto = false; c.start = round(clamp(t, 0, c.end - MIN)); }
  function setEnd(t) { const c = clip(); auto = false; c.end = round(clamp(t, c.start + MIN, st.audio.dur)); }
  function setAt(t) { const c = clip(); auto = false; c.at = round(clamp(t, 0, Math.max(0, dur() - MIN))); }
  function edit(fn) { if (!clip() || st.running) return; stopSolo(); fn(); render(); commit(); }
  // 끌기: 움직이는 동안 그리기만 하고 놓을 때 실행 취소 기록에 한 번 남긴다
  function drag(e, move, end) {
    if (e.button || st.running) return; e.preventDefault(); const el = e.currentTarget, x0 = e.clientX; el.setPointerCapture(e.pointerId); el.focus({ preventScroll: true }); let gone = false;
    const mv = ev => { if (!clip() || !gone && Math.abs(ev.clientX - x0) < 2) return; gone = true; move(ev.clientX - x0, ev); };
    const up = () => { el.removeEventListener('pointermove', mv); el.removeEventListener('pointerup', up); el.removeEventListener('pointercancel', up); if (end) end(gone); };
    el.addEventListener('pointermove', mv); el.addEventListener('pointerup', up); el.addEventListener('pointercancel', up);
  }
  $('clip').addEventListener('pointerdown', e => {
    const c = clip(), D = dur(), k = D / $('aLane').clientWidth, h = e.target.dataset.h, s = { ...c }, vis = shown(c); stopSolo();
    drag(e, dx => {
      const d = dx * k;
      if (h === 'l') { const x = clamp(d, -Math.min(s.start, s.at), vis - MIN); setStart(s.start + x); setAt(s.at + x); }
      else if (h === 'r') setEnd(Math.min(s.start + vis + d, s.start + D - s.at));
      else setAt(s.at + d);
      render();
    }, commit);
  });
  for (const id of ['trimL', 'trimR', 'sel']) $(id).addEventListener('pointerdown', e => {
    const k = st.audio.dur / $('trim').clientWidth, s = { ...clip() }; stopSolo();
    drag(e, dx => {
      const d = dx * k;
      if (id === 'trimL') setStart(s.start + d); else if (id === 'trimR') setEnd(s.end + d);
      else { const x = clamp(d, -s.start, st.audio.dur - s.end), c = clip(); auto = false; c.start = round(s.start + x); c.end = round(s.end + x); }
      render();
    }, commit);
  });
  // 손잡이·조각에 초점이 있을 때 방향키: 0.01초, Shift 0.1초
  for (const [id, get, set] of [['trimL', () => clip().start, setStart], ['trimR', () => clip().end, setEnd], ['clip', () => clip().at, setAt]]) $(id).addEventListener('keydown', e => {
    const d = { ArrowLeft: -1, ArrowDown: -1, ArrowRight: 1, ArrowUp: 1 }[e.key]; if (!d || e.ctrlKey || e.altKey) return; e.preventDefault(); e.stopPropagation(); edit(() => set(get() + d * (e.shiftKey ? .1 : .01)));
  });
  $('clip').addEventListener('keydown', e => { if (e.key === 'Delete' && !e.ctrlKey && !e.altKey && !e.shiftKey) { e.preventDefault(); e.stopPropagation(); removeAudio(); } });
  for (const id of ['ruler', 'vLane', 'aLane']) $(id).addEventListener('pointerdown', e => {
    if (!st.video || noVideo || e.button || id === 'aLane' && e.target !== $('aLane')) return; const el = $(id), r = el.getBoundingClientRect(), to = ev => seek((ev.clientX - r.left) / r.width * dur());
    el.setPointerCapture(e.pointerId); to(e); const up = () => { el.removeEventListener('pointermove', to); el.removeEventListener('pointerup', up); el.removeEventListener('pointercancel', up); };
    el.addEventListener('pointermove', to); el.addEventListener('pointerup', up); el.addEventListener('pointercancel', up);
  });
  // 시간 입력 칸: Enter·초점 나감에 적용, Esc는 되돌림, 못 읽는 값은 원래 값으로
  // 시작을 끝보다 뒤로 적으면 길이를 지킨 채 구간을 옮긴다
  const moveStart = t => { const c = clip(); if (t > c.end - MIN) c.end = round(Math.min(st.audio.dur, t + c.end - c.start)); setStart(t); };
  for (const [id, set] of [['aStart', moveStart], ['aEnd', setEnd], ['at', setAt]]) {
    const e = $(id); e.addEventListener('focus', () => { e.dataset.edit = '1'; e.select(); });
    const apply = keep => { e.dataset.edit = ''; const t = parse(e.value); if (keep && t !== null && clip() && fmt(t) !== e.dataset.was) edit(() => set(t)); else render(); };
    e.addEventListener('focusin', () => { e.dataset.was = e.value; }); e.addEventListener('blur', () => apply(true));
    e.addEventListener('keydown', k => { if (k.key === 'Enter' && !k.isComposing) { apply(true); e.dataset.edit = '1'; e.dataset.was = e.value = $(id).value; render(); refill(e); } else if (k.key === 'Escape') { apply(false); refill(e); } });
  }
  function refill(e) { const c = clip(); if (c) e.value = e.dataset.was = fmt({ aStart: c.start, aEnd: c.end, at: c.at }[e.id]); e.select(); }
  for (const b of $('mode').children) b.onclick = () => { st.mode = b.dataset.mode; render(); commit(); };
  $('origVol').oninput = e => { st.origVol = +e.target.value; $('origVolN').textContent = st.origVol + '%'; gains(); };
  $('addVol').oninput = e => { const c = clip(); if (c) { c.vol = +e.target.value; $('addVolN').textContent = c.vol + '%'; gains(); } };
  $('origVol').onchange = $('addVol').onchange = commit;
  for (const k of ['fadeIn', 'fadeOut']) $(k).onchange = e => edit(() => { clip()[k] = +e.target.value; });

  // ---------- 단추 ----------
  $('videoBtn').onclick = $('dropVideo').onclick = pickVideo; $('audioBtn').onclick = $('dropAudio').onclick = pickAudio;
  $('audioDel').onclick = e => { removeAudio(); if (!e.detail) $('dropAudio').focus(); }; // 키보드로 눌렀으면 사라진 단추 대신 그 자리의 불러오기로
  $('recentBtn').onclick = () => 'open' in $('recentPop').dataset ? closeRecent() : openRecent();
  addEventListener('pointerdown', e => { if (!e.target.closest('#recentPop,#recentBtn')) closeRecent(); });
  $('reset').onclick = () => { if (!st.audio || confirm('불러온 파일과 편집 내용을 초기화할까요?')) clear(); };
  $('play').onclick = () => st.playing ? pause() : play(); $('toStart').onclick = () => seek(0); $('back').onclick = () => seek(st.t - .1); $('fwd').onclick = () => seek(st.t + .1); $('toAt').onclick = () => seek(clip().at);
  $('placeHere').onclick = $('atNow').onclick = () => edit(() => setAt(st.t));
  $('playClip').onclick = () => { const c = clip(); pause(); seek(c.at); play(c.at + shown(c)); };
  $('solo').onclick = solo;
  $('hearOrig').onclick = () => { st.hearOrig = !st.hearOrig; render(); }; $('hearAdd').onclick = () => { st.hearAdd = !st.hearAdd; render(); };
  $('undo').onclick = () => step(past, next); $('redo').onclick = () => step(next, past);
  $('saveBtn').onclick = async () => {
    const now = goal() || ''; try { const o = await api.chooseOutput({ name: now ? base(now) : audioName(st.video.path), dir: folder(now) }); if (o) { st.out = o; st.outUsed = false; drawOut(); } } catch (e) { fail(e); }
  };
  $('outOpen').onclick = () => { const d = folder(goal() || ''); cs.showInFolder(/^[a-z]:$/i.test(d) ? d + '\\' : d).then(ok => { if (!ok) csUi.toast('폴더를 찾을 수 없습니다.', 'bad'); }, fail); };
  $('show').onclick = () => st.result && api.showOutput(st.result); $('open').onclick = () => st.result && api.openExportFile(st.result).catch(fail);
  $('copy').onclick = () => st.result && cs.copyFileToClipboard(st.result).then(() => csUi.toast('파일을 복사했습니다.', 'ok'), fail);
  $('ffBtn').onclick = () => cs.openWindow('settings'); $('stop').onclick = () => cs.cancelJob('mux');
  addEventListener('click', e => { if (e.detail && e.target.closest) { const b = e.target.closest('button'); if (b) b.blur(); } }); // 마우스로 누른 단추에 초점이 남으면 Space가 재생 대신 그 단추를 다시 누른다
  addEventListener('keydown', e => {
    if (e.key === 'Escape') { closeRecent(true); return; }
    const field = e.target.matches && e.target.matches('input:not([type=range]),textarea'), k = e.key.toLowerCase();
    if (e.ctrlKey && !e.altKey && !field && (k === 'z' || k === 'y')) { e.preventDefault(); k === 'y' || e.shiftKey ? step(next, past) : step(past, next); return; }
    if (field || e.ctrlKey || e.altKey || e.metaKey || e.target.matches && e.target.matches('input,select,button,summary,pre')) return;
    if (e.key === ' ') { e.preventDefault(); st.playing ? pause() : play(); }
    else if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') { e.preventDefault(); seek(st.t + (e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 1 : .1)); }
    else if (e.key === 'Home') seek(0); else if (e.key === 'End') seek(dur());
  });

  // ---------- 합성 ----------
  const log = s => { const p = $('log'); p.textContent = (p.textContent + '\n' + s).slice(-5000); p.scrollTop = p.scrollHeight; };
  api.onProgress(line => { log(line); const m = /time=(\d+):(\d+):(\d+(?:\.\d+)?)/.exec(line); if (m && st.running && dur()) bar(clamp((+m[1] * 3600 + +m[2] * 60 + +m[3]) / dur(), 0, 1)); });
  function bar(x) { $('bar').style.width = pct(x); $('bar').parentNode.setAttribute('aria-valuenow', Math.round(x * 100)); }
  async function run() {
    const c = clip(); if (!st.video || !c || st.running) return; pause(); stopSolo();
    st.running = true; st.result = null; bar(0); $('log').textContent = '합성 중...'; render(); changed();
    try {
      const r = await api.mux({
        video: st.video.path, mode: mode(), origVolume: st.origVol / 100, output: st.out, unique: st.outUsed,
        clips: st.clips.map(x => ({ audio: st.audio.path, start: x.start, end: x.end, at: x.at, volume: x.vol / 100, fadeIn: x.fadeIn, fadeOut: x.fadeOut })),
      });
      if (!r.ok) throw new Error('합성하지 못했습니다. ' + String(r.detail || '').trim().split('\n').pop());
      st.result = r.output; st.outUsed = true; log('완료: ' + r.output + ' (' + r.seconds + '초)'); csUi.toast('저장됨 · ' + base(r.output), 'ok');
    } catch (e) { log((e.cancelled ? '취소: ' : '오류: ') + e.message); csUi.toast(e.message, e.cancelled ? null : 'bad'); }
    finally { st.running = false; render(); changed(); refreshTarget(); }
  }
  $('run').onclick = run;

  async function checkFf() {
    try { const r = await cs.ffmpegInfo(); st.ff = !!r.ok; $('status').textContent = r.ok ? `FFmpeg 연결됨 · ${r.where}` : 'FFmpeg 없음'; } catch (e) { st.ff = false; $('status').textContent = 'FFmpeg 확인 실패'; }
    render();
  }

  // ---------- 통합 창 연결(capstudio-ext.js) ----------
  // hasWork: 끄면 잃는 작업(고른 파일·합성 중) · leave: 다른 화면으로 갈 때 재생 멈춤 · enter: 앱 설정에서 바꾼 FFmpeg·저장 폴더를 다시 읽음
  window.csPage = {
    hasWork: () => !!(st.video || st.audio || st.running),
    leave: () => { pause(); stopSolo(); closeRecent(); csUi.hideTip(); },
    enter: () => { checkFf(); refreshTarget(); render(); },
    // 시험용
    state: () => ({ video: st.video && { ...st.video, peaks: st.video.peaks ? st.video.peaks.length : 0 }, audio: st.audio && { ...st.audio, peaks: st.audio.peaks ? st.audio.peaks.length : 0 }, clip: clip() && { ...clip() }, shown: shown(clip()), over: cutOff(clip()), mode: mode(), origVol: st.origVol, t: st.t, playing: st.playing, solo: st.solo, out: st.out, target: st.target, result: st.result, running: st.running, ff: st.ff, film: filmShots.length, undo: past.length, redo: next.length }),
    loadVideo, loadAudio, clear, seek, play, pause, graph, parse, fmt,
  };
  new ResizeObserver(() => render()).observe($('lanes'));
  syncUndo(); render(); checkFf(); changed();
})();
