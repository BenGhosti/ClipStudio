/* ClipStudio Cloud - public share page (view only, optional PIN, watermark, best-effort screen-record deterrents). */
(() => {
  'use strict';

  const root = document.getElementById('share-root');
  const SVG_NS = 'http://www.w3.org/2000/svg';
  const ICONS = {
    play: 'M8 5v14l11-7z',
    lock: 'M18 8h-1V6a5 5 0 0 0-10 0v2H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V10a2 2 0 0 0-2-2zM9 6a3 3 0 0 1 6 0v2H9V6zm3 12a2 2 0 1 1 0-4 2 2 0 0 1 0 4z',
    eye: 'M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5zm0 12.5a5 5 0 1 1 0-10 5 5 0 0 1 0 10zm0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6z'
  };

  function icon(name) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('fill', 'currentColor');
    svg.setAttribute('aria-hidden', 'true');
    const p = document.createElementNS(SVG_NS, 'path');
    p.setAttribute('d', ICONS[name] || '');
    svg.append(p);
    return svg;
  }

  function h(tag, attrs, ...children) {
    const node = document.createElement(tag);
    if (attrs) {
      for (const [k, v] of Object.entries(attrs)) {
        if (v == null || v === false) continue;
        if (k === 'class') node.className = v;
        else if (k === 'text') node.textContent = v;
        else if (k.startsWith('on') && typeof v === 'function') node.addEventListener(k.slice(2).toLowerCase(), v);
        else if (k === 'style' && typeof v === 'object') Object.assign(node.style, v);
        else if (v === true) node.setAttribute(k, '');
        else node.setAttribute(k, String(v));
      }
    }
    for (const c of children.flat(Infinity)) {
      if (c == null || c === false) continue;
      node.append(c instanceof Node ? c : document.createTextNode(String(c)));
    }
    return node;
  }

  function pad2(n) { return String(n).padStart(2, '0'); }

  function formatDuration(sec) {
    if (!Number.isFinite(sec) || sec <= 0) return '';
    const total = Math.floor(sec);
    const hh = Math.floor(total / 3600);
    const mm = Math.floor((total % 3600) / 60);
    const ss = total % 60;
    return hh > 0 ? `${hh}:${pad2(mm)}:${pad2(ss)}` : `${mm}:${pad2(ss)}`;
  }

  function formatRecorded(iso, offsetMin) {
    const t = Date.parse(iso || '');
    if (!Number.isFinite(t)) return '';
    const d = new Date(t + (Number(offsetMin) || 0) * 60000);
    return `${d.getUTCFullYear()}-${pad2(d.getUTCMonth() + 1)}-${pad2(d.getUTCDate())} ${pad2(d.getUTCHours())}:${pad2(d.getUTCMinutes())}`;
  }

  function formatLocal(iso) {
    const d = new Date(iso || '');
    if (!Number.isFinite(d.getTime())) return '';
    try { return d.toLocaleString(undefined, { year: 'numeric', month: 'short', day: '2-digit', hour: '2-digit', minute: '2-digit' }); }
    catch { return ''; }
  }

  function logoNode(meta) {
    if (meta?.hasLogo) {
      const img = h('img', { class: 'brand-logo-img', src: '/branding/logo.svg', alt: '' });
      img.addEventListener('error', () => img.replaceWith(defaultLogo()));
      return img;
    }
    return defaultLogo();
  }

  function defaultLogo() {
    return h('span', { class: 'logo-mark', 'aria-hidden': 'true' }, icon('play'));
  }

  function applyAccent(meta) {
    const color = meta?.brandColor;
    if (typeof color === 'string' && color.length <= 32 && window.CSS?.supports?.('color', color)) {
      document.documentElement.style.setProperty('--accent', color);
    }
  }

  function page(...children) {
    root.replaceChildren(h('div', { class: 'share-wrap' }, ...children));
    window.scrollTo(0, 0);
  }

  function brandHeader(meta) {
    const name = meta?.instanceName || 'ClipStudio Cloud';
    if (meta?.instanceName) document.title = 'Shared clip – ' + name;
    return h('div', { class: 'share-header' }, logoNode(meta), h('span', { class: 'brand-name', text: name }));
  }

  function messagePage(meta, title, text) {
    page(brandHeader(meta), h('div', { class: 'share-message' }, h('h1', { text: title }), h('p', { text })));
  }

  // Best-effort content protections: no context menu, no drag, no selection, no printing.
  document.addEventListener('contextmenu', (e) => e.preventDefault());
  document.addEventListener('dragstart', (e) => e.preventDefault());
  document.addEventListener('selectstart', (e) => e.preventDefault());
  document.addEventListener('keydown', (e) => {
    // Block common save/print shortcuts (Ctrl+S / Ctrl+P / Ctrl+U) as a deterrent.
    if ((e.ctrlKey || e.metaKey) && ['s', 'p', 'u'].includes((e.key || '').toLowerCase())) e.preventDefault();
  });

  let token = '';
  try { token = decodeURIComponent(location.pathname.replace(/^\/s\//, '').replace(/\/+$/, '')); }
  catch { token = ''; }
  let lastMeta = null;

  async function getMeta() {
    if (!token) return { status: 404, data: null };
    const res = await fetch(`/s/${encodeURIComponent(token)}/meta`, { credentials: 'same-origin', cache: 'no-store' });
    const data = await res.json().catch(() => null);
    return { status: res.status, data };
  }

  async function load() {
    page(h('div', { class: 'share-message' }, h('div', { class: 'spinner', style: { margin: '0 auto' } }), h('p', { style: { marginTop: '12px' }, text: 'Loading…' })));

    let res;
    try { res = await getMeta(); }
    catch { messagePage(null, 'Connection error', 'The clip could not be loaded. Please check your connection and try again.'); return; }

    if (res.status === 410 || res.status === 404) { messagePage(res.data, 'Link no longer valid', 'This share link was revoked, expired, or the clip is no longer available.'); return; }
    if (res.status === 401 && res.data?.error === 'pin_required') { lastMeta = { ...res.data, pin_required: true }; renderPin(lastMeta); return; }
    if (res.status !== 200 || !res.data) { messagePage(res.data, 'Link no longer valid', 'This share link cannot be opened right now.'); return; }

    lastMeta = res.data;
    applyAccent(res.data);
    await renderClip(res.data);
  }

  function renderPin(meta) {
    applyAccent(meta);
    const input = h('input', { class: 'input', type: 'text', inputmode: 'text', maxlength: 8, autocomplete: 'off', placeholder: 'PIN', 'aria-label': 'PIN' });
    const err = h('div', { class: 'form-error', role: 'alert' });
    const btn = h('button', { class: 'btn btn-primary', type: 'submit', text: 'Unlock clip' });
    const form = h('form', { novalidate: true },
      h('div', { class: 'field' }, h('label', { text: 'PIN' }), input), err, btn);
    form.addEventListener('submit', async (e) => {
      e.preventDefault();
      err.textContent = '';
      const pin = input.value.trim();
      if (!pin) { err.textContent = 'Enter the PIN to continue.'; return; }
      btn.disabled = true;
      try {
        const res = await fetch(`/s/${encodeURIComponent(token)}/unlock`, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ pin }) });
        const data = await res.json().catch(() => null);
        if (res.ok) { await load(); return; }
        err.textContent = data?.message || (res.status === 429 ? 'Too many attempts. Try again later.' : 'Incorrect PIN.');
        input.select();
      } catch {
        err.textContent = 'Connection error. Try again.';
      } finally {
        btn.disabled = false;
      }
    });
    page(brandHeader(meta),
      h('div', { class: 'share-message' },
        h('div', { class: 'share-lock-icon' }, icon('lock')),
        h('h1', { text: 'This clip is PIN protected' }),
        h('p', { text: 'Enter the PIN you received to view the clip.' }),
        form));
  }

  let watermarkTimer = null;

  async function renderClip(meta) {
    if (watermarkTimer) { clearInterval(watermarkTimer); watermarkTimer = null; }

    const title = meta.displayTitle === 'Untitled'
      ? (meta.monitors ? `Untitled · ${meta.monitors}` : 'Untitled')
      : (meta.displayTitle || meta.title || 'Shared clip');

    const subParts = [formatRecorded(meta.recordedAtUtc, meta.recordedOffsetMin), formatDuration(meta.duration) && 'Duration ' + formatDuration(meta.duration),
      meta.width && meta.height ? `${meta.width}×${meta.height}` : null, meta.deviceName ? 'Recorded on ' + meta.deviceName : null,
      meta.expiresAt ? 'Link expires ' + formatLocal(meta.expiresAt) : null].filter(Boolean);

    let vt = 0;
    let at = resolveDefaultAudio(meta);
    let tokenSeq = 0;
    const audioSelect = buildAudioSelect(meta);
    const controlsHost = h('div', { class: 'player-controls-row', style: { marginTop: '12px' } }, audioSelect);

    const video = h('video', {
      controls: true, playsinline: true, preload: 'metadata',
      controlslist: 'nodownload noplaybackrate noremoteplayback',
      disablepictureinpicture: true,
      disableremoteplayback: true,
      'aria-label': 'Shared clip player'
    });
    video.addEventListener('contextmenu', (e) => e.preventDefault());

    const watermark = h('div', { class: 'watermark', 'aria-hidden': 'true' });
    const viewBadge = h('div', { class: 'share-viewonly-badge', text: 'View only' });
    const fill = h('div', { class: 'progress-fill' });
    const spinner = h('div', { class: 'spinner' });
    const stTitle = h('div', { class: 'status-title', text: 'Preparing preview…' });
    const stSub = h('div', { class: 'status-sub', text: 'The browser preview is being prepared on the server.' });
    const track = h('div', { class: 'progress-track' }, fill);
    let forceRetry = false;
    const retry = h('button', { class: 'btn btn-sm', type: 'button', text: 'Try again', onclick: () => { forceRetry = true; startPlayer(); } });
    retry.style.display = 'none';
    const status = h('div', { class: 'player-status' }, spinner, stTitle, stSub, track, retry);
    const wrap = h('div', { class: 'share-player-wrap' }, video, viewBadge, watermark, status);

    function watermarkText() {
      return `${meta.watermark || 'share'} • ${new Date().toLocaleString()}`;
    }
    function moveWatermark() {
      const spots = [
        { left: '6%', top: '10%' }, { left: '55%', top: '14%' }, { left: '18%', top: '46%' },
        { left: '62%', top: '52%' }, { left: '38%', top: '74%' }, { left: '10%', top: '78%' },
        { left: '70%', top: '34%' }, { left: '30%', top: '26%' }
      ];
      const pick = spots[Math.floor(Math.random() * spots.length)];
      watermark.textContent = watermarkText();
      watermark.style.left = pick.left;
      watermark.style.top = pick.top;
      watermark.style.opacity = '0.55';
    }
    moveWatermark();
    watermarkTimer = setInterval(moveWatermark, 7000);

    function setProgress(p) {
      const pct = Math.max(0, Math.min(100, Number(p) || 0));
      fill.style.width = pct + '%';
      stSub.textContent = pct > 0 ? `Preparing preview… ${Math.round(pct)}%` : 'The browser preview is being prepared on the server.';
    }
    function showError(msg) {
      spinner.style.display = 'none'; track.style.display = 'none';
      stTitle.textContent = 'Preview not available';
      stSub.textContent = msg || 'The preview could not be generated.';
      retry.style.display = '';
    }

    function startPlayer() {
      const my = ++tokenSeq;
      let retryPending = forceRetry;
      forceRetry = false;
      const base = `/s/${encodeURIComponent(token)}/proxy?vt=${vt}` + (at != null ? `&at=${at}` : '');
      const statusUrl = base + '&status=1';
      spinner.style.display = ''; track.style.display = ''; retry.style.display = 'none'; fill.style.width = '0%';
      status.classList.remove('hidden');
      stTitle.textContent = 'Preparing preview…';
      video.removeAttribute('src');
      video.load();

      async function poll() {
        if (my !== tokenSeq) return;
        let res; let data = null;
        try {
          // The retry flag is only sent with the first status poll; otherwise a permanently failing proxy would loop.
          const url = statusUrl + (retryPending ? '&retry=1' : '');
          retryPending = false;
          res = await fetch(url, { credentials: 'same-origin', cache: 'no-store' });
          data = await res.json().catch(() => null);
        } catch {
          if (my === tokenSeq) showError('Network error while preparing the preview.');
          return;
        }
        if (my !== tokenSeq) return;
        if (res.status === 410) { messagePage(meta, 'Link no longer valid', 'This share link was revoked, expired, or the clip is no longer available.'); return; }
        if (res.status === 401) { load(); return; }
        const st = data?.state;
        if (st === 'ready') {
          status.classList.add('hidden');
          video.src = base;
          video.load();
          const p = video.play();
          if (p && typeof p.catch === 'function') p.catch(() => { /* user presses play */ });
          return;
        }
        if (st === 'failed') { showError('The preview could not be generated.'); return; }
        setProgress(data?.progress || 0);
        setTimeout(poll, 800);
      }
      poll();
    }

    video.addEventListener('error', () => {
      if (!video.getAttribute('src')) return;
      status.classList.remove('hidden');
      showError('Playback error. Please reload the page.');
    });

    function resolveDefaultAudio(m) {
      if (!m.audioTracks) return null;
      const titles = m.audioTitles || [];
      const mix = titles.findIndex((t) => (t || '').toLowerCase() === 'mix');
      return mix >= 0 ? mix : 0;
    }

    function buildAudioSelect(m) {
      if (!m.audioTracks || m.audioTracks <= 1) return null;
      const sel = h('select', { class: 'input', 'aria-label': 'Audio track' });
      for (let i = 0; i < m.audioTracks; i++) sel.append(h('option', { value: String(i), text: `${i + 1}. ${(m.audioTitles || [])[i] || 'Audio ' + (i + 1)}` }));
      sel.value = String(at ?? 0);
      sel.addEventListener('change', () => { at = Number(sel.value); startPlayer(); });
      return h('div', { class: 'track-select' }, h('span', { text: 'Audio' }), sel);
    }

    page(
      brandHeader(meta),
      h('h1', { class: 'share-title', text: title }),
      h('div', { class: 'share-sub' }, subParts.map((t) => h('span', { text: t }))),
      h('div', { class: 'share-player-wrap-outer' }, wrap, controlsHost),
      h('p', { class: 'share-footer', text: 'View only. The watermark is visible while playing; browsers cannot technically prevent screen recording.' }),
      h('p', { class: 'share-footer' },
        h('img', { class: 'footer-logo', src: '/brand-logo.png', alt: '' }),
        'ClipStudio · by ',
        h('a', { href: 'https://instagram.com/ben_ghosti', target: '_blank', rel: 'noopener noreferrer' }, 'Ben_Ghosti'),
        ' · © 2026 BenGhosti')
    );
    startPlayer();
  }

  document.addEventListener('visibilitychange', () => {
    // Re-randomize the watermark when the tab becomes visible again.
    if (!document.hidden) {
      const wm = document.querySelector('.watermark');
      if (wm) wm.style.opacity = '0.55';
    }
  });

  load();
})();
