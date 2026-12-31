// CapStudio 화면 ↔ 프로그램 연결.
// 원본 GIF Studio(Electron preload.cjs)의 window.gifStudioDesktop 16개 메서드를 같은 이름으로 만들고, 새 기능은 window.capStudio로 낸다.
// 호출은 fetch POST /__bridge/<이름> 한 가지: 본문 = [4바이트 길이][JSON 인자][파일 내용]. 프로그램이 보내는 알림은 chrome.webview 'message'.
// WebView2 밖(일반 브라우저)에서 열면 아무것도 만들지 않아 원본처럼 브라우저 방식으로 동작한다.
(function () {
  'use strict';
  // 통합 창 안에 든 화면(오디오 합성·앱 설정, iframe)은 바깥 편집기 화면의 연결을 같이 쓴다. 프로그램이 보내는 알림은 바깥 화면에만 오기 때문
  const outer = (() => { try { return window.parent !== window && window.parent.capStudio ? window.parent : null; } catch (e) { return null; } })();
  const wv = outer ? outer.chrome.webview : window.chrome && window.chrome.webview;
  // 편집기 첫 그리기 가림(editor-cui.css html:not(.cs-ready))을 푼다. 화면 끝 스크립트가 다 돈 뒤라 배치가 실패해도 가려진 채 남지 않고,
  // 일반 브라우저로 열어도 풀리게 아래 return보다 앞에 둔다. 풀기 직전에 새 스타일을 계산해 둬야(offsetWidth) 옛 색에서 바뀌는 전환이 안 보인다
  const reveal = () => requestAnimationFrame(() => { if (document.body) void document.body.offsetWidth; document.documentElement.classList.add('cs-ready'); });
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', reveal); else reveal();
  if (!wv) return;
  const enc = new TextEncoder();

  async function toBytes(data) {
    if (data == null) return null;
    if (data instanceof Blob) return new Uint8Array(await data.arrayBuffer());
    if (data instanceof ArrayBuffer) return new Uint8Array(data);
    if (ArrayBuffer.isView(data)) return new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
    throw new Error('보낼 수 없는 데이터 형식입니다.');
  }
  async function call(method, args, data) {
    const meta = enc.encode(JSON.stringify(args === undefined ? null : args));
    const head = new Uint8Array(4); new DataView(head.buffer).setInt32(0, meta.length, true);
    const bytes = await toBytes(data);
    const body = await new Blob(bytes ? [head, meta, bytes] : [head, meta]).arrayBuffer();
    const res = await fetch('/__bridge/' + method, { method: 'POST', body });
    const j = await res.json();
    if (!j.ok) { const e = new Error(j.error || '요청 실패'); e.cancelled = !!j.cancelled; throw e; }
    return j.value;
  }

  // ---- 프로그램이 보내는 알림 ----
  const listeners = new Map();
  function on(type, cb) {
    if (!listeners.has(type)) listeners.set(type, new Set());
    listeners.get(type).add(cb);
    return () => listeners.get(type).delete(cb);
  }
  // ---- 파일의 실제 경로: 끌어다 놓거나 고른 순간에 프로그램에 물어 미리 적어 둔다 (Electron webUtils.getPathForFile 대신) ----
  const paths = new WeakMap(); const waiting = new Map(); let seq = 0;
  function askPaths(fileList) {
    const files = Array.from(fileList || []).filter(f => f instanceof File && !paths.has(f));
    if (!files.length) return;
    const id = ++seq; waiting.set(id, files);
    try { wv.postMessageWithAdditionalObjects({ t: 'files', id }, files); } catch (e) { waiting.delete(id); }
  }
  document.addEventListener('drop', e => { if (e.dataTransfer) askPaths(e.dataTransfer.files); }, true);
  document.addEventListener('change', e => { const t = e.target; if (t && t.type === 'file') askPaths(t.files); }, true);
  wv.addEventListener('message', e => {
    const m = e.data; if (!m || typeof m !== 'object') return;
    if (m.t === 'filePaths') {
      const files = waiting.get(m.id); waiting.delete(m.id);
      if (files) files.forEach((f, i) => { if (m.paths[i]) paths.set(f, m.paths[i]); });
      return;
    }
    const set = listeners.get(m.t);
    if (set) for (const cb of Array.from(set)) { try { cb(m); } catch (err) { console.error(err); } }
  });

  // ---- 원본 16개 메서드 ----
  window.gifStudioDesktop = Object.freeze({
    probe: () => call('probe'),
    getExportFolders: () => call('getExportFolders'),
    pickExportFolder: kind => call('pickExportFolder', { kind }),
    clearExportFolder: kind => call('clearExportFolder', { kind }),
    saveExportFile: a => call('saveExportFile', { kind: a && a.kind, filename: a && a.filename }, a && a.bytes),
    sourcePath: file => paths.get(file) || '',
    prepareRestoredSource: a => call('prepareRestoredSource', { name: a && a.name }, a && a.bytes),
    saveMp4WithAudio: a => { const { videoBytes, ...rest } = a || {}; return call('saveMp4WithAudio', rest, videoBytes); },
    saveAllMp4WithAudio: a => { const { videoBytes, ...rest } = a || {}; return call('saveAllMp4WithAudio', rest, videoBytes); },
    pickVideo: () => call('pickVideo'),
    pickAudio: () => call('pickAudio'),
    chooseOutput: a => call('chooseOutput', a), // { name, dir } 없으면 원본 기본 이름
    mux: a => call('mux', a),
    showOutput: file => call('showOutput', { file }),
    openExportFile: file => call('openExportFile', { file }),
    onProgress: cb => on('muxProgress', m => { if ((m.view === 'mux') === !!outer) cb(m.line); }), // 편집기 MP4 저장과 오디오 합성의 진행 줄이 섞이지 않게
  });

  // ---- 새 기능 ----
  window.capStudio = Object.freeze({
    call, on,
    /** 파일에 실제 경로를 적어 둔다(프로그램이 만든 영상을 화면이 File로 다시 만들었을 때) */
    registerPath: (file, path) => { if (file instanceof File && path) paths.set(file, path); },
    pathOf: file => paths.get(file) || '',
    getInit: () => call('getInit'),
    getSettings: () => call('getSettings'),
    saveSettings: obj => call('saveSettings', obj),
    suspendHotkeys: on => call('suspendHotkeys', { on: !!on }).catch(() => {}),
    setAutoStart: on => call('setAutoStart', { on: !!on }),
    checkReadiness: () => call('checkReadiness'),
    installFfmpeg: () => call('installFfmpeg'),
    pickFfmpeg: () => call('pickFfmpeg'),
    cancelJob: id => call('cancelJob', { id }),
    startCapture: (mode, delay) => call('startCapture', { mode, delay: delay || 0 }),
    recapture: unsaved => call('recapture', { unsaved: !!unsaved }), // 편집 창의 [새 캡처]
    startRecord: kind => call('startRecord', { kind }),
    openWindow: (name, file) => call('openWindow', { name, file: file || null }),
    closeWindow: () => call('closeWindow'),
    getRecent: max => call('getRecent', { max: max || 5 }),
    openPath: file => call('openPath', { file }),
    showInFolder: file => call('showInFolder', { file }),
    pickFolder: kind => call('pickExportFolder', { kind }),
    openFolder: (kind, strict) => call('openFolder', { kind, strict: !!strict }), // 저장되는 폴더를 탐색기로 연다. 연결된 폴더를 못 써서 앱 폴더를 열면 { fallback: true }, strict면 그때 오류
    clearFolder: kind => call('clearExportFolder', { kind }),
    copyFileToClipboard: file => call('copyFileToClipboard', { file }),
    copyText: text => call('copyText', { text }),
    copyImageToClipboard: png => call('copyImageToClipboard', null, png),
    clipTyped: () => wv.postMessage({ t: 'typed' }), // 편집 창: 텍스트 칸에 글자를 침(아직 확정 전)
    clipEdited: late => wv.postMessage({ t: 'edit', late: !!late }), // 편집 창: 편집이 하나 끝남(그 뒤 다른 곳에서 복사했는지 프로그램이 가려낸다)
    autoCopyImage: png => call('autoCopyImage', null, png), // 편집 창 자동 복사. 편집 뒤 다른 곳에서 복사했으면 넣지 않고 false
    clipFlushed: id => wv.postMessage({ t: 'clipFlushed', id }), // clipFlush 알림(창을 벗어남·닫기 직전)에 대한 답
    pinImage: png => call('pinImage', null, png),
    saveCapture: (png, opt) => call('saveCapture', opt || {}, png),
    beginFrames: () => call('beginFrames'),
    putFrame: (id, index, png) => call('putFrame', { id, index }, png),
    endFrames: id => call('endFrames', { id }),
    exportGifFfmpeg: a => call('exportGifFfmpeg', a),
    cropVideo: a => call('cropVideo', a),
    ffmpegInfo: () => call('ffmpegInfo'),
    getWatermark: () => call('getWatermark'),
    saveWatermark: a => call('saveWatermark', a),
    previewWatermark: a => call('previewWatermark', a),
    pickLogoFile: () => call('pickLogoFile'),
    pickWatermarkFont: a => call('pickWatermarkFont', a),
    mediaInfo: path => call('mediaInfo', { path }), // 오디오 합성: 길이·크기·소리 유무·읽을 주소
    mediaPeaks: (path, slot) => call('mediaPeaks', { path, slot }), // 파형(base64, 한 칸 0~255)과 실제 소리 길이
    audioPreview: (path, duration) => call('audioPreview', { path, duration }), // 위치가 정확한 미리듣기 WAV
    muxTarget: (video, output) => call('muxTarget', { video, output }),
    update: a => call('update', a), // { act: state·check·download·cancel·later·ack·settings·file·apply, auto, proxy } → 업데이트 상태
    notify: name => wv.postMessage({ t: 'event', name }),
    viewChanged: name => wv.postMessage({ t: 'view', name }), // 통합 창에서 지금 보이는 화면
    workChanged: name => wv.postMessage({ t: 'work', name: name || null }), // 끄면 잃는 작업 이름(업데이트가 다시 시작을 막는 이유)
    log: msg => call('log', { msg: String(msg) }).catch(() => {}),
  });

  window.addEventListener('error', e => { window.capStudio.log('오류 ' + e.message + ' @' + (e.filename || '').split('/').pop() + ':' + e.lineno); });
  window.addEventListener('unhandledrejection', e => { window.capStudio.log('처리 안 된 거절 ' + (e.reason && e.reason.message || e.reason)); });
  if (outer) return; // 창의 준비 신호는 바깥 화면이 보낸다
  // 준비 신호는 글꼴·그림을 기다리지 않는다(인터넷이 막힌 PC에서 창이 늦게 뜨지 않게)
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', () => wv.postMessage({ t: 'ready' })); else wv.postMessage({ t: 'ready' });
})();
