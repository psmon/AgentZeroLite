/*
 * Agent Stage — page 2, the monitor.
 *
 * Two host ops, asked every 2 s while the plugin is open, on every page (switching pages must not
 * start and stop the host's counters — that costs more than keeping them; closing the plugin stops
 * them, on the host side):
 *   · monitor.jobs   — long jobs' own progress files, music-harness' convention:
 *                      <workspace or worktree>/.local/progress/{id}.json
 *                      { title, state: running|done|failed, phase?, done?, total?, unit?, detail?, startedAt? }
 *                      done + total → a bar and a percentage; no total → "waiting to finish".
 *   · monitor.system — CPU · GPU (Task Manager's figures) · memory · physical internal drives
 *                      (no network, no USB): free space and how busy each one is.
 * Drawn only while this page is on screen. Outside the app (no bridge) or with ?demo it simulates.
 */
(() => {
  'use strict';

  const POLL_MS = 2000;
  const HISTORY = 90;                    // 3 minutes of samples in each gauge's trace
  const STALE_MS = 10 * 60 * 1000;       // a running job silent this long is probably stuck
  const DEMO = !window.zero || /[?&]demo\b/.test(location.search);

  const $ = (id) => document.getElementById(id);
  const jobsEl = $('mo-jobs');
  const summaryEl = $('mo-jobs-summary');
  const drivesEl = $('mo-drives');
  const noteEl = $('mo-sys-note');
  const gauges = Object.fromEntries([...document.querySelectorAll('.mo-gauge')].map(g => [g.dataset.key, {
    el: g, canvas: g.querySelector('canvas'), v: g.querySelector('.v'), small: g.querySelector('small'), hist: [],
  }]));

  // The operator's thresholds (music-harness' sysmon strip): CPU 60 / 80 — at 80 % this machine
  // slows down — GPU 80 / 95, memory 75 / 90, a drive's used space 80 / 90.
  const OK = '#3ddc7a', WARN = '#f5c542', HOT = '#ff5c5c';
  const level = (v, warn, hot) => v >= hot ? HOT : v >= warn ? WARN : OK;

  const shown = () => window.AgentStagePages ? window.AgentStagePages.isShown('monitor') : !document.hidden;

  function hueOf(text) {
    let h = 2166136261;
    for (let i = 0; i < text.length; i++) { h ^= text.charCodeAt(i); h = Math.imul(h, 16777619); }
    return Math.abs(h) % 360;
  }
  const esc = (s) => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

  function dur(ms) {
    const s = Math.max(0, Math.floor(ms / 1000)), h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60);
    return h > 0 ? `${h}h ${m}m` : m > 0 ? `${m}m ${s % 60}s` : `${s}s`;
  }
  const gb = (v) => v >= 1000 ? `${(v / 1000).toFixed(1)} TB` : `${Math.round(v)} GB`;
  function rate(bps) {
    if (bps == null) return '';
    if (bps >= 1e9) return `${(bps / 1e9).toFixed(1)} GB/s`;
    if (bps >= 1e6) return `${(bps / 1e6).toFixed(1)} MB/s`;
    if (bps >= 1e3) return `${Math.round(bps / 1e3)} KB/s`;
    return `${Math.round(bps)} B/s`;
  }
  const num = (v) => Number.isInteger(v) ? v.toLocaleString() : (Math.round(v * 10) / 10).toLocaleString();

  // ── jobs ─────────────────────────────────────────────────────────────────
  let jobs = [], jobsSupported = true;
  const cards = new Map();   // folder|id → card element, kept so bars move instead of jumping

  function renderJobs() {
    const running = jobs.filter(j => j.state === 'running').length;
    const ended = jobs.length - running;
    const jobsStat = $('as-jobs');
    if (jobsStat) { jobsStat.hidden = running === 0; $('as-n-jobs').textContent = running; }
    if (!shown()) return;

    summaryEl.innerHTML = jobs.length
      ? `<b>${running}</b> running${ended ? ` · ${ended} ended (kept 30 min)` : ''}`
      : '';

    if (!jobs.length) {
      cards.clear();
      jobsEl.innerHTML = `<div class="mo-empty"><span class="big">⏳</span>
        ${jobsSupported ? 'No long job is reporting progress.' : 'This host does not publish its workspaces.'}<br>
        A job — a backup, a render, a wait on a generator — shows up here when it writes
        <code>.local/progress/&lt;id&gt;.json</code> in a workspace (or one of its worktrees):
        <code>{ "title", "state": "running", "done", "total", "unit", "phase" }</code>.</div>`;
      return;
    }
    if (jobsEl.querySelector('.mo-empty')) jobsEl.innerHTML = '';

    const keep = new Set();
    for (const j of jobs) {
      const key = `${j.folder}|${j.id}`;
      keep.add(key);
      let card = cards.get(key);
      if (!card) {
        card = document.createElement('div');
        card.innerHTML = `<div class="mo-top"><div class="mo-ico"></div><div class="mo-title"><b></b><div class="mo-where"></div></div><div class="mo-pct"></div></div>
          <div class="mo-phase"></div><div class="mo-bar"><i></i></div><div class="mo-dots"></div><div class="mo-count"></div>
          <div class="mo-wait"></div><div class="mo-detail"></div><div class="mo-time"></div>`;
        cards.set(key, card);
      }
      fillCard(card, j);
      jobsEl.append(card);   // keeps the host's order: running first, then newest
    }
    for (const [key, card] of cards) if (!keep.has(key)) { card.remove(); cards.delete(key); }
  }

  function fillCard(card, j) {
    const stale = j.state === 'running' && j.ageMs > STALE_MS;
    const hasBar = j.total != null;
    const done = j.done ?? 0, total = j.total ?? 1;
    const r = hasBar ? Math.min(1, Math.max(0, done / total)) : 0;
    card.className = `mo-card ${j.state}${stale ? ' stale' : ''}`;
    card.title = j.folder;

    const q = (sel) => card.querySelector(sel);
    q('.mo-ico').textContent = j.state === 'done' ? '✔' : j.state === 'failed' ? '✘' : stale ? '⚠' : '';
    q('.mo-title b').textContent = j.title;
    q('.mo-where').innerHTML =
      `<span class="mo-chip" style="--h:${hueOf(j.workspace || '')}">${esc(j.workspace)}</span>` +
      (j.tree ? `<span class="mo-chip" style="--h:${hueOf(j.tree)}">⎇ ${esc(j.tree)}</span>` : '');
    q('.mo-pct').innerHTML = hasBar ? `${Math.floor(r * 100)}<small>%</small>` : '';

    const phase = q('.mo-phase');
    phase.textContent = j.phase || '';
    phase.hidden = !j.phase;

    const bar = q('.mo-bar');
    const showBar = hasBar || j.state === 'running';
    bar.hidden = !showBar;
    bar.classList.toggle('sweep', !hasBar && j.state === 'running');
    bar.firstElementChild.style.width = hasBar ? `${r * 100}%` : '';

    // Step dots say where it is, the percentage how much is done — kept apart (the mod's rule).
    const dots = q('.mo-dots');
    const fewSteps = hasBar && Number.isInteger(total) && total <= 60;
    dots.hidden = !fewSteps;
    if (fewSteps) {
      if (dots.childElementCount !== total) dots.innerHTML = '<i></i>'.repeat(total);
      [...dots.children].forEach((d, k) => {
        d.className = k < done ? 'on' : k === Math.floor(done) && j.state === 'running' ? 'now' : '';
      });
    }
    const count = q('.mo-count');
    count.hidden = !hasBar;
    if (hasBar) count.innerHTML = `<b>${num(done)}</b> / ${num(total)}${j.unit ? ' ' + esc(j.unit) : ''}`;

    const wait = q('.mo-wait');
    wait.hidden = hasBar || j.state !== 'running';
    wait.textContent = stale ? 'No news…' : 'Waiting to finish…';

    const detail = q('.mo-detail');
    detail.textContent = j.detail || '';
    detail.hidden = !j.detail;
    detail.title = j.detail || '';

    const eta = j.state === 'running' && hasBar && done > 0 && j.elapsedMs > 0 ? (j.elapsedMs / done) * (total - done) : 0;
    const parts = [];
    if (j.elapsedMs > 0) parts.push(`⏱ ${j.state === 'running' ? 'elapsed' : 'took'} ${dur(j.elapsedMs)}`);
    if (eta > 0) parts.push(`~${dur(eta)} left`);
    if (stale) parts.push(`<b class="warn">⚠ silent for ${dur(j.ageMs)}</b>`);
    else if (j.state !== 'running') parts.push(`${dur(j.ageMs)} ago`);
    q('.mo-time').innerHTML = parts.map(p => `<span>${p}</span>`).join('');
    q('.mo-time').hidden = parts.length === 0;
  }

  // ── system ───────────────────────────────────────────────────────────────
  let sys = null;

  function pushHistory(key, v) {
    const h = gauges[key].hist;
    h.push(v == null ? null : Math.max(0, Math.min(100, v)));
    if (h.length > HISTORY) h.shift();
  }

  function renderSystem() {
    if (!shown() || !sys) return;
    noteEl.hidden = !sys.note;
    noteEl.textContent = sys.note || '';
    const memPct = sys.memTotalGb ? (sys.memUsedGb / sys.memTotalGb) * 100 : null;
    gauge('cpu', sys.cpu, level(sys.cpu ?? 0, 60, 80), sys.cpu == null ? '' : 'Task Manager figure');
    gauge('gpu', sys.gpu, level(sys.gpu ?? 0, 80, 95), sys.gpu == null ? 'no GPU counters' : 'busiest engine');
    gauge('mem', memPct, level(memPct ?? 0, 75, 90), sys.memTotalGb ? `${sys.memUsedGb.toFixed(1)} / ${Math.round(sys.memTotalGb)} GB` : '');

    const drives = sys.drives || [];
    drivesEl.innerHTML = drives.map(d => {
      const used = d.totalGb > 0 ? 100 - (d.freeGb / d.totalGb) * 100 : 0;
      const c = level(used, 80, 90);
      const act = d.active ?? 0;
      return `<div class="mo-drive" style="--c:${c}" title="${esc(d.model || '')}">
        <div class="row"><span><b>${esc(d.name)}</b> ${esc(d.label || '')}</span><span class="free">${gb(d.freeGb)} free</span></div>
        <div class="bar"><i style="width:${used.toFixed(1)}%"></i></div>
        <div class="act"><span>${Math.round(used)}% used · ${gb(d.totalGb)}</span><span class="m"><i style="width:${act}%"></i></span><span>${d.active == null ? '' : act + '% busy'}${d.bytesPerSec ? ' · ' + rate(d.bytesPerSec) : ''}</span></div>
      </div>`;
    }).join('') || (sys.supported ? '<div class="mo-sub">No physical internal drive found.</div>' : '');
  }

  function gauge(key, v, color, caption) {
    const g = gauges[key];
    g.el.style.setProperty('--c', color);
    g.v.textContent = v == null ? '–' : `${Math.round(v)}%`;
    g.small.textContent = caption;
    drawTrace(g, color);
  }

  // The trace: the last HISTORY samples as a glowing area along the tile's bottom.
  function drawTrace(g, color) {
    const cv = g.canvas, dpr = window.devicePixelRatio || 1;
    const w = cv.clientWidth, h = cv.clientHeight;
    if (!w || !h) return;
    if (cv.width !== Math.round(w * dpr)) { cv.width = Math.round(w * dpr); cv.height = Math.round(h * dpr); }
    const c = cv.getContext('2d');
    c.setTransform(dpr, 0, 0, dpr, 0, 0);
    c.clearRect(0, 0, w, h);
    const top = h * 0.42, span = h - top - 2;
    // A fresh trace spreads over the tile and tightens as samples come, up to HISTORY.
    const slots = Math.max(30, g.hist.length) - 1;
    const pts = g.hist.map((v, i) => [w - (g.hist.length - 1 - i) * (w / slots), v == null ? null : top + span * (1 - v / 100)]);
    const drawn = pts.filter(p => p[1] != null);
    if (drawn.length < 2) return;
    const grad = c.createLinearGradient(0, top, 0, h);
    grad.addColorStop(0, color + '66');
    grad.addColorStop(1, color + '00');
    c.beginPath();
    c.moveTo(drawn[0][0], h);
    for (const [x, y] of drawn) c.lineTo(x, y);
    c.lineTo(drawn[drawn.length - 1][0], h);
    c.closePath();
    c.fillStyle = grad;
    c.fill();
    c.beginPath();
    drawn.forEach(([x, y], i) => (i ? c.lineTo(x, y) : c.moveTo(x, y)));
    c.strokeStyle = color;
    c.lineWidth = 1.5;
    c.shadowColor = color;
    c.shadowBlur = 6;
    c.stroke();
    c.shadowBlur = 0;
    const [lx, ly] = drawn[drawn.length - 1];
    c.beginPath(); c.arc(lx - 1, ly, 2.5, 0, Math.PI * 2); c.fillStyle = color; c.fill();
  }

  // ── data ─────────────────────────────────────────────────────────────────
  async function poll() {
    try {
      const [s, j] = DEMO ? demoTick() : await Promise.all([
        window.zero.invoke('monitor.system').catch(e => ({ supported: false, drives: [], note: String(e && e.message || e) })),
        window.zero.invoke('monitor.jobs').catch(() => ({ supported: false, jobs: [] })),
      ]);
      sys = s;
      pushHistory('cpu', s.cpu);
      pushHistory('gpu', s.gpu);
      pushHistory('mem', s.memTotalGb ? (s.memUsedGb / s.memTotalGb) * 100 : null);
      jobs = j.jobs || [];
      jobsSupported = j.supported !== false;
    } catch (e) {
      console.warn('monitor', e);
    }
    renderJobs();
    renderSystem();
    setTimeout(poll, POLL_MS);
  }

  window.addEventListener('agentstage:page', (e) => {
    if (e.detail.page === 'monitor' && e.detail.shown) { renderJobs(); renderSystem(); }
  });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) { renderJobs(); renderSystem(); } });
  new ResizeObserver(() => renderSystem()).observe(document.querySelector('.mo-gauges'));

  // ── demo ─────────────────────────────────────────────────────────────────
  const demo = { t0: Date.now(), cpu: 35, gpu: 20, mem: 41, jobs: null };
  function walk(v, lo, hi, d) { return Math.max(lo, Math.min(hi, v + (Math.random() - 0.5) * d)); }
  function demoTick() {
    const now = Date.now(), since = (m) => new Date(now - m * 60000).toISOString();
    if (!demo.jobs) {
      demo.jobs = [
        { id: 'backup-F', workspace: 'music-harness', folder: '/demo/music-harness', title: 'Backup F: ai-media-music', state: 'running',
          phase: 'copy: songs', done: 4.9, total: 18, unit: 'GB', detail: '3.2 MB/s · 13.1 GB left (estimate)', startedAt: since(26) },
        { id: 'analyzer-comma-onset', workspace: 'music-harness', folder: '/demo/music-harness/.claude/worktrees/moa-ep12', tree: 'moa-ep12',
          title: 'Take analysis — onset', state: 'running', phase: 'take 4 of 6', done: 3, total: 6, unit: 'takes', detail: 'DirectML · 3 at once · CPU 41% GPU 77%', startedAt: since(4) },
        { id: 'tripo-hound', workspace: 'music-harness', folder: '/demo/music-harness', title: 'Tripo model — hound', state: 'running', phase: 'generating on Tripo', startedAt: since(7) },
        { id: 'render-mv', workspace: 'AgentZeroLite', folder: '/demo/AgentZeroLite', title: 'MV render v4', state: 'done', done: 6690, total: 6690, unit: 'frames', startedAt: since(40) },
        { id: 'image-gen', workspace: 'music-harness', folder: '/demo/music-harness', title: 'Local image batch', state: 'failed', phase: 'scene 7', done: 6, total: 12, unit: 'images', detail: 'ComfyUI went away (connection refused)', startedAt: since(18) },
      ];
    }
    for (const j of demo.jobs) {
      if (j.state !== 'running') { j.ageMs = (j.ageMs || 120000) + POLL_MS; }
      else {
        j.ageMs = 1000;
        if (j.total) {
          j.done = Math.min(j.total, j.done + (j.unit === 'GB' ? 0.05 : Math.random() < 0.12 ? 1 : 0));
          if (j.unit === 'takes') j.phase = `take ${Math.min(j.total, Math.floor(j.done) + 1)} of ${j.total}`;
          if (j.done >= j.total) { j.state = 'done'; j.ageMs = 0; }
        }
      }
      j.elapsedMs = j.state === 'running' ? now - Date.parse(j.startedAt) : (j.elapsedMs || now - Date.parse(j.startedAt) - 60000);
    }
    demo.cpu = walk(demo.cpu, 8, 97, 22); demo.gpu = walk(demo.gpu, 0, 100, 30); demo.mem = walk(demo.mem, 30, 92, 4);
    const d = (name, label, free, total) => ({ name, label, model: 'Demo NVMe 2TB', freeGb: free, totalGb: total, active: Math.round(Math.random() * 30), bytesPerSec: Math.random() * 8e7 });
    return [
      { supported: true, cpu: Math.round(demo.cpu), gpu: Math.round(demo.gpu), memUsedGb: +(95.6 * demo.mem / 100).toFixed(1), memTotalGb: 95.6,
        drives: [d('C:', 'OS', 193.7, 729.5), d('D:', 'RESTORE', 6.4, 31.7), d('E:', 'LIB', 18, 51.3), d('G:', 'Data', 52.4, 209.7)] },
      { supported: true, jobs: demo.jobs.map(j => ({ ...j })) },
    ];
  }

  poll();
})();
