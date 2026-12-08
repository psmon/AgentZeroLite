/*
 * Agent Stage — pages.
 *
 * Every <section class="as-page" data-page="…" data-title="…"> in index.html is a page; this
 * builds the header's tabs from them, shows one at a time and can turn them on its own:
 *   · click a tab, or press 1…9 / [ ] / PageUp PageDown;
 *   · "auto" turns the page every N seconds (3–600, remembered). The line under the header is the
 *     clock: its CSS animation's end turns the page, so pausing the animation pauses the clock —
 *     which is what the pointer over the page does (no page is pulled away from under a reader);
 *   · the last page shown is remembered.
 * A page learns it is shown or hidden from the "agentstage:page" event ({ detail: { page, shown } })
 * and can ask window.AgentStagePages.current. A new monitor is one more <section> and a script.
 */
(() => {
  'use strict';

  const $ = (id) => document.getElementById(id);
  const sections = [...document.querySelectorAll('section.as-page')];
  const nav = $('as-pages');
  const rotateBox = $('as-rotate');
  const secBox = $('as-rotate-sec');
  const bar = $('as-rotate-bar');

  const store = {
    get(k, d) { try { const v = localStorage.getItem('agent-stage.' + k); return v === null ? d : v; } catch { return d; } },
    set(k, v) { try { localStorage.setItem('agent-stage.' + k, String(v)); } catch { /* private window */ } },
  };
  const clampSec = (v) => Math.min(600, Math.max(3, Math.round(Number(v) || 15)));

  const tabs = sections.map((s, i) => {
    const b = document.createElement('button');
    b.className = 'as-page-tab';
    b.type = 'button';
    b.dataset.page = s.dataset.page;
    b.title = `${s.dataset.title} (${i + 1})`;
    b.innerHTML = `<span class="n">${i + 1}</span>`;
    b.append(document.createTextNode(s.dataset.title || s.dataset.page));
    b.addEventListener('click', () => { show(s.dataset.page); restartClock(); });
    nav.append(b);
    return b;
  });

  let current = null;

  function show(page) {
    if (!sections.some(s => s.dataset.page === page)) page = sections[0].dataset.page;
    if (page === current) return;
    const before = current;
    current = page;
    document.body.dataset.page = page;
    for (const s of sections) {
      const on = s.dataset.page === page;
      s.hidden = !on;
      s.classList.toggle('entering', on && before !== null);
    }
    for (const t of tabs) t.classList.toggle('on', t.dataset.page === page);
    store.set('page', page);
    for (const s of sections) {
      const p = s.dataset.page;
      if (p === page || p === before)
        window.dispatchEvent(new CustomEvent('agentstage:page', { detail: { page: p, shown: p === page } }));
    }
  }

  function step(delta) {
    const i = sections.findIndex(s => s.dataset.page === current);
    show(sections[(i + delta + sections.length) % sections.length].dataset.page);
  }

  // ── auto-turn ──────────────────────────────────────────────────────────
  rotateBox.checked = store.get('rotate', '0') === '1';
  secBox.value = clampSec(store.get('rotateSec', 15));
  secBox.disabled = !rotateBox.checked;

  function restartClock() {
    const on = rotateBox.checked && sections.length > 1;
    bar.hidden = !on;
    bar.classList.remove('run');
    if (!on) return;
    bar.firstElementChild.style.animationDuration = clampSec(secBox.value) + 's';
    void bar.offsetWidth;   // restart the animation
    bar.classList.add('run');
  }
  bar.firstElementChild.addEventListener('animationend', () => {
    if (!rotateBox.checked) return;
    step(1);
    restartClock();
  });

  rotateBox.addEventListener('change', () => {
    store.set('rotate', rotateBox.checked ? '1' : '0');
    secBox.disabled = !rotateBox.checked;
    restartClock();
  });
  secBox.addEventListener('change', () => {
    secBox.value = clampSec(secBox.value);
    store.set('rotateSec', secBox.value);
    restartClock();
  });

  // The pointer over a page holds the clock; leaving lets it run on from where it was.
  for (const s of sections) {
    s.addEventListener('pointerenter', () => bar.classList.add('paused'));
    s.addEventListener('pointerleave', () => bar.classList.remove('paused'));
  }

  document.addEventListener('keydown', (e) => {
    if (e.target instanceof HTMLInputElement || e.altKey || e.ctrlKey || e.metaKey) return;
    const n = Number(e.key);
    if (n >= 1 && n <= sections.length) show(sections[n - 1].dataset.page);
    else if (e.key === ']' || e.key === 'PageDown') step(1);
    else if (e.key === '[' || e.key === 'PageUp') step(-1);
    else return;
    e.preventDefault();
    restartClock();
  });

  window.AgentStagePages = {
    get current() { return current; },
    isShown: (page) => current === page && !document.hidden,
    show: (page) => { show(page); restartClock(); },
  };

  // ?page=monitor opens on that page (handy for captures); otherwise the last one.
  const asked = new URLSearchParams(location.search).get('page');
  show(asked || store.get('page', sections[0].dataset.page));
  restartClock();
})();
