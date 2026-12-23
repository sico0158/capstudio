// CapStudio 새 화면 공용: ⓘ 말풍선, 버튼 툴팁, 알림 띠, 작은 도우미.
// 쓰는 법: <span class="info" data-tip="쉬운 말 한 줄"></span> 을 이름·버튼 옆에 둔다. 아이콘과 접근성 속성은 여기서 채운다.
//          <button data-tt="이름 (단축키)" aria-label="이름"> 은 올리는 즉시 버튼 오른쪽 위에 이름을 띄운다. title과 같이 쓰지 않는다(브라우저 툴팁이 겹침).
(function () {
  'use strict';
  const INFO_SVG = '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M12 11v5.5"/><path d="M12 7.6h.01"/></svg>';
  function fillInfo(el) {
    if (el.dataset.filled) return el;
    el.dataset.filled = '1';
    el.tabIndex = 0;
    el.setAttribute('role', 'img');
    el.setAttribute('aria-label', el.dataset.tip || '');
    el.innerHTML = INFO_SVG;
    return el;
  }
  /** ⓘ 하나를 만든다 */
  function info(text) {
    const el = document.createElement('span');
    el.className = 'info'; el.dataset.tip = text;
    return fillInfo(el);
  }
  function fillAll(root) { (root || document).querySelectorAll('.info[data-tip]').forEach(fillInfo); }

  // 말풍선은 화면에 하나: ⓘ에 0.45초 머물면 뜨고(다른 ⓘ에서 옮겨 오면 바로), 아래에 자리가 없으면 위에 뜬다.
  // 떼기·누르기·스크롤·Esc에 사라진다. 키보드 초점에도 뜬다. 터치에는 안 띄운다
  let node = null, cur = null, timer = 0, lastShown = 0;
  function ensure() {
    if (!node) { node = document.createElement('div'); node.className = 'tip'; node.id = 'tip'; node.setAttribute('role', 'tooltip'); document.body.appendChild(node); }
    return node;
  }
  function hide() {
    clearTimeout(timer);
    // '다른 ⓘ에서 옮겨 오면 바로'는 ⓘ 말풍선끼리만: 버튼 툴팁(data-now)을 닫은 것은 세지 않는다. data-now는 사라지는 동안 모양이 안 바뀌게 남겨 두고 ⓘ를 띄울 때 지운다
    if (node && node.hasAttribute('data-open') && !node.hasAttribute('data-now')) lastShown = Date.now();
    if (node) delete node.dataset.open;
    if (cur) cur.removeAttribute('aria-describedby');
    cur = null;
  }
  function place(t, n) {
    const r = t.getBoundingClientRect();
    n.style.left = '0px'; n.style.top = '0px';
    const w = n.offsetWidth, h = n.offsetHeight;
    const below = r.bottom + 8 + h < innerHeight - 8;
    n.style.left = Math.min(Math.max(8, r.left + r.width / 2 - w / 2), innerWidth - w - 8) + 'px';
    n.style.top = (below ? r.bottom + 8 : Math.max(8, r.top - 8 - h)) + 'px';
  }
  // 버튼 툴팁 자리: 오른쪽 위(큰 커서는 가리키는 점의 오른쪽 아래를 덮는다). 위가 모자라면 창 안으로 내리고, 오른쪽이 모자라면 왼쪽 위로 옮긴다
  function placeTt(t, n) {
    const r = t.getBoundingClientRect(), gap = 4, edge = 3;
    n.style.left = '0px'; n.style.top = '0px';
    const w = n.offsetWidth, h = n.offsetHeight;
    let x = r.right + gap; if (x + w > innerWidth - edge) x = r.left - gap - w;
    n.style.left = Math.max(edge, Math.min(x, innerWidth - w - edge)) + 'px';
    n.style.top = Math.max(edge, Math.min(r.top + gap - h, innerHeight - h - edge)) + 'px';
  }
  function showTt(t) {
    if (t === cur) return;
    hide();
    if (!t.dataset.tt) return;
    cur = t; const n = ensure();
    n.textContent = t.dataset.tt; n.dataset.now = ''; placeTt(t, n); n.dataset.open = '';
    if (t.dataset.tt !== t.getAttribute('aria-label')) t.setAttribute('aria-describedby', 'tip');
  }
  function show(t) {
    if (t === cur) return;
    hide();
    if (!t.dataset.tip) return;
    cur = t;
    timer = setTimeout(() => {
      if (!cur || !cur.isConnected) { hide(); return; }
      const n = ensure();
      delete n.dataset.now; n.textContent = cur.dataset.tip;
      place(cur, n);
      cur.setAttribute('aria-describedby', 'tip');
      requestAnimationFrame(() => { if (cur) n.dataset.open = ''; });
    }, Date.now() - lastShown < 400 ? 0 : 450);
  }
  document.addEventListener('pointerover', e => {
    if (e.pointerType === 'touch') return;
    const t = e.target.closest && e.target.closest('.info[data-tip],[data-tt]');
    if (!t) { if (cur) hide(); } else if (t.dataset.tt) { if (!e.buttons) showTt(t); } else show(t);
  });
  document.addEventListener('focusin', e => { const t = e.target.closest && e.target.closest('.info[data-tip],[data-tt]'); if (t && t.matches(':focus-visible')) (t.dataset.tt ? showTt : show)(t); });
  document.addEventListener('focusout', e => { if (cur && e.target === cur && !cur.matches(':hover')) hide(); });
  document.addEventListener('pointerout', e => { if (cur && !e.relatedTarget) hide(); });
  document.addEventListener('pointerdown', hide, true);
  document.addEventListener('scroll', hide, true);
  document.addEventListener('keydown', e => { if (e.key === 'Escape') hide(); });

  // 알림 띠(왼쪽 아래, 잠깐 떴다 사라짐). kind: ok · warn · bad
  let toastNode = null, toastTimer = 0;
  function toast(text, kind) {
    if (!toastNode) { toastNode = document.createElement('div'); toastNode.className = 'toast'; toastNode.setAttribute('role', 'status'); document.body.appendChild(toastNode); }
    toastNode.textContent = text;
    toastNode.style.color = kind ? `color-mix(in oklab,var(--fg) 20%,var(--${kind}))` : '';
    requestAnimationFrame(() => { toastNode.dataset.open = ''; });
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { delete toastNode.dataset.open; }, kind === 'bad' ? 5000 : 2400);
  }

  document.addEventListener('DOMContentLoaded', () => fillAll());
  window.csUi = Object.freeze({ info, fillInfo, fillAll, hideTip: hide, toast });
})();
