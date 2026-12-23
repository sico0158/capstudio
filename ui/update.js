// 업데이트 화면(0.2.0): 실행 창 위 안내 칸과 설정 줄이 같이 쓴다. 상태는 프로그램이 갖고 있고 여기서는 물어서 그리기만 한다.
// 다운로드와 다시 시작은 버튼을 눌렀을 때만 한다.
// 쓰는 법: const u = csUpdate(capStudio); u.watch(그리기); u.load();  실행 창은 u.banner(칸, 높이가 바뀌면 부를 것)
(function () {
  'use strict';
  const MOVING = ['downloading', 'verifying', 'applying'];
  const mb = n => `${Math.round(n / 1048576)}MB`;

  window.csUpdate = function (cs) {
    let st = null, timer = 0, quick = 0, line = Promise.resolve(); // quick: 창을 연 뒤 자동 확인 결과를 기다리는 남은 횟수
    const watchers = [];
    const moving = () => !!st && MOVING.includes(st.phase);
    const percent = () => (st && st.total ? Math.min(100, Math.floor(st.got / st.total * 100)) : 0);

    function take(s) {
      st = s; for (const w of watchers) w(st);
      clearTimeout(timer);
      const ms = st.checking || moving() ? 300 : st.phase === 'ready' || quick > 0 ? 1000 : 0;
      if (ms) timer = setTimeout(() => { if (quick > 0) quick--; refresh(); }, ms);
    }
    // 안내가 없어도 나머지 화면은 그대로 쓴다
    const refresh = () => cs.update({ act: 'state' }).then(take).catch(() => {});
    // 요청은 누른 차례대로 하나씩. 실패하면 이유를 돌려준다
    function act(what, more) {
      const p = line.then(async () => {
        try { take(await cs.update(Object.assign({ act: what }, more))); return ''; }
        catch (e) { await refresh(); return (e && e.message) || '업데이트 실패'; }
      });
      line = p; return p;
    }
    async function load() {
      quick = 8; await refresh();
      if (st && st.result && st.result.ok) { csUi.toast(`${st.result.to} 버전으로 업데이트됨`, 'ok'); act('ack'); }
    }

    // ---- 실행 창 안내 칸 ----
    function banner(box, onResize) {
      const el = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; if (text != null) n.textContent = text; return n; };
      function btn(text, fn, cls, off) {
        const b = el('button', 'btn sm ' + (cls || ''), text); b.type = 'button'; b.disabled = !!off;
        b.addEventListener('click', async () => { b.disabled = true; const why = await fn(); b.disabled = !!off; if (why) csUi.toast(why, 'bad'); });
        return b;
      }
      const acts = (...b) => { const d = el('div', 'ua'); d.append(...b.filter(Boolean)); return d; };
      const later = () => btn('나중에', async () => { if (st.result) await act('ack'); return act('later'); }, 'ghost');
      const amount = () => `${percent()}% · ${mb(st.got)}/${mb(st.total)}`;
      const two = (title, sub) => { const d = el('div'); d.append(el('div', 'ut', title), el('span', 'us', sub)); return d; };
      function content() { // → [단계를 구별하는 글, 칸에 둘 것들] | null
        const bad = st.result && !st.result.ok;
        if (st.phase === 'downloading') {
          const bar = el('div', 'upd-bar'), i = el('i'); i.style.width = percent() + '%'; bar.append(i);
          return ['down', [two(`${st.latest} 다운로드 중`, amount()), acts(btn('취소', () => act('cancel'))), bar]];
        }
        if (st.phase === 'verifying') return ['check', [el('div', 'ut', '업데이트 파일 검사 중')]];
        if (st.phase === 'applying') return ['apply', [el('div', 'ut', '업데이트 적용 중')]];
        if (!st.banner && !bad) return null;
        if (st.phase === 'ready') {
          return ['ready' + st.staged + (st.busy || ''), [el('div', 'ut', `${st.staged} 업데이트 준비됨`), acts(btn('다시 시작', () => act('apply'), '', !!st.busy), later()), st.busy ? el('span', 'us warn wide', st.busy) : null]];
        }
        const why = st.phase === 'error' ? st.error : bad ? st.result.message : '';
        if (why) {
          const retry = async () => { if (st.result) await act('ack'); return act('download'); };
          return ['err' + why, [el('div', 'ut bad', '업데이트 실패'), acts(st.hasNew ? btn('다시 시도', retry) : null, later()), el('span', 'us wide', why)]];
        }
        return ['new' + st.latest, [two(`새 버전 ${st.latest}`, `지금 ${st.current}${st.size ? ' · ' + mb(st.size) : ''}`), acts(btn('업데이트', () => act('download')), later())]];
      }
      let key = null;
      watchers.push(() => {
        const c = content(), next = c ? c[0] : null;
        if (next === key) { // 같은 단계: 진행률만 고친다(누르던 버튼·초점이 남게)
          if (next === 'down') { box.querySelector('.upd-bar i').style.width = percent() + '%'; box.querySelector('.us').textContent = amount(); }
          return;
        }
        key = next; box.textContent = ''; box.hidden = !c;
        if (c) box.append(...c[1].filter(Boolean));
        onResize();
      });
    }
    return { act, load, banner, watch: fn => watchers.push(fn), moving, percent, mb };
  };
})();
