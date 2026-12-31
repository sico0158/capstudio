// CapStudio 캡처 그림 편집 창(화면 이름 "편집").
// 도형은 벡터 목록(원본 이미지 픽셀 좌표)으로 들고 있다가 화면과 내보내기에서 같은 drawShape로 그린다.
// 모자이크·블러는 바탕을 고치지 않고 patch 조각으로 도형 목록에 넣어 다른 도형보다 먼저(아래에) 그린다. 바탕 캔버스(base)를 바꾸는 것은 자르기뿐이다.
// 편집이 하나 끝날 때마다(record·undo·redo) 합성한 그림을 클립보드에 자동으로 넣는다(아래 '자동 복사').
// 지우개와 자르기 '지우기'는 도형마다 지운 자리(s.erases)를 붙여 그릴 때 뺀다. 되돌리기는 명령(undo/redo 쌍) 목록으로 한다.
(function () {
  'use strict';

  const KEY = 'capstudio-annotate-v1';
  const TOOLS = ['select', 'rect', 'ellipse', 'arrow', 'highlight', 'pen', 'eraser', 'number', 'text', 'mosaic', 'blur', 'crop'];
  const WIDTHS = [2, 4, 6, 10];
  const SIZES = [16, 24, 36, 56];
  const ERASER = { 2: 12, 4: 24, 6: 40, 10: 64 }; // 두께 → 지우개 지름(이미지 px)
  const FILLS = ['none', 'white', 'black', 'color']; // 자르기 '지우기' 채움
  const CHECK = ['#1c1c1c', '#262626'];           // 투명한 자리 체커보드(화면에만, 내보내기에는 안 그림)
  const HANDLES = { nw: [0, 0], ne: [1, 0], se: [1, 1], sw: [0, 1], n: [0.5, 0], e: [1, 0.5], s: [0.5, 1], w: [0, 0.5] }; // 자르기 손잡이 자리(폭·높이 비율)
  const CURSORS = { nw: 'nwse-resize', se: 'nwse-resize', ne: 'nesw-resize', sw: 'nesw-resize', n: 'ns-resize', s: 'ns-resize', e: 'ew-resize', w: 'ew-resize', move: 'move' };
  const INK = 8;                                  // 알파가 이 값 이하면 눈에 안 보이는 찌꺼기로 보고 지워진 것으로 센다
  const FONT = 'Pretendard, "Malgun Gothic", sans-serif';
  const LINE = 1.25; // 텍스트 줄 높이(글자 크기 배수). .ted의 line-height와 같아야 한다
  const HISTORY_MAX = 200;
  const $ = id => document.getElementById(id);

  let api = window.capStudio;
  if (!window.capStudio) {
    // 개발 확인용 대역: 일반 브라우저에서 파일을 직접 열었을 때만 쓴다. 1280×720 무늬 이미지를 열고 복사·저장·핀은 알림만 뜬다
    const pattern = () => new Promise(resolve => {
      const c = document.createElement('canvas'); c.width = 1280; c.height = 720;
      const g = c.getContext('2d');
      for (let y = 0; y < 9; y++) for (let x = 0; x < 16; x++) { g.fillStyle = (x + y) % 2 ? '#d9dde3' : '#f4f5f7'; g.fillRect(x * 80, y * 80, 80, 80); }
      ['#e5484d', '#f5a524', '#30a46c', '#3e63dd'].forEach((col, i) => { g.fillStyle = col; g.fillRect(120 + i * 270, 120, 220, 140); });
      g.fillStyle = '#1c2024'; g.font = '500 44px ' + FONT; g.textBaseline = 'top';
      g.fillText('CapStudio 1280 × 720', 120, 330);
      g.font = '400 22px ' + FONT;
      for (let i = 0; i < 6; i++) g.fillText('개발 확인용 무늬 이미지 ' + (i + 1) + ' · The quick brown fox jumps over the lazy dog', 120, 420 + i * 40);
      c.toBlob(b => resolve(URL.createObjectURL(b)), 'image/png');
    });
    api = {
      getInit: async () => ({ image: await pattern(), path: null, name: '개발확인' }),
      copyImageToClipboard: async () => {}, autoCopyImage: async () => true, clipEdited: () => {}, clipTyped: () => {}, clipFlushed: () => {}, on: () => {}, recapture: async () => {},
      saveCapture: async (png, opt) => ({ output: 'C:/개발확인/' + ((opt && opt.name) || '개발확인.png') }),
      pinImage: async () => { window.csUi.toast('핀 고정됨'); },
      closeWindow: () => {},
    };
  }

  // ---- 상태 ----
  const S = { tool: 'rect', color: '#ff3b30', width: 4, fontSize: 24, fill: 'none' }; // localStorage에 남기는 값
  let base = null;            // 바탕 캔버스(원본 해상도). 자르기 남기기는 새 캔버스로 바꾸고 지우기는 그 자리만 비우거나 칠한다
  let baseRev = 0;            // base 내용·크기가 바뀔 때마다 증가(WebGL 텍스처 갱신 판별용)
  let initName = '캡처';
  const shapes = [];
  let selected = null;
  let action = null;          // 진행 중인 드래그: {kind:'draw'|'move'|'area'|'erase'|'crop'|'cropAdj', ...}
  let cropBox = null;         // 적용을 기다리는 자르기 영역 {x,y,w,h}
  let editor = null;          // 텍스트 입력 중: {el,x,y,color,fs}
  let pan = null, space = false, hoverHit = false, hoverCrop = '', mouse = null, busy = false, raf = 0;
  let suppressCtx = 0;        // 우클릭 패닝 직후 캔버스 밖(도구 줄 등)에서 떼어 올라오는 contextmenu 차단 시각
  let lastDpr = window.devicePixelRatio || 1;
  let renderMode = 'exact';   // 시험·진단용: exact · webgl-cas · webgl-pixel · canvas2d
  const view = { scale: 1, tx: 0, ty: 0, auto: true }; // 이미지 → 화면: 화면 = 이미지 * scale + (tx,ty)
  const undoStack = [], redoStack = [];

  const stage = $('stage'), cv = $('cv'), g = cv.getContext('2d');
  const measure = document.createElement('canvas').getContext('2d');
  const TILE = 512;
  const scratch = document.createElement('canvas'), sg = scratch.getContext('2d'); // 지운 자리가 있는 도형을 따로 그리는 보조 캔버스
  const probe = document.createElement('canvas'); probe.width = probe.height = TILE;
  const pg = probe.getContext('2d', { willReadFrequently: true });                   // 남은 픽셀이 있는지 읽어 보는 보조 캔버스
  const css = getComputedStyle(document.documentElement);
  const V = { page: css.getPropertyValue('--page').trim(), fg: css.getPropertyValue('--fg').trim(), border: css.getPropertyValue('--edge').trim(), focus: css.getPropertyValue('--focus').trim() };

  // ---- 작은 도우미 ----
  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  function mk(w, h) { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; }
  function norm(s) { return { x: Math.min(s.x0, s.x1), y: Math.min(s.y0, s.y1), w: Math.abs(s.x1 - s.x0), h: Math.abs(s.y1 - s.y0) }; }
  function hlWidth(w) { return w * 3 + 8; }
  function numRadius(fs) { return fs * 0.7; }
  function textFont(fs) { return '500 ' + fs + 'px ' + FONT; }
  function isLight(hex) {
    const n = parseInt(hex.slice(1), 16);
    return (0.299 * (n >> 16 & 255) + 0.587 * (n >> 8 & 255) + 0.114 * (n & 255)) > 150;
  }
  function segDist(p, a, b) {
    const dx = b[0] - a[0], dy = b[1] - a[1], l2 = dx * dx + dy * dy;
    const t = l2 ? clamp(((p.x - a[0]) * dx + (p.y - a[1]) * dy) / l2, 0, 1) : 0;
    return Math.hypot(p.x - (a[0] + dx * t), p.y - (a[1] + dy * t));
  }
  function fileName(p) { return String(p || '').split(/[\\/]/).pop(); }

  // ---- 도형 그리기(화면·내보내기 공용, 좌표는 이미지 픽셀) ----
  function tracePath(c, pts) { // c는 그리기 컨텍스트나 Path2D
    if (c.beginPath) c.beginPath();
    c.moveTo(pts[0][0], pts[0][1]);
    if (pts.length < 3) { const l = pts[pts.length - 1]; c.lineTo(l[0] + (pts.length === 1 ? 0.01 : 0), l[1]); return; }
    for (let i = 1; i < pts.length - 1; i++) c.quadraticCurveTo(pts[i][0], pts[i][1], (pts[i][0] + pts[i + 1][0]) / 2, (pts[i][1] + pts[i + 1][1]) / 2);
    const l = pts[pts.length - 1]; c.lineTo(l[0], l[1]);
  }
  function drawShape(c, s, n) {
    c.save();
    c.lineJoin = 'round'; c.lineCap = 'round'; c.strokeStyle = s.color; c.fillStyle = s.color; c.lineWidth = s.w || 1;
    switch (s.type) {
      case 'rect': { const r = norm(s); c.lineJoin = 'miter'; c.strokeRect(r.x, r.y, r.w, r.h); break; }
      case 'ellipse': { const r = norm(s); c.beginPath(); c.ellipse(r.x + r.w / 2, r.y + r.h / 2, r.w / 2, r.h / 2, 0, 0, Math.PI * 2); c.stroke(); break; }
      case 'arrow': {
        const dx = s.x1 - s.x0, dy = s.y1 - s.y0, len = Math.hypot(dx, dy) || 1, ux = dx / len, uy = dy / len;
        const head = Math.min(len, Math.max(12, s.w * 4)), half = head * 0.45;
        const bx = s.x1 - ux * head, by = s.y1 - uy * head;
        c.beginPath(); c.moveTo(s.x0, s.y0); c.lineTo(bx, by); c.stroke();
        c.beginPath(); c.moveTo(s.x1, s.y1); c.lineTo(bx - uy * half, by + ux * half); c.lineTo(bx + uy * half, by - ux * half); c.closePath(); c.fill();
        break;
      }
      case 'pen': tracePath(c, s.pts); c.stroke(); break;
      case 'highlight': c.globalAlpha = 0.4; c.lineWidth = hlWidth(s.w); c.lineCap = 'butt'; tracePath(c, s.pts); c.stroke(); break;
      case 'number': {
        const r = numRadius(s.fs);
        c.beginPath(); c.arc(s.x, s.y, r, 0, Math.PI * 2); c.fill();
        c.fillStyle = isLight(s.color) ? '#000000' : '#ffffff';
        c.font = textFont(Math.round(s.fs * (n > 9 ? 0.66 : 0.8))); c.textAlign = 'center'; c.textBaseline = 'middle';
        c.fillText(String(n), s.x, s.y + s.fs * 0.04);
        break;
      }
      case 'text': {
        c.font = textFont(s.fs); c.textAlign = 'left'; c.textBaseline = 'middle';
        const lh = s.fs * LINE;
        s.str.split('\n').forEach((ln, i) => c.fillText(ln, s.x, s.y + lh * (i + 0.5)));
        break;
      }
      case 'patch':
        c.imageSmoothingEnabled = s.kind !== 'mosaic'; c.imageSmoothingQuality = 'high';
        c.drawImage(s.img, s.x, s.y, s.w, s.h); break;
    }
    c.restore();
  }

  // ---- 지운 자리 ----
  // 지우개 한 획(또는 사각형) e = {pts,w} | {rect}. 도형은 s.erases에 {e,x,y}로 들고, 도형이 옮겨진 거리(s.ox,s.oy)를 더해 그려서 지운 자리가 도형을 따라간다
  function paintErase(c, e, x, y) {
    c.save(); c.translate(x, y); c.fillStyle = c.strokeStyle = '#000000';
    if (e.rect) c.fillRect(e.rect.x, e.rect.y, e.rect.w, e.rect.h);
    else {
      c.lineWidth = e.w; c.lineCap = 'round'; c.lineJoin = 'round';
      if (e.live) { tracePath(c, e.pts); c.stroke(); } // 그리는 중인 획은 점이 계속 늘어 담아 두지 않는다
      else { if (!e.path) { e.path = new Path2D(); tracePath(e.path, e.pts); } c.stroke(e.path); }
    }
    c.restore();
  }
  function paintMasked(c, s, n, live, area) { // 빈 캔버스에 도형 하나를 그리고 지운 자리를 뺀다. area(이미지 좌표)를 주면 거기 안 닿는 획은 건너뛴다
    drawShape(c, s, n);
    c.globalCompositeOperation = 'destination-out';
    for (const q of s.erases || []) {
      const x = (s.ox || 0) + q.x, y = (s.oy || 0) + q.y;
      if (!area || reaches(q.e, x, y, area)) paintErase(c, q.e, x, y);
    }
    if (live) paintErase(c, live, 0, 0);
    c.globalCompositeOperation = 'source-over';
  }
  /** 도형 하나 그리기. 지운 자리가 없으면 바로, 있으면 화면과 같은 배율의 보조 캔버스에서 빼고 옮겨 그린다(확대해도 안 흐려짐). live는 지금 문지르는 획 */
  function drawOne(c, s, n, live) {
    const b = paintBox(s), on = live && overlap(b, strokeBox(live));
    if (!on && !(s.erases && s.erases.length)) { drawShape(c, s, n); return; }
    const m = c.getTransform(); // 확대와 이동만 있다
    const x0 = Math.max(0, Math.floor(b.x * m.a + m.e)), y0 = Math.max(0, Math.floor(b.y * m.d + m.f));
    const w = Math.min(c.canvas.width, Math.ceil((b.x + b.w) * m.a + m.e)) - x0, h = Math.min(c.canvas.height, Math.ceil((b.y + b.h) * m.d + m.f)) - y0;
    if (w <= 0 || h <= 0) return;
    if (scratch.width < w || scratch.height < h) { const nw = Math.max(scratch.width, w), nh = Math.max(scratch.height, h); scratch.width = nw; scratch.height = nh; }
    sg.setTransform(1, 0, 0, 1, 0, 0); sg.clearRect(0, 0, w, h);
    sg.setTransform(m.a, 0, 0, m.d, m.e - x0, m.f - y0);
    sg.imageSmoothingEnabled = c.imageSmoothingEnabled; sg.imageSmoothingQuality = c.imageSmoothingQuality;
    paintMasked(sg, s, n, on ? live : null);
    c.save(); c.setTransform(1, 0, 0, 1, 0, 0); c.drawImage(scratch, 0, 0, w, h, x0, y0, w, h); c.restore();
  }
  /** 모자이크·블러 조각을 먼저, 그 위에 도형을 순서대로. 돌려주는 값은 번호 개수 */
  function drawAll(c, live) {
    for (const s of shapes) if (s.type === 'patch') drawOne(c, s, 0, live);
    let n = 0;
    for (const s of shapes) if (s.type !== 'patch') drawOne(c, s, s.type === 'number' ? ++n : 0, live);
    return n;
  }
  /** (x,y)만큼 옮긴 획 e가 area에 닿을 수 있는가: 이웃한 점 세 개씩의 사각형으로 넉넉하게 본다(곡선은 그 안을 못 벗어남) */
  function reaches(e, x, y, area) {
    const b = e.box || (e.box = strokeBox(e)), l = area.x - x, t = area.y - y, r = l + area.w, d = t + area.h;
    if (b.x >= r || b.y >= d || b.x + b.w <= l || b.y + b.h <= t) return false;
    if (e.rect || e.pts.length < 4) return true;
    const p = e.w / 2 + 2, q = e.pts;
    for (let i = 1; i < q.length - 1; i++) {
      const [ax, ay] = q[i - 1], [bx, by] = q[i], [cx, cy] = q[i + 1];
      if (Math.min(ax, bx, cx) - p < r && Math.max(ax, bx, cx) + p > l && Math.min(ay, by, cy) - p < d && Math.max(ay, by, cy) + p > t) return true;
    }
    return false;
  }
  /** box 안에 눈에 보이는 픽셀이 남아 있으면 그 자리 {x,y}, 없으면 null. only를 주면 그 획이 덮는 자리만 본다 */
  function hasInk(s, box, only) {
    const b = overlap(paintBox(s), box); if (!b) return null;
    const x0 = Math.floor(b.x), y0 = Math.floor(b.y), x1 = Math.ceil(b.x + b.w), y1 = Math.ceil(b.y + b.h);
    for (let y = y0; y < y1; y += TILE) for (let x = x0; x < x1; x += TILE) {
      const area = { x, y, w: Math.min(TILE, x1 - x), h: Math.min(TILE, y1 - y) };
      if (only && !reaches(only, 0, 0, area)) continue;
      // 속이 빈 큰 도형: 칸 가운데서 칸 반지름 안에 선이 없으면 빈 칸이라 그려 보지 않는다
      if ('x0' in s && !hitShape(s, { x: x + area.w / 2, y: y + area.h / 2 }, Math.hypot(area.w, area.h) / 2 + 2)) continue;
      pg.setTransform(1, 0, 0, 1, 0, 0); pg.clearRect(0, 0, TILE, TILE); pg.setTransform(1, 0, 0, 1, -x, -y);
      paintMasked(pg, s, 1, null, area);
      if (only) { pg.globalCompositeOperation = 'destination-in'; paintErase(pg, only, 0, 0); pg.globalCompositeOperation = 'source-over'; }
      const d = pg.getImageData(0, 0, area.w, area.h).data;
      for (let i = 3; i < d.length; i += 4) if (d[i] > INK) return { x: x + (i >> 2) % area.w, y: y + Math.floor((i >> 2) / area.w) };
    }
    return null;
  }
  /** 이미지 안(all)에 남은 픽셀이 있는가. 지난번에 찾은 자리 둘레부터 봐서, 거기 남아 있으면 전체를 훑지 않는다 */
  function remains(s, all) {
    const k = s.ink, near = k && overlap({ x: k.x + (s.ox || 0) - 16, y: k.y + (s.oy || 0) - 16, w: 32, h: 32 }, all);
    const at = (near && hasInk(s, near)) || hasInk(s, all);
    s.ink = at && { x: at.x - (s.ox || 0), y: at.y - (s.oy || 0) };
    return !!at;
  }
  function strokeBox(e) {
    if (e.rect) return e.rect;
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity; const p = e.w / 2 + 2;
    for (const q of e.pts) { x0 = Math.min(x0, q[0]); y0 = Math.min(y0, q[1]); x1 = Math.max(x1, q[0]); y1 = Math.max(y1, q[1]); }
    return { x: x0 - p, y: y0 - p, w: x1 - x0 + p * 2, h: y1 - y0 + p * 2 };
  }
  function overlap(a, b) { // 겹친 사각형, 없으면 null
    const x = Math.max(a.x, b.x), y = Math.max(a.y, b.y), w = Math.min(a.x + a.w, b.x + b.w) - x, h = Math.min(a.y + a.h, b.y + b.h) - y;
    return w > 0 && h > 0 ? { x, y, w, h } : null;
  }
  /** 실제로 칠해지는 범위: 화살촉과 글자 획은 bbox보다 조금 넘친다 */
  function paintBox(s) {
    const b = bbox(s), p = s.type === 'arrow' ? Math.max(12, s.w * 4) * 0.45 + 1 : s.type === 'text' ? s.fs * 0.3 : s.type === 'patch' ? 0 : 1;
    return { x: b.x - p, y: b.y - p, w: b.w + p * 2, h: b.h + p * 2 };
  }
  function bbox(s) {
    switch (s.type) {
      case 'rect': case 'ellipse': case 'arrow': { const r = norm(s), p = s.w / 2; return { x: r.x - p, y: r.y - p, w: r.w + p * 2, h: r.h + p * 2 }; }
      case 'pen': case 'highlight': {
        let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
        for (const p of s.pts) { x0 = Math.min(x0, p[0]); y0 = Math.min(y0, p[1]); x1 = Math.max(x1, p[0]); y1 = Math.max(y1, p[1]); }
        const p = (s.type === 'pen' ? s.w : hlWidth(s.w)) / 2;
        return { x: x0 - p, y: y0 - p, w: x1 - x0 + p * 2, h: y1 - y0 + p * 2 };
      }
      case 'number': { const r = numRadius(s.fs); return { x: s.x - r, y: s.y - r, w: r * 2, h: r * 2 }; }
      case 'text': {
        measure.font = textFont(s.fs);
        const lines = s.str.split('\n'); let w = 0;
        for (const ln of lines) w = Math.max(w, measure.measureText(ln).width);
        return { x: s.x, y: s.y, w, h: lines.length * s.fs * LINE };
      }
      case 'patch': return { x: s.x, y: s.y, w: s.w, h: s.h };
    }
    return { x: 0, y: 0, w: 0, h: 0 };
  }
  function hit(s, p, tol) { // 모자이크·블러 조각은 선택 대상이 아니다. 지운 자리가 있으면 누른 곳 둘레에 남은 픽셀이 있어야 맞은 것으로 본다
    return hitShape(s, p, tol) && (!(s.erases && s.erases.length) || !!hasInk(s, { x: p.x - tol, y: p.y - tol, w: tol * 2, h: tol * 2 }));
  }
  function hitShape(s, p, tol) {
    switch (s.type) {
      case 'rect': {
        const r = norm(s), o = tol + s.w / 2;
        if (p.x < r.x - o || p.x > r.x + r.w + o || p.y < r.y - o || p.y > r.y + r.h + o) return false;
        if (r.w <= o * 2 || r.h <= o * 2) return true;
        return !(p.x > r.x + o && p.x < r.x + r.w - o && p.y > r.y + o && p.y < r.y + r.h - o);
      }
      case 'ellipse': {
        const r = norm(s), rx = Math.max(r.w / 2, 0.5), ry = Math.max(r.h / 2, 0.5), o = tol + s.w / 2;
        const d = Math.hypot((p.x - (r.x + rx)) / rx, (p.y - (r.y + ry)) / ry);
        if (Math.min(rx, ry) <= o) return d <= 1 + o / Math.min(rx, ry);
        return Math.abs(d - 1) * Math.min(rx, ry) <= o;
      }
      case 'arrow': return segDist(p, [s.x0, s.y0], [s.x1, s.y1]) <= tol + Math.max(s.w / 2, Math.max(12, s.w * 4) * 0.45);
      case 'pen': case 'highlight': {
        const o = tol + (s.type === 'pen' ? s.w : hlWidth(s.w)) / 2;
        if (s.pts.length === 1) return Math.hypot(p.x - s.pts[0][0], p.y - s.pts[0][1]) <= o;
        for (let i = 1; i < s.pts.length; i++) if (segDist(p, s.pts[i - 1], s.pts[i]) <= o) return true;
        return false;
      }
      case 'number': return Math.hypot(p.x - s.x, p.y - s.y) <= numRadius(s.fs) + tol;
      case 'text': { const b = bbox(s); return p.x >= b.x - tol && p.x <= b.x + b.w + tol && p.y >= b.y - tol && p.y <= b.y + b.h + tol; }
    }
    return false;
  }
  function hitTop(p) {
    const tol = 6 / view.scale;
    for (let i = shapes.length - 1; i >= 0; i--) if (hit(shapes[i], p, tol)) return shapes[i];
    return null;
  }
  function translate(s, dx, dy) {
    if (s.pts) for (const p of s.pts) { p[0] += dx; p[1] += dy; }
    else if ('x0' in s) { s.x0 += dx; s.y0 += dy; s.x1 += dx; s.y1 += dy; }
    else { s.x += dx; s.y += dy; }
    s.ox = (s.ox || 0) + dx; s.oy = (s.oy || 0) + dy; // 지운 자리도 같이 옮긴다
  }
  function geom(s) {
    const o = { ox: s.ox || 0, oy: s.oy || 0 };
    if (s.pts) return { ...o, pts: s.pts.map(p => [p[0], p[1]]) };
    if ('x0' in s) return { ...o, x0: s.x0, y0: s.y0, x1: s.x1, y1: s.y1 };
    return { ...o, x: s.x, y: s.y };
  }
  function setGeom(s, v) { Object.assign(s, v, v.pts ? { pts: v.pts.map(p => [p[0], p[1]]) } : null); }

  // ---- 되돌리기·다시 실행 ----
  function record(cmd) { // 이미 적용한 일을 기록
    undoStack.push(cmd); if (undoStack.length > HISTORY_MAX) undoStack.shift();
    redoStack.length = 0; edited(); changed();
  }
  function commit(cmd) { cmd.redo(); record(cmd); }
  function undo() {
    commitText(); cancelAction(); cropBox = null;
    const c = undoStack.pop(); if (!c) { changed(); return; }
    c.undo(); redoStack.push(c); edited(); changed();
  }
  function redo() {
    commitText(); cancelAction(); cropBox = null;
    const c = redoStack.pop(); if (!c) { changed(); return; }
    c.redo(); undoStack.push(c); edited(); changed();
  }
  function changed() {
    if (selected && !shapes.includes(selected)) selected = null;
    updateUi(); requestRender();
  }
  function addShape(s) {
    commit({ redo() { shapes.push(s); }, undo() { const i = shapes.indexOf(s); if (i >= 0) shapes.splice(i, 1); } });
  }
  function removeShape(s) {
    const i = shapes.indexOf(s); if (i < 0) return;
    commit({ redo() { const k = shapes.indexOf(s); if (k >= 0) shapes.splice(k, 1); }, undo() { shapes.splice(Math.min(i, shapes.length), 0, s); } });
  }
  function modify(s, props) { // 선택한 도형의 색·두께·글자 크기 바꾸기
    const before = {}; let same = true;
    for (const k in props) { if (!(k in s)) continue; before[k] = s[k]; if (s[k] !== props[k]) same = false; }
    if (same) return;
    const after = {}; for (const k in before) after[k] = props[k];
    // 지우고 조금 남은 도형이 얇아지거나 작아져 다 사라지면 같은 단계에서 뺀다
    let gone = false;
    if (s.erases && s.erases.length) { Object.assign(s, after); gone = !hasInk(s, paintBox(s)); Object.assign(s, before); }
    const list = shapes.slice(), rest = gone ? list.filter(x => x !== s) : list;
    commit({ redo() { Object.assign(s, after); setShapes(rest); }, undo() { Object.assign(s, before); setShapes(list); } });
  }
  function setShapes(list) { shapes.length = 0; for (const s of list) shapes.push(s); }
  /** 획·사각형 e로 도형들을 지우는 명령. 실제로 지워지는 픽셀이 있는 도형에만 자리를 붙이고, 이미지 안에 남은 픽셀이 없으면 목록에서 뺀다. 지울 것이 없으면 null */
  function eraseCmd(e) {
    const box = strokeBox(e), all = { x: 0, y: 0, w: base.width, h: base.height }, before = shapes.slice(), marks = [], gone = new Set();
    for (const s of before) {
      if (!hasInk(s, box, e)) continue;
      const m = { s, before: s.erases, after: [...(s.erases || []), { e, x: -(s.ox || 0), y: -(s.oy || 0) }] };
      marks.push(m); s.erases = m.after; if (!remains(s, all)) gone.add(s); s.erases = m.before;
    }
    if (!marks.length) return null;
    const after = before.filter(s => !gone.has(s));
    return { redo() { for (const m of marks) m.s.erases = m.after; setShapes(after); }, undo() { for (const m of marks) m.s.erases = m.before; setShapes(before); } };
  }

  // ---- 모자이크·블러(조각)와 자르기(바탕) ----
  function clipRect(a, b) { // 두 점 → 이미지 안쪽 정수 사각형
    const x0 = clamp(Math.round(Math.min(a.x, b.x)), 0, base.width), y0 = clamp(Math.round(Math.min(a.y, b.y)), 0, base.height);
    const x1 = clamp(Math.round(Math.max(a.x, b.x)), 0, base.width), y1 = clamp(Math.round(Math.max(a.y, b.y)), 0, base.height);
    return { x: x0, y: y0, w: x1 - x0, h: y1 - y0 };
  }
  function copyRegion(src, r) { const c = mk(r.w, r.h); c.getContext('2d').drawImage(src, r.x, r.y, r.w, r.h, 0, 0, r.w, r.h); return c; }
  function putRegion(dst, r, patch) { const c = dst.getContext('2d'); c.clearRect(r.x, r.y, r.w, r.h); c.drawImage(patch, r.x, r.y); }
  function bakeRegion(r) { // 바탕 + 이미 넣은 모자이크·블러 조각
    const c = copyRegion(base, r), x = c.getContext('2d'); x.translate(-r.x, -r.y);
    for (const s of shapes) if (s.type === 'patch') drawOne(x, s, 0);
    return c;
  }
  function solidify(c) { // 옅게 비치는 픽셀을 불투명하게: 비운 자리·이미지 끝 옆에서 원본이 조각 아래로 비쳐 보이지 않게 한다
    const x = c.getContext('2d'), im = x.getImageData(0, 0, c.width, c.height), d = im.data; let n = 0;
    for (let i = 3; i < d.length; i += 4) if (d[i] && d[i] < 255) { d[i] = 255; n++; }
    if (n) x.putImageData(im, 0, 0);
  }
  function applyArea(kind, r) {
    const seen = bakeRegion(r), img = mk(r.w, r.h), c = img.getContext('2d');
    if (kind === 'mosaic') {
      const block = 6 + S.width * 2;
      const sw = Math.max(1, Math.round(r.w / block)), sh = Math.max(1, Math.round(r.h / block));
      const t = mk(sw, sh), tc = t.getContext('2d');
      tc.imageSmoothingEnabled = true; tc.imageSmoothingQuality = 'medium';
      tc.drawImage(seen, 0, 0, r.w, r.h, 0, 0, sw, sh); solidify(t);
      c.save(); c.imageSmoothingEnabled = false; c.drawImage(t, 0, 0, sw, sh, 0, 0, r.w, r.h); c.restore();
    } else {
      const rad = 2 + S.width * 1.5, pad = Math.ceil(rad * 3);
      const sx = Math.max(0, r.x - pad), sy = Math.max(0, r.y - pad);
      const src = bakeRegion({ x: sx, y: sy, w: Math.min(base.width, r.x + r.w + pad) - sx, h: Math.min(base.height, r.y + r.h + pad) - sy });
      c.save(); c.filter = 'blur(' + rad + 'px)'; c.drawImage(src, sx - r.x, sy - r.y); c.restore(); solidify(img);
    }
    solidify(seen); c.globalCompositeOperation = 'destination-in'; c.drawImage(seen, 0, 0); // 투명하게 비운 자리는 그대로 비우고, 옅게 비치는 자리는 다 가린다
    addShape({ type: 'patch', kind, x: r.x, y: r.y, w: r.w, h: r.h, img });
  }
  function applyCropKeep() { // 선택 영역만 남긴다
    const b = cropBox; if (!b || !base) return;
    cropBox = null;
    const old = base, nb = mk(b.w, b.h);
    nb.getContext('2d').drawImage(old, -b.x, -b.y);
    commit({
      redo() { base = nb; baseRev++; for (const s of shapes) translate(s, -b.x, -b.y); fit(); },
      undo() { base = old; baseRev++; for (const s of shapes) translate(s, b.x, b.y); fit(); },
    });
  }
  function fillValue() { return { none: null, white: '#ffffff', black: '#000000', color: S.color }[S.fill]; }
  function applyCropErase() { // 선택 영역만 지운다(크기 유지): 바탕은 비우거나 칠하고, 걸친 도형은 그 자리만 뺀다
    const r = cropBox; if (!r || !base) return;
    cropBox = null;
    const target = base, color = fillValue(), before = copyRegion(target, r), after = mk(r.w, r.h), cut = eraseCmd({ rect: r });
    if (color) { const c = after.getContext('2d'); c.fillStyle = color; c.fillRect(0, 0, r.w, r.h); }
    commit({
      redo() { putRegion(target, r, after); baseRev++; if (cut) cut.redo(); },
      undo() { putRegion(target, r, before); baseRev++; if (cut) cut.undo(); },
    });
  }
  function cropScreen(b) { const s = view.scale; return { x: b.x * s + snapTx(), y: b.y * s + snapTy(), w: b.w * s, h: b.h * s }; }
  /** 이미지 좌표 p에 있는 것: 손잡이 이름, 안쪽이면 'move', 바깥이면 ''. 손잡이는 화면에서 8px 안이고 여럿이면 가까운 것 */
  function cropPart(p) {
    if (!cropBox) return '';
    const b = cropScreen(cropBox), x = p.x * view.scale + snapTx(), y = p.y * view.scale + snapTy(); let best = '', near = Infinity;
    for (const k in HANDLES) {
      const dx = Math.abs(x - b.x - b.w * HANDLES[k][0]), dy = Math.abs(y - b.y - b.h * HANDLES[k][1]), d = Math.hypot(dx, dy);
      if (dx <= 8 && dy <= 8 && d < near) { best = k; near = d; }
    }
    return best || (x >= b.x && x <= b.x + b.w && y >= b.y && y <= b.y + b.h ? 'move' : '');
  }
  function adjustCrop(a, p) {
    const o = a.before, dx = Math.round(p.x - a.start.x), dy = Math.round(p.y - a.start.y), k = a.part;
    if (k === 'move') { cropBox = { x: clamp(o.x + dx, 0, base.width - o.w), y: clamp(o.y + dy, 0, base.height - o.h), w: o.w, h: o.h }; return; }
    let x0 = o.x, y0 = o.y, x1 = o.x + o.w, y1 = o.y + o.h;
    if (k.includes('w')) x0 = clamp(x0 + dx, 0, x1 - 2);
    if (k.includes('e')) x1 = clamp(x1 + dx, x0 + 2, base.width);
    if (k.includes('n')) y0 = clamp(y0 + dy, 0, y1 - 2);
    if (k.includes('s')) y1 = clamp(y1 + dy, y0 + 2, base.height);
    cropBox = { x: x0, y: y0, w: x1 - x0, h: y1 - y0 };
  }
  /** 자르기 칸 자리: 영역 아래 → 위 → 안쪽 아래 → 안쪽 위 → 화면 위·아래 끝 중 손잡이를 안 가리는 첫 자리 */
  function placeCropBar() {
    if (!cropBox) return;
    $('cropSize').textContent = cropBox.w + ' × ' + cropBox.h;
    const bar = $('cropbar'), W = stage.clientWidth, H = stage.clientHeight, bw = bar.offsetWidth, bh = bar.offsetHeight, b = cropScreen(cropBox);
    const left = clamp(b.x + b.w / 2 - bw / 2, 12, Math.max(12, W - bw - 12));
    const free = t => t >= 8 && t + bh <= H - 8 && !Object.values(HANDLES).some(([fx, fy]) => {
      const x = b.x + b.w * fx, y = b.y + b.h * fy; return x > left - 10 && x < left + bw + 10 && y > t - 10 && y < t + bh + 10;
    });
    const top = [b.y + b.h + 16, b.y - 16 - bh, b.y + b.h - 16 - bh, b.y + 16, 12, H - bh - 12].find(free);
    bar.style.left = Math.round(left) + 'px'; bar.style.top = Math.round(top === undefined ? 12 : top) + 'px';
  }
  function cancelCrop() { if (!cropBox) return; cropBox = null; updateUi(); requestRender(); }

  // ---- 조작(좌표는 이미지 픽셀). 마우스와 annotateTest가 같은 press·drag·release를 탄다 ----
  function press(p) {
    if (!base) return;
    const t = S.tool;
    if (t === 'select') {
      selected = hitTop(p);
      if (selected) action = { kind: 'move', s: selected, last: p, before: geom(selected), moved: false };
    } else {
      selected = null;
      if (t === 'text') openEditor(p);
      else if (t === 'number') action = { kind: 'draw', shape: { type: 'number', x: p.x, y: p.y, color: S.color, fs: S.fontSize } };
      else if (t === 'rect' || t === 'ellipse' || t === 'arrow') action = { kind: 'draw', shape: { type: t, x0: p.x, y0: p.y, x1: p.x, y1: p.y, color: S.color, w: S.width } };
      else if (t === 'pen' || t === 'highlight') action = { kind: 'draw', shape: { type: t, pts: [[p.x, p.y]], color: S.color, w: S.width } };
      else if (t === 'mosaic' || t === 'blur') action = { kind: 'area', tool: t, start: p, end: p };
      else if (t === 'eraser') action = { kind: 'erase', e: { pts: [[p.x, p.y]], w: ERASER[S.width] || 24, live: true } };
      else if (t === 'crop') {
        const part = cropPart(p);
        if (part) action = { kind: 'cropAdj', part, start: p, before: cropBox };
        else { cropBox = null; action = { kind: 'crop', start: p, end: p }; }
      }
    }
    updateUi(); requestRender();
  }
  function drag(p) {
    const a = action; if (!a) return;
    if (a.kind === 'move') {
      const dx = p.x - a.last.x, dy = p.y - a.last.y;
      if (dx || dy) { translate(a.s, dx, dy); a.last = p; a.moved = true; }
    } else if (a.kind === 'draw') {
      const s = a.shape;
      if (s.pts) { const l = s.pts[s.pts.length - 1]; if (Math.hypot(p.x - l[0], p.y - l[1]) * view.scale >= 1.5) s.pts.push([p.x, p.y]); }
      else if ('x0' in s) { s.x1 = p.x; s.y1 = p.y; }
      else { s.x = p.x; s.y = p.y; }
    } else if (a.kind === 'erase') {
      const q = a.e.pts, l = q[q.length - 1]; if (Math.hypot(p.x - l[0], p.y - l[1]) * view.scale >= 1.5) q.push([p.x, p.y]);
    } else if (a.kind === 'cropAdj') adjustCrop(a, p);
    else { a.end = p; }
    requestRender();
  }
  function release() {
    const a = action; if (!a) return;
    action = null;
    if (a.kind === 'move') {
      if (a.moved) { const s = a.s, before = a.before, after = geom(s); record({ undo() { setGeom(s, before); }, redo() { setGeom(s, after); } }); }
    } else if (a.kind === 'draw') {
      const s = a.shape;
      if ('x0' in s && Math.hypot(s.x1 - s.x0, s.y1 - s.y0) * view.scale < 3) { changed(); return; } // 드래그 없이 누르기만 한 것은 버린다
      addShape(s);
    } else if (a.kind === 'erase') {
      const cmd = eraseCmd({ pts: a.e.pts, w: a.e.w }); if (cmd) commit(cmd);
    } else if (a.kind !== 'cropAdj') {
      const r = clipRect(a.start, a.end);
      if (r.w >= 2 && r.h >= 2) { if (a.kind === 'crop') cropBox = r; else applyArea(a.tool, r); }
    }
    changed();
  }
  function cancelAction() {
    const a = action; if (!a) return false;
    action = null;
    if (a.kind === 'move') setGeom(a.s, a.before);
    if (a.kind === 'cropAdj') cropBox = a.before;
    updateUi(); requestRender();
    return true;
  }

  // ---- 텍스트 입력 ----
  function openEditor(p) {
    commitText();
    const el = document.createElement('textarea');
    el.className = 'ted'; el.rows = 1; el.spellcheck = false; el.setAttribute('aria-label', '텍스트');
    stage.appendChild(el);
    editor = { el, x: p.x, y: p.y, color: S.color, fs: S.fontSize };
    el.addEventListener('keydown', e => {
      if (e.isComposing || e.keyCode === 229) return; // 한글 조합 중 Enter·Esc는 조합을 끝내는 키라 건드리지 않는다
      if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); commitText(); }
      else if (e.key === 'Escape') { e.preventDefault(); cancelText(); }
    });
    el.addEventListener('input', () => { sizeEditor(); api.clipTyped(); });
    el.addEventListener('blur', () => commitText(true));
    placeEditor(); sizeEditor();
    el.focus({ preventScroll: true });
  }
  function sizeEditor() {
    if (!editor || (window.CSS && CSS.supports('field-sizing', 'content'))) return;
    const lines = editor.el.value.split('\n');
    editor.el.rows = lines.length;
    editor.el.cols = Math.max(2, ...lines.map(l => l.length * 2 + 1));
  }
  function placeEditor() {
    if (!editor) return;
    const st = editor.el.style;
    st.left = (editor.x * view.scale + snapTx()) + 'px'; st.top = (editor.y * view.scale + snapTy()) + 'px';
    st.fontSize = (editor.fs * view.scale) + 'px'; st.color = editor.color; st.caretColor = editor.color;
  }
  /** late: 사용자가 직접 끝낸 것이 아니라 창을 벗어나거나 닫혀서 확정됨. 편집한 때는 마지막으로 글자를 친 때로 친다(그 뒤 다른 곳에서 복사한 것을 덮지 않게) */
  function commitText(late) {
    const e = editor; if (!e) return;
    editor = null;
    const str = e.el.value.replace(/\s+$/, '');
    e.el.remove();
    if (str.trim()) { auto.late = late === true; try { addShape({ type: 'text', x: e.x, y: e.y, str, color: e.color, fs: e.fs }); } finally { auto.late = false; } }
    else requestRender();
  }
  function cancelText() { const e = editor; if (!e) return; editor = null; e.el.remove(); requestRender(); }

  // ---- 화면 · 고화질 확대 보간(WebGL2 Anti-Ringing Catmull-Rom + CAS / 800%+ Sharp Pixel) ----
  const curDpr = () => window.devicePixelRatio || 1;
  const snapTx = () => { const d = curDpr(); return Math.round(view.tx * d) / d; };
  const snapTy = () => { const d = curDpr(); return Math.round(view.ty * d) / d; };

  function clampView() {
    if (!base) return false;
    const W = stage.clientWidth, H = stage.clientHeight;
    if (!W || !H) return false;
    const iw = base.width * view.scale, ih = base.height * view.scale;
    const keepX = Math.min(iw, W * 0.5, 64), keepY = Math.min(ih, H * 0.5, 64);
    const nx = clamp(view.tx, keepX - iw, W - keepX), ny = clamp(view.ty, keepY - ih, H - keepY);
    const hit = nx !== view.tx || ny !== view.ty;
    view.tx = nx; view.ty = ny;
    return hit;
  }
  function fit() {
    const W = stage.clientWidth, H = stage.clientHeight;
    if (!base || !W || !H) return;
    const dpr = curDpr(), pad = 24, one = 1 / dpr;
    // 100% = 이미지 1픽셀 : 물리 화면 1픽셀(125%·150% Windows 배율에서도 기본 표시가 강제 확대·흐려지지 않게)
    view.scale = clamp(Math.min(one, (W - pad * 2) / base.width, (H - pad * 2) / base.height), 0.02 / dpr, one);
    view.tx = Math.round(((W - base.width * view.scale) / 2) * dpr) / dpr;
    view.ty = Math.round(((H - base.height * view.scale) / 2) * dpr) / dpr;
    view.auto = true; lastDpr = dpr; requestRender();
  }
  function zoomAt(cx, cy, f) {
    const dpr = curDpr(), one = 1 / dpr;
    let ns = clamp(view.scale * f, 0.05 / dpr, 32 / dpr);
    // 100%(물리 1:1)에 가까워지거나 가로지를 때만 스냅(정밀 터치패드 소폭 확대에서 100%에 갇히지 않게)
    if ((Math.abs(ns - one) < Math.abs(view.scale - one) || (view.scale - one) * (ns - one) < 0)
        && Math.abs(ns - one) <= one * 0.025) ns = one;
    const k = ns / view.scale;
    view.tx = cx - (cx - view.tx) * k; view.ty = cy - (cy - view.ty) * k; view.scale = ns; view.auto = false;
    clampView(); requestRender();
  }
  const toImg = (cx, cy) => ({ x: (cx - snapTx()) / view.scale, y: (cy - snapTy()) / view.scale });

  // WebGL2 고화질 업스케일러: 확대 시 보이는 영역만 GPU에서 16-tap Anti-Ringing Catmull-Rom + AMD CAS(101~799%) 또는 균일 Sharp Pixel(800%+)로 렌더한다
  // #cv는 2D 캔버스를 유지하고, WebGL2가 없거나 텍스처 한도를 넘으면 Canvas2D로 안전하게 폴백한다
  const scaler = (() => {
    let gl = null, c = null, dead = false, lost = false, maxTex = 0;
    let pCubic = null, pCas = null, pPixel = null;
    let uCubic = null, uCas = null, uPixel = null;
    let srcTex = null, midTex = null, fbo = null, vao = null;
    let uploadedRev = -1, mw = 0, mh = 0;
    const VS = `#version 300 es
      out vec2 vUv;
      void main() {
        vec2 p = vec2((gl_VertexID & 1) * 2 - 1, (gl_VertexID >> 1) * 2 - 1);
        vUv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
        gl_Position = vec4(p, 0.0, 1.0);
      }`;
    const FS_CUBIC = `#version 300 es
      precision highp float;
      uniform sampler2D uTex;
      uniform vec2 uTexSize;
      uniform vec4 uRect;
      in vec2 vUv;
      out vec4 oCol;
      vec4 w4(float f) {
        float f2 = f * f, f3 = f2 * f;
        return vec4(-0.5*f3 + f2 - 0.5*f, 1.5*f3 - 2.5*f2 + 1.0, -1.5*f3 + 2.0*f2 + 0.5*f, 0.5*f3 - 0.5*f2);
      }
      vec4 sTex(vec2 p) { return texture(uTex, (clamp(p, vec2(0.0), uTexSize - 1.0) + 0.5) / uTexSize); }
      void main() {
        vec2 pos = uRect.xy + vUv * uRect.zw - 0.5;
        vec2 i = floor(pos), f = pos - i;
        vec4 wx = w4(f.x), wy = w4(f.y);
        vec4 c00 = sTex(i + vec2(-1.0, -1.0)), c10 = sTex(i + vec2(0.0, -1.0)), c20 = sTex(i + vec2(1.0, -1.0)), c30 = sTex(i + vec2(2.0, -1.0));
        vec4 c01 = sTex(i + vec2(-1.0,  0.0)), c11 = sTex(i + vec2(0.0,  0.0)), c21 = sTex(i + vec2(1.0,  0.0)), c31 = sTex(i + vec2(2.0,  0.0));
        vec4 c02 = sTex(i + vec2(-1.0,  1.0)), c12 = sTex(i + vec2(0.0,  1.0)), c22 = sTex(i + vec2(1.0,  1.0)), c32 = sTex(i + vec2(2.0,  1.0));
        vec4 c03 = sTex(i + vec2(-1.0,  2.0)), c13 = sTex(i + vec2(0.0,  2.0)), c23 = sTex(i + vec2(1.0,  2.0)), c33 = sTex(i + vec2(2.0,  2.0));
        vec4 r0 = c00*wx.x + c10*wx.y + c20*wx.z + c30*wx.w;
        vec4 r1 = c01*wx.x + c11*wx.y + c21*wx.z + c31*wx.w;
        vec4 r2 = c02*wx.x + c12*wx.y + c22*wx.z + c32*wx.w;
        vec4 r3 = c03*wx.x + c13*wx.y + c23*wx.z + c33*wx.w;
        vec4 col = r0*wy.x + r1*wy.y + r2*wy.z + r3*wy.w;
        // Anti-ringing: 내부 2x2 이웃 범위로 제한해 글자·선 주변 할로(링잉)를 원천 차단
        vec4 lo = min(min(c11, c21), min(c12, c22));
        vec4 hi = max(max(c11, c21), max(c12, c22));
        oCol = clamp(col, lo, hi);
      }`;
    const FS_CAS = `#version 300 es
      precision highp float;
      uniform sampler2D uTex;
      uniform vec2 uSize;
      uniform float uSharp;
      uniform float uRad;
      in vec2 vUv;
      out vec4 oCol;
      void main() {
        vec2 p = vec2(vUv.x, 1.0 - vUv.y) * uSize, inv = 1.0 / uSize;
        vec4 e = texture(uTex, p * inv);
        vec4 b = texture(uTex, (p + vec2( 0.0, -uRad)) * inv);
        vec4 d = texture(uTex, (p + vec2(-uRad,  0.0)) * inv);
        vec4 f = texture(uTex, (p + vec2( uRad,  0.0)) * inv);
        vec4 h = texture(uTex, (p + vec2( 0.0,  uRad)) * inv);
        // 투명 경계(비운 자리)에서는 프리멀티플라이 RGB가 0으로 떨어지므로 샤프닝을 건너뛰어 검은 테두리를 막는다
        float minA = min(min(min(d.a, e.a), min(f.a, b.a)), h.a);
        if (minA < 0.99) { oCol = e; return; }
        vec3 mn = min(min(min(d.rgb, e.rgb), min(f.rgb, b.rgb)), h.rgb);
        vec3 mx = max(max(max(d.rgb, e.rgb), max(f.rgb, b.rgb)), h.rgb);
        vec3 amp = sqrt(clamp(min(mn, 1.0 - mx) / max(mx, vec3(1e-5)), 0.0, 1.0));
        vec3 w = amp * (-1.0 / mix(8.0, 5.0, uSharp));
        vec3 outRgb = (b.rgb * w + d.rgb * w + f.rgb * w + h.rgb * w + e.rgb) / (1.0 + 4.0 * w);
        oCol = vec4(clamp(outRgb, mn, mx), e.a);
      }`;
    const FS_PIXEL = `#version 300 es
      precision highp float;
      uniform sampler2D uTex;
      uniform vec2 uTexSize;
      uniform vec4 uRect;
      uniform float uScale;
      in vec2 vUv;
      out vec4 oCol;
      void main() {
        // 800%+ 픽셀 관찰 모드: 텍셀 중심(pos - 0.5) 기준으로 샘플해 2x2 평균 블러·0.5px 어긋남 없이 균일한 픽셀 블록을 그린다
        vec2 pos = uRect.xy + vUv * uRect.zw - 0.5;
        vec2 i = floor(pos);
        vec2 f = clamp((pos - i - 0.5) * uScale + 0.5, 0.0, 1.0);
        vec2 uv = (clamp(i + f, vec2(0.0), uTexSize - 1.0) + 0.5) / uTexSize;
        oCol = texture(uTex, uv);
      }`;

    function compile(type, src) {
      const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s) || 'shader');
      return s;
    }
    function link(fsrc) {
      const p = gl.createProgram(), vs = compile(gl.VERTEX_SHADER, VS), fs = compile(gl.FRAGMENT_SHADER, fsrc);
      gl.attachShader(p, vs); gl.attachShader(p, fs); gl.linkProgram(p);
      gl.deleteShader(vs); gl.deleteShader(fs);
      if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p) || 'program');
      return p;
    }
    function mkTex() {
      const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      return t;
    }
    function initGl() {
      if (dead || lost) return false;
      if (gl) return true;
      try {
        if (!c) {
          c = document.createElement('canvas');
          c.addEventListener('webglcontextlost', e => { e.preventDefault(); lost = true; gl = null; uploadedRev = -1; mw = mh = 0; });
          c.addEventListener('webglcontextrestored', () => { lost = false; requestRender(); });
        }
        gl = c.getContext('webgl2', { alpha: true, premultipliedAlpha: true, antialias: false, depth: false, stencil: false, preserveDrawingBuffer: false });
        if (!gl) { dead = true; return false; }
        maxTex = gl.getParameter(gl.MAX_TEXTURE_SIZE) || 4096;
        pCubic = link(FS_CUBIC); pCas = link(FS_CAS); pPixel = link(FS_PIXEL);
        uCubic = { tex: gl.getUniformLocation(pCubic, 'uTex'), size: gl.getUniformLocation(pCubic, 'uTexSize'), rect: gl.getUniformLocation(pCubic, 'uRect') };
        uCas = { tex: gl.getUniformLocation(pCas, 'uTex'), size: gl.getUniformLocation(pCas, 'uSize'), sharp: gl.getUniformLocation(pCas, 'uSharp'), rad: gl.getUniformLocation(pCas, 'uRad') };
        uPixel = { tex: gl.getUniformLocation(pPixel, 'uTex'), size: gl.getUniformLocation(pPixel, 'uTexSize'), rect: gl.getUniformLocation(pPixel, 'uRect'), scale: gl.getUniformLocation(pPixel, 'uScale') };
        srcTex = mkTex(); midTex = mkTex(); fbo = gl.createFramebuffer();
        vao = gl.createVertexArray(); gl.bindVertexArray(vao);
        uploadedRev = -1; mw = mh = 0;
        return true;
      } catch (e) { dead = true; gl = null; return false; }
    }
    return {
      draw(ctx, dx, dy, physScale, pw, ph, piw, pih) {
        if (!base || !initGl() || base.width > maxTex || base.height > maxTex) return false;
        const vx0 = Math.max(0, dx), vy0 = Math.max(0, dy);
        const vx1 = Math.min(pw, dx + piw), vy1 = Math.min(ph, dy + pih);
        const vw = vx1 - vx0, vh = vy1 - vy0;
        if (vw <= 0 || vh <= 0) return true;
        if (uploadedRev !== baseRev) {
          gl.bindTexture(gl.TEXTURE_2D, srcTex);
          gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, true);
          gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, base);
          uploadedRev = baseRev;
        }
        if (c.width !== vw || c.height !== vh) { c.width = vw; c.height = vh; }
        const sx = (vx0 - dx) / physScale, sy = (vy0 - dy) / physScale, sw = vw / physScale, sh = vh / physScale;
        gl.viewport(0, 0, vw, vh);
        gl.bindVertexArray(vao);
        if (physScale >= 8) {
          gl.bindFramebuffer(gl.FRAMEBUFFER, null);
          gl.useProgram(pPixel);
          gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, srcTex);
          gl.uniform1i(uPixel.tex, 0);
          gl.uniform2f(uPixel.size, base.width, base.height);
          gl.uniform4f(uPixel.rect, sx, sy, sw, sh);
          gl.uniform1f(uPixel.scale, physScale);
          gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
          renderMode = 'webgl-pixel';
        } else {
          if (mw !== vw || mh !== vh) {
            mw = vw; mh = vh;
            gl.bindTexture(gl.TEXTURE_2D, midTex);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, vw, vh, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
            gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
            gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, midTex, 0);
          }
          gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
          gl.useProgram(pCubic);
          gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, srcTex);
          gl.uniform1i(uCubic.tex, 0);
          gl.uniform2f(uCubic.size, base.width, base.height);
          gl.uniform4f(uCubic.rect, sx, sy, sw, sh);
          gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);

          gl.bindFramebuffer(gl.FRAMEBUFFER, null);
          gl.useProgram(pCas);
          gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, midTex);
          gl.uniform1i(uCas.tex, 0);
          gl.uniform2f(uCas.size, vw, vh);
          gl.uniform1f(uCas.sharp, clamp(0.65 + (physScale - 1) * 0.15, 0.65, 0.92));
          gl.uniform1f(uCas.rad, clamp(physScale * 0.5, 1.0, 2.0));
          gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
          renderMode = 'webgl-cas';
        }
        ctx.imageSmoothingEnabled = false;
        ctx.drawImage(c, 0, 0, vw, vh, vx0, vy0, vw, vh);
        return true;
      },
    };
  })();

  function requestRender() { if (!raf) raf = requestAnimationFrame(render); }
  function dashRect(x, y, w, h, color) {
    g.setLineDash([]); g.lineWidth = 1; g.strokeStyle = V.page; g.strokeRect(x, y, w, h);
    g.setLineDash([5, 4]); g.strokeStyle = color; g.strokeRect(x, y, w, h); g.setLineDash([]);
  }
  function render() {
    raf = 0;
    const W = stage.clientWidth, H = stage.clientHeight, dpr = curDpr();
    if (base && dpr !== lastDpr) {
      if (view.auto) { fit(); return; }
      view.scale *= lastDpr / dpr; lastDpr = dpr; clampView();
    }
    const pw = Math.max(1, Math.round(W * dpr)), ph = Math.max(1, Math.round(H * dpr));
    if (cv.width !== pw || cv.height !== ph) { cv.width = pw; cv.height = ph; }
    g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, W, H);
    $('zoom').textContent = Math.round(view.scale * dpr * 100) + '%';
    if (!base) return;
    const sc = view.scale, physScale = sc * dpr;
    const dx = Math.round(view.tx * dpr), dy = Math.round(view.ty * dpr);
    const rx = dx / dpr, ry = dy / dpr;
    const piw = Math.max(1, Math.round(base.width * physScale)), pih = Math.max(1, Math.round(base.height * physScale));
    const iw = piw / dpr, ih = pih / dpr;
    g.save(); g.translate(rx, ry); g.fillStyle = checker(); g.fillRect(0, 0, iw, ih); g.restore();
    // 바탕 그림은 물리 픽셀 정수 좌표로 그려 1:1 서브픽셀 흐림을 막고, 확대 시 WebGL2 고화질 보간을 쓴다
    g.save(); g.setTransform(1, 0, 0, 1, 0, 0);
    if (Math.abs(physScale - 1) < 1e-4) {
      g.imageSmoothingEnabled = false;
      g.drawImage(base, dx, dy, base.width, base.height);
      renderMode = 'exact';
    } else if (physScale > 1 && scaler.draw(g, dx, dy, physScale, pw, ph, piw, pih)) {
      // renderMode는 scaler.draw 안에서 설정됨
    } else {
      g.imageSmoothingEnabled = physScale < 8; g.imageSmoothingQuality = 'high';
      g.drawImage(base, dx, dy, piw, pih);
      renderMode = 'canvas2d';
    }
    g.restore();
    g.imageSmoothingEnabled = true; g.imageSmoothingQuality = 'high';
    g.save(); g.beginPath(); g.rect(rx, ry, iw, ih); g.clip();
    g.translate(rx, ry); g.scale(sc, sc);
    const n = drawAll(g, action && action.kind === 'erase' ? action.e : null);
    if (action && action.kind === 'draw') drawShape(g, action.shape, n + 1);
    g.restore();
    g.lineWidth = 1; g.strokeStyle = V.border; g.strokeRect(Math.round(rx) - 0.5, Math.round(ry) - 0.5, Math.round(iw) + 1, Math.round(ih) + 1);
    const box = r => [Math.round(r.x * sc + rx) + 0.5, Math.round(r.y * sc + ry) + 0.5, Math.round(r.w * sc), Math.round(r.h * sc)];
    if (selected) { const b = bbox(selected), q = 4 / sc; dashRect(...box({ x: b.x - q, y: b.y - q, w: b.w + q * 2, h: b.h + q * 2 }), V.focus); }
    if (action && action.kind === 'area') dashRect(...box(clipRect(action.start, action.end)), V.fg);
    const crop = action && action.kind === 'crop' ? clipRect(action.start, action.end) : cropBox;
    if (crop) {
      const [x, y, w, h] = box(crop);
      g.save(); g.globalAlpha = 0.6; g.fillStyle = V.page;
      g.beginPath(); g.rect(rx, ry, iw, ih); g.rect(x, y, w, h); g.fill('evenodd'); g.restore();
      dashRect(x, y, w, h, V.fg);
      if (crop === cropBox) for (const k in HANDLES) {
        const hx = Math.round(x + w * HANDLES[k][0]) - 4, hy = Math.round(y + h * HANDLES[k][1]) - 4;
        g.fillStyle = V.page; g.fillRect(hx - 1, hy - 1, 10, 10); g.fillStyle = V.fg; g.fillRect(hx, hy, 8, 8);
      }
    }
    if (S.tool === 'eraser' && mouse && !pan && !space) { // 지우개 크기 미리보기: 어두운 테 위에 밝은 점선이라 어떤 그림 위에서도 보인다
      g.beginPath(); g.arc(mouse[0], mouse[1], Math.max(1, (ERASER[S.width] || 24) / 2 * sc), 0, Math.PI * 2);
      g.lineWidth = 3; g.strokeStyle = V.page; g.stroke();
      g.lineWidth = 1.5; g.strokeStyle = V.fg; g.setLineDash([5, 4]); g.stroke(); g.setLineDash([]);
    }
    placeCropBar(); placeEditor();
  }
  let checkerFill = null;
  function checker() {
    if (!checkerFill) {
      const t = mk(24, 24), c = t.getContext('2d');
      c.fillStyle = CHECK[0]; c.fillRect(0, 0, 24, 24); c.fillStyle = CHECK[1]; c.fillRect(0, 0, 12, 12); c.fillRect(12, 12, 12, 12);
      checkerFill = g.createPattern(t, 'repeat');
    }
    return checkerFill;
  }
  function updateCursor() {
    const part = S.tool !== 'crop' ? '' : action && action.kind === 'cropAdj' ? action.part : !action && cropBox ? hoverCrop : '';
    cv.style.cursor = pan ? 'grabbing' : space ? 'grab' : S.tool === 'select' ? (hoverHit || (action && action.kind === 'move') ? 'move' : 'default') : S.tool === 'text' ? 'text' : CURSORS[part] || 'crosshair';
  }
  function updateUi() {
    const mark = (root, attr, val) => root.querySelectorAll('button').forEach(b => b.setAttribute('aria-pressed', String(b.dataset[attr] === String(val))));
    mark($('fills'), 'fill', S.fill); $('fillColor').style.setProperty('--c', S.color);
    mark($('tools'), 'tool', S.tool); mark($('colors'), 'color', S.color); mark($('widths'), 'w', S.width); mark($('sizes'), 'fs', S.fontSize);
    $('undo').disabled = !undoStack.length; $('redo').disabled = !redoStack.length;
    for (const id of ['recapture', 'copy', 'save', 'saveAs', 'pin']) $(id).disabled = busy || !base;
    const bar = $('cropbar');
    if (cropBox) { placeCropBar(); bar.dataset.open = ''; bar.inert = false; }
    else { delete bar.dataset.open; bar.inert = true; }
    updateCursor();
  }
  function saveSettings() { try { localStorage.setItem(KEY, JSON.stringify(S)); } catch (e) { /* 저장소를 못 쓰면 이번 창에서만 유지 */ } }
  function loadSettings() {
    let v = null;
    try { v = JSON.parse(localStorage.getItem(KEY) || 'null'); } catch (e) { v = null; }
    if (!v || typeof v !== 'object') return;
    if (TOOLS.includes(v.tool)) S.tool = v.tool;
    if ($('colors').querySelector('[data-color="' + String(v.color).replace(/[^#0-9a-f]/gi, '') + '"]')) S.color = v.color;
    if (WIDTHS.includes(v.width)) S.width = v.width;
    if (SIZES.includes(v.fontSize)) S.fontSize = v.fontSize;
    if (FILLS.includes(v.fill)) S.fill = v.fill;
  }

  // ---- 도구·색·두께·글자 크기 ----
  function setTool(name) {
    if (!TOOLS.includes(name)) return;
    commitText(); cancelAction();
    if (name !== 'crop') cropBox = null;
    if (name !== 'select') selected = null;
    S.tool = name; saveSettings(); updateUi(); requestRender();
  }
  function setColor(c) {
    S.color = c; saveSettings();
    if (editor) { editor.color = c; placeEditor(); }
    else if (selected) modify(selected, { color: c });
    updateUi();
  }
  function setFill(v) { if (!FILLS.includes(v)) return; S.fill = v; saveSettings(); updateUi(); }
  function setWidth(w) { S.width = w; saveSettings(); if (!editor && selected) modify(selected, { w }); updateUi(); }
  function setFontSize(fs) {
    S.fontSize = fs; saveSettings();
    if (editor) { editor.fs = fs; placeEditor(); }
    else if (selected) modify(selected, { fs });
    updateUi();
  }

  // ---- 내보내기와 실행 버튼 ----
  function exportBlob() {
    commitText();
    return new Promise((resolve, reject) => {
      if (!base) { reject(new Error('이미지가 없습니다.')); return; }
      const out = mk(base.width, base.height), c = out.getContext('2d');
      c.drawImage(base, 0, 0);
      drawAll(c, null);
      out.toBlob(b => b ? resolve(b) : reject(new Error('PNG를 만들지 못했습니다.')), 'image/png');
    });
  }
  async function run(fn) {
    if (busy || !base) return;
    busy = true; updateUi();
    try { commitText(); const n = auto.edit; await fn(await exportBlob(), n); }
    catch (e) { if (!(e && e.cancelled)) window.csUi.toast((e && e.message) || String(e), 'bad'); }
    finally { busy = false; updateUi(); }
  }
  function doCopy() {
    if (busy || !base) return;
    auto.manual = run(async (png, n) => {
      if (auto.job) await auto.job; // 먼저 보낸 자동 복사가 늦게 들어가 이 그림을 덮지 않게
      await api.copyImageToClipboard(png); auto.done = n; window.csUi.toast('복사됨');
      if (auto.edit > n) arm(); // 만드는 사이에 끝낸 편집은 이어서 자동 복사
    }).finally(() => { auto.manual = null; });
  }
  let saved = 0; // 파일로 저장한 마지막 편집 번호. 그 뒤 편집이 있으면 [새 캡처] 뒤에도 이 창을 남긴다
  async function doRecapture() {
    if (busy || !base) return;
    busy = true; updateUi();
    try { cancelAction(); await flushAuto(); await api.recapture(auto.edit > saved && undoStack.length + redoStack.length > 0); }
    catch (e) { window.csUi.toast((e && e.message) || String(e), 'bad'); }
    finally { busy = false; updateUi(); }
  }
  const doSave = ask => run(async (png, n) => {
    const opt = { name: initName + '.png' }; if (ask) opt.ask = true;
    const r = await api.saveCapture(png, opt);
    if (!r || r.cancelled) return;
    saved = Math.max(saved, n);
    window.csUi.toast(fileName(r.output) + ' 저장됨');
  });
  const doPin = () => run(png => api.pinImage(png));

  // ---- 자동 복사 ----
  // 편집이 끝나고 AUTO_MS 동안 새 편집이 없으면 마지막 모습 하나만 클립보드에 넣는다. 창을 벗어나거나 닫을 때는 기다리지 않고 바로 넣는다.
  // 편집 번호(edit)가 넣은 번호(done)보다 클 때만 넣으므로 편집하지 않은 창은 클립보드를 건드리지 않는다. 편집 뒤에 다른 곳에서 복사한 것은 프로그램(Clip.Auto)이 가려내 덮지 않는다
  const AUTO_MS = 150;
  const auto = { edit: 0, done: 0, timer: 0, job: null, manual: null, late: false, urgent: 0, worker: null, wait: null };
  function edited() { auto.edit++; api.clipEdited(auto.late); encoder(); arm(); }
  function arm() { clearTimeout(auto.timer); auto.timer = setTimeout(() => { if (action || auto.job || auto.manual) arm(); else pump(); }, AUTO_MS); } // 끄는 중에는 화면이 끊기지 않게 놓을 때까지 미룬다
  function pump() {
    clearTimeout(auto.timer);
    if (!auto.job) auto.job = copyAuto().catch(e => { window.csUi.toast((e && e.message) || String(e), 'bad'); }).finally(() => { auto.job = null; });
    return auto.job;
  }
  async function copyAuto() {
    while (auto.done < auto.edit) {
      const n = auto.edit, png = await snapshot();
      if (n === auto.edit) { await api.autoCopyImage(png); auto.done = Math.max(auto.done, n); } // 만드는 사이 새 편집이 있었으면 옛 그림은 버린다
      if (!auto.urgent) { if (auto.done < auto.edit) arm(); return; }
    }
  }
  /** 아직 안 넣은 편집이 있으면 바로 넣고 끝날 때까지 기다린다(입력 중인 텍스트는 확정). 없으면 아무 일도 안 한다 */
  async function flushAuto() {
    commitText(true);
    auto.urgent++;
    try { if (auto.manual) await auto.manual; if (auto.job) await auto.job; if (auto.done < auto.edit) await pump(); } finally { auto.urgent--; }
  }
  function encoder() { // PNG 만들기는 따로 도는 일꾼에 맡긴다: 화면이 안 끊기고, 창이 가려지거나 최소화돼도 늦어지지 않는다(canvas.toBlob은 화면이 한가할 때만 돈다)
    if (auto.worker !== null) return auto.worker;
    try {
      const code = "onmessage = async e => { try { const c = new OffscreenCanvas(e.data.width, e.data.height); c.getContext('bitmaprenderer').transferFromImageBitmap(e.data); postMessage(await c.convertToBlob({ type: 'image/png' })); } catch (x) { postMessage(String(x)); } };";
      const w = new Worker(URL.createObjectURL(new Blob([code], { type: 'text/javascript' })));
      const end = v => { const f = auto.wait; auto.wait = null; if (f) f(v); };
      w.onmessage = e => end(e.data); w.onerror = () => { auto.worker = false; end(null); };
      auto.worker = w;
    } catch (e) { auto.worker = false; }
    return auto.worker;
  }
  /** 지금까지 끝난 편집만 담은 PNG. 화면에서 끌고 있는 도형은 끌기 전 자리로 그리고, 입력 중인 텍스트는 건드리지 않는다 */
  async function snapshot() {
    const out = new OffscreenCanvas(base.width, base.height), c = out.getContext('2d');
    const a = action && action.kind === 'move' ? action : null, now = a && geom(a.s);
    c.drawImage(base, 0, 0);
    if (a) setGeom(a.s, a.before);
    try { drawAll(c, null); } finally { if (a) setGeom(a.s, now); }
    const w = encoder();
    if (w) {
      const bmp = out.transferToImageBitmap(), r = await new Promise(done => { auto.wait = done; w.postMessage(bmp, [bmp]); });
      if (r instanceof Blob) return r;
      api.log && api.log('자동 복사 일꾼 실패 ' + r); auto.worker = false;
      return snapshot();
    }
    return out.convertToBlob({ type: 'image/png' });
  }

  // ---- 입력 연결 ----
  function wire() {
    const bar = $('bar');
    // 도구 줄을 눌러도 초점이 버튼으로 가지 않게 한다: 텍스트 입력이 끊기지 않고, Space 이동이 버튼을 누르지 않는다
    bar.addEventListener('mousedown', e => e.preventDefault());
    $('tools').addEventListener('click', e => { const b = e.target.closest('button[data-tool]'); if (b) setTool(b.dataset.tool); });
    $('colors').addEventListener('click', e => { const b = e.target.closest('button[data-color]'); if (b) setColor(b.dataset.color); });
    $('widths').addEventListener('click', e => { const b = e.target.closest('button[data-w]'); if (b) setWidth(Number(b.dataset.w)); });
    $('sizes').addEventListener('click', e => { const b = e.target.closest('button[data-fs]'); if (b) setFontSize(Number(b.dataset.fs)); });
    $('undo').addEventListener('click', undo); $('redo').addEventListener('click', redo);
    $('zoom').addEventListener('click', fit);
    $('recapture').addEventListener('click', doRecapture);
    $('copy').addEventListener('click', doCopy); $('save').addEventListener('click', () => doSave(false));
    $('saveAs').addEventListener('click', () => doSave(true)); $('pin').addEventListener('click', doPin);
    $('cropbar').addEventListener('mousedown', e => e.preventDefault());
    $('fills').addEventListener('click', e => { const b = e.target.closest('button[data-fill]'); if (b) setFill(b.dataset.fill); });
    $('cropKeep').addEventListener('click', applyCropKeep); $('cropErase').addEventListener('click', applyCropErase); $('cropCancel').addEventListener('click', cancelCrop);

    const local = e => { const r = cv.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    const capture = id => { try { cv.setPointerCapture(id); } catch (e) { /* 이미 끝난 포인터면 그냥 진행 */ } };
    const startPan = e => {
      pan = { id: e.pointerId, btn: e.button, x: e.clientX, y: e.clientY, tx: view.tx, ty: view.ty };
      capture(e.pointerId); updateCursor(); requestRender();
    };
    const endPan = () => {
      if (!pan) return;
      if (pan.btn === 2) suppressCtx = performance.now() + 400;
      const id = pan.id; pan = null;
      try { cv.releasePointerCapture(id); } catch (e) { /* 이미 해제된 포인터면 무시 */ }
      updateCursor(); requestRender();
    };
    let ptr = null;
    cv.addEventListener('contextmenu', e => e.preventDefault());
    stage.addEventListener('contextmenu', e => { if (!e.target.closest('.ted')) e.preventDefault(); });
    window.addEventListener('contextmenu', e => { if (pan || performance.now() < suppressCtx) e.preventDefault(); }, true);
    cv.addEventListener('mousedown', e => e.preventDefault()); // 초점 이동·가운데 버튼 자동 스크롤·텍스트 입력 blur를 막는다
    cv.addEventListener('pointerdown', e => {
      if (!base || pan) return;
      if (e.button === 2 || e.button === 1 || (e.button === 0 && space)) {
        if (action) return; // 왼쪽 버튼 드래그 도중 우클릭·가운데 버튼은 무시해 진행 중인 편집이 깨지지 않게 한다
        if (e.button === 2) suppressCtx = performance.now() + 400;
        startPan(e); return;
      }
      if (e.button !== 0 || action) return;
      commitText();
      const ae = document.activeElement; if (ae && ae !== document.body && ae.blur) ae.blur();
      ptr = e.pointerId; capture(e.pointerId);
      const [x, y] = local(e); mouse = e.pointerType === 'touch' ? null : [x, y]; press(toImg(x, y));
    });
    cv.addEventListener('pointermove', e => {
      const [x, y] = local(e); mouse = e.pointerType === 'touch' ? null : [x, y];
      if (pan) {
        if (e.pointerId !== pan.id) return;
        const mask = pan.btn === 2 ? 2 : pan.btn === 1 ? 4 : 1;
        if (e.pointerType === 'mouse' && (e.buttons & mask) === 0) { endPan(); return; }
        view.tx = pan.tx + e.clientX - pan.x; view.ty = pan.ty + e.clientY - pan.y; view.auto = false;
        if (clampView()) { pan.tx = view.tx; pan.ty = view.ty; pan.x = e.clientX; pan.y = e.clientY; }
        requestRender(); return;
      }
      if (S.tool === 'eraser') requestRender(); // 원형 커서가 따라오게
      if (action && e.pointerId === ptr) { drag(toImg(x, y)); return; }
      if (S.tool === 'select' && base) { const h = !!hitTop(toImg(x, y)); if (h !== hoverHit) { hoverHit = h; updateCursor(); } }
      if (S.tool === 'crop' && base) { const k = cropPart(toImg(x, y)); if (k !== hoverCrop) { hoverCrop = k; updateCursor(); } }
    });
    cv.addEventListener('pointerleave', () => { mouse = null; if (S.tool === 'eraser') requestRender(); });
    cv.addEventListener('pointerup', e => {
      if (pan) { if (e.pointerId === pan.id && (e.button === pan.btn || e.button === -1 || e.buttons === 0)) endPan(); return; }
      if (action && e.pointerId === ptr) { const [x, y] = local(e); drag(toImg(x, y)); release(); }
      ptr = null;
    });
    cv.addEventListener('lostpointercapture', e => { if (pan && e.pointerId === pan.id) endPan(); });
    cv.addEventListener('pointercancel', () => { endPan(); ptr = null; cancelAction(); updateCursor(); });
    cv.addEventListener('wheel', e => {
      e.preventDefault(); if (!base) return;
      const [x, y] = local(e);
      zoomAt(x, y, Math.exp(-(e.deltaMode === 1 ? e.deltaY * 16 : e.deltaY) * 0.0015));
      if (pan) { pan.x = e.clientX; pan.y = e.clientY; pan.tx = view.tx; pan.ty = view.ty; }
    }, { passive: false });
    new ResizeObserver(() => { if (view.auto) fit(); else { clampView(); requestRender(); } }).observe(stage);
    // 다른 배율 모니터로 창이 옮겨 CSS 크기는 같고 devicePixelRatio만 바뀌는 경우도 즉시 다시 그린다
    let dprMql = null;
    function watchDpr() {
      if (!window.matchMedia) return;
      dprMql = window.matchMedia('(resolution: ' + curDpr() + 'dppx)');
      const onChange = () => { requestRender(); watchDpr(); };
      if (dprMql.addEventListener) dprMql.addEventListener('change', onChange, { once: true });
    }
    watchDpr();

    const isButton = el => !!el && (el.tagName === 'BUTTON' || el.classList.contains('info'));
    document.addEventListener('keydown', e => {
      const mod = (e.ctrlKey || e.metaKey) && !e.altKey;
      if (editor) { // 텍스트 입력 중: 글자·복사·되돌리기는 입력 칸에 맡기고 저장·핀만 받는다
        if (mod && (e.code === 'KeyS' || e.code === 'KeyP') && !e.isComposing) {
          e.preventDefault(); if (e.repeat) return;
          commitText(); if (e.code === 'KeyS') doSave(false); else doPin();
        }
        return;
      }
      const ae = document.activeElement;
      if (ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA' || ae.isContentEditable)) return;
      if (mod) {
        const map = { KeyZ: () => (e.shiftKey ? redo() : undo()), KeyY: redo, KeyC: doCopy, KeyS: () => doSave(false), KeyP: doPin };
        const fn = map[e.code]; if (!fn) return;
        e.preventDefault();
        if (e.repeat && e.code !== 'KeyZ' && e.code !== 'KeyY') return;
        fn(); return;
      }
      if (e.key === 'Delete' && cropBox) { e.preventDefault(); if (!action) applyCropErase(); return; }
      if (e.key === 'Delete') { if (selected && !action) { e.preventDefault(); removeShape(selected); } return; }
      if (e.key === 'Escape') { // 진행 중인 것만 취소. 아무것도 안 하고 있으면 무시
        if (cancelAction()) return;
        if (cropBox) { cancelCrop(); return; }
        if (selected) { selected = null; changed(); }
        return;
      }
      if (e.key === 'Enter' && cropBox && !isButton(ae)) { e.preventDefault(); if (!action) applyCropKeep(); return; }
      if (e.code === 'Space' && !isButton(ae)) { e.preventDefault(); if (!space) { space = true; updateCursor(); requestRender(); } }
    });
    document.addEventListener('keyup', e => { if (e.code === 'Space' && space) { space = false; updateCursor(); requestRender(); } });
    window.addEventListener('blur', () => { flushAuto(); endPan(); if (space) { space = false; updateCursor(); requestRender(); } });
  }

  async function init() {
    loadSettings(); wire(); updateUi();
    api.on('clipFlush', m => flushAuto().finally(() => api.clipFlushed(m.id)));
    try {
      const info = await api.getInit();
      if (info && info.name) initName = info.name;
      const res = await fetch(info.image);
      if (!res.ok) throw new Error('이미지를 열지 못했습니다. (' + res.status + ')');
      const blob = await res.blob();
      let bmp;
      try { bmp = await createImageBitmap(blob, { imageOrientation: 'none', colorSpaceConversion: 'none' }); }
      catch (e) { bmp = await createImageBitmap(blob); }
      base = mk(bmp.width, bmp.height); baseRev++;
      base.getContext('2d').drawImage(bmp, 0, 0);
      if (bmp.close) bmp.close();
      fit();
    } catch (e) { window.csUi.toast((e && e.message) || String(e), 'bad'); }
    if (document.fonts && document.fonts.load) document.fonts.load(textFont(24), '가').then(requestRender, () => {});
    updateUi(); requestRender();
  }

  // ---- 시험용 입구: 화면 조작과 같은 내부 함수를 부른다. 좌표는 원본 이미지 픽셀 ----
  function state() {
    return {
      tool: S.tool, shapes: shapes.filter(s => s.type !== 'patch').length, patches: shapes.filter(s => s.type === 'patch').length, numbers: shapes.filter(s => s.type === 'number').map((s, i) => i + 1),
      canUndo: undoStack.length > 0, canRedo: redoStack.length > 0, width: base ? base.width : 0, height: base ? base.height : 0,
      crop: cropBox && [cropBox.x, cropBox.y, cropBox.w, cropBox.h].join(','), fill: S.fill, selected: selected ? shapes.indexOf(selected) : -1,
    };
  }
  const ready = init();
  window.annotateTest = {
    ready, state, setTool: name => { setTool(name); return state(); },
    draw(tool, x0, y0, x1, y1) {
      setTool(tool); press({ x: x0, y: y0 });
      if (tool === 'pen' || tool === 'highlight' || tool === 'eraser') for (let i = 1; i < 8; i++) drag({ x: x0 + (x1 - x0) * i / 8, y: y0 + (y1 - y0) * i / 8 });
      drag({ x: x1, y: y1 }); release();
      if (tool === 'crop') applyCropKeep(); // 자르기는 화면의 "남기기"까지 누른 것으로 친다
      return state();
    },
    text(x, y, str) { setTool('text'); press({ x, y }); if (editor) { editor.el.value = str; commitText(); } return state(); },
    erase(w, ...pts) { setTool('eraser'); setWidth(w); press({ x: pts[0][0], y: pts[0][1] }); for (const p of pts.slice(1)) drag({ x: p[0], y: p[1] }); release(); return state(); },
    cropErase(x0, y0, x1, y1, fill) { setTool('crop'); setFill(fill || 'none'); press({ x: x0, y: y0 }); drag({ x: x1, y: y1 }); release(); applyCropErase(); return state(); },
    move(x0, y0, x1, y1) { setTool('select'); press({ x: x0, y: y0 }); drag({ x: x1, y: y1 }); release(); return state(); },
    pick(x, y) { setTool('select'); press({ x, y }); release(); return state().selected; },
    setColor: c => { setColor(c); return state(); }, setWidth: w => { setWidth(w); return state(); },
    screen: (x, y) => { const r = cv.getBoundingClientRect(); return [r.left + x * view.scale + snapTx(), r.top + y * view.scale + snapTy(), view.scale]; }, // 이미지 좌표 → 창 좌표
    viewState: () => { const dpr = curDpr(); return { scale: view.scale, physScale: view.scale * dpr, dpr, tx: view.tx, ty: view.ty, rx: snapTx(), ry: snapTy(), auto: view.auto, panning: !!pan, cursor: cv.style.cursor, mode: renderMode }; },
    setZoom: (phys, cx, cy) => { if (!base) return; const dpr = curDpr(), W = stage.clientWidth, H = stage.clientHeight; zoomAt(cx === undefined ? W / 2 : cx, cy === undefined ? H / 2 : cy, (phys / dpr) / view.scale); },
    fit,
    number(x, y) { setTool('number'); press({ x, y }); release(); return state(); },
    undo: () => { undo(); return state(); }, redo: () => { redo(); return state(); },
    exportBlob, auto, snapshot, pump,
  };
})();
