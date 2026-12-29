/* ClipStudio Cloud - admin web UI (vanilla JS, mobile friendly). */
(() => {
  'use strict';

  const $ = (sel, root = document) => root.querySelector(sel);
  const SVG_NS = 'http://www.w3.org/2000/svg';

  const ICON_PATHS = {
    gallery: 'M3 4h8v8H3V4zm10 0h8v8h-8V4zM3 14h8v6H3v-6zm10 0h8v6h-8v-6z',
    devices: 'M4 5h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1zm0 2v8h16V7H4zM2 19h20v2H2v-2z',
    storage: 'M4 4h16v6H4V4zm0 10h16v6H4v-6zm3-7h2v2H7V7zm0 10h2v2H7v-2zM4 5v4h16V5H4zm0 10v4h16v-4H4z',
    settings: 'M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8zm0 6a2 2 0 1 1 0-4 2 2 0 0 1 0 4zm8.4-2c0-.45-.05-.88-.13-1.3l2.08-1.6-2-3.46-2.48 1a8.2 8.2 0 0 0-2.25-1.3L15 3h-4l-.4 2.34a8.2 8.2 0 0 0-2.25 1.3l-2.48-1-2 3.46 2.08 1.6a8.5 8.5 0 0 0 0 2.6l-2.08 1.6 2 3.46 2.48-1c.7.56 1.47 1 2.25 1.3L11 21h4l.4-2.34a8.2 8.2 0 0 0 2.25-1.3l2.48 1 2-3.46-2.08-1.6c.08-.42.13-.85.13-1.3z',
    pencil: 'M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a1 1 0 0 0 0-1.41l-2.34-2.34a1 1 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z',
    share: 'M18 16.08c-.76 0-1.44.3-1.96.77L8.91 12.7c.05-.23.09-.46.09-.7s-.04-.47-.09-.7l7.05-4.11c.54.5 1.25.81 2.04.81a3 3 0 1 0-3-3c0 .24.04.47.09.7L8.04 9.81A2.99 2.99 0 0 0 6 9a3 3 0 0 0 0 6c.76 0 1.44-.3 1.96-.77l7.12 4.16c-.05.21-.08.43-.08.65a2.92 2.92 0 1 0 3-2.96z',
    download: 'M5 20h14v-2H5v2zM19 9h-4V3H9v6H5l7 7 7-7z',
    trash: 'M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM8 4V2h8v2h5v2H3V4h5z',
    copy: 'M16 1H4a2 2 0 0 0-2 2v14h2V3h12V1zm3 4H8a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h11a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2zm0 16H8V7h11v14z',
    logout: 'M10 17l1.4-1.4-2.6-2.6H20v-2H8.8l2.6-2.6L10 7l-5 5 5 5zM4 5h8V3H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h8v-2H4V5z',
    back: 'M20 11H7.8l5.6-5.6L12 4l-8 8 8 8 1.4-1.4L7.8 13H20v-2z',
    play: 'M8 5v14l11-7z',
    video: 'M4 6h12v12H4V6zm14 3 4-2.5v11L18 15V9z',
    lock: 'M18 8h-1V6a5 5 0 0 0-10 0v2H6a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V10a2 2 0 0 0-2-2zM9 6a3 3 0 0 1 6 0v2H9V6zm3 12a2 2 0 1 1 0-4 2 2 0 0 1 0 4z',
    close: 'M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z',
    refresh: 'M17.65 6.35A8 8 0 1 0 19.73 14h-2.08A6 6 0 1 1 12 6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z',
    search: 'M10 4a6 6 0 1 1 0 12 6 6 0 0 1 0-12zm10 15-4.8-4.8'
  };

  function icon(name) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    if (name === 'search') {
      svg.setAttribute('fill', 'none');
      svg.setAttribute('stroke', 'currentColor');
      svg.setAttribute('stroke-width', '2');
      svg.setAttribute('stroke-linecap', 'round');
    } else {
      svg.setAttribute('fill', 'currentColor');
    }
    const p = document.createElementNS(SVG_NS, 'path');
    p.setAttribute('d', ICON_PATHS[name] || '');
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
        else if (k === 'dataset') Object.assign(node.dataset, v);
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

  // ---------- state & api ----------

  const state = { me: null, health: null, clips: [] };
  const filters = { q: '', device: 'all', source: 'all', titleKind: 'all', monitor: 'all', sort: 'newest' };
  let renderSeq = 0;
  let galleryCtx = null;
  let detailToken = 0;

  async function api(path, { method = 'GET', body, csrf = false } = {}) {
    const init = { method, credentials: 'same-origin', headers: {} };
    if (body !== undefined) {
      init.headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }
    if (csrf && state.me?.csrf) init.headers['X-CSRF'] = state.me.csrf;
    const res = await fetch(path, init);
    if (res.status === 204) return null;
    const ct = res.headers.get('content-type') || '';
    const data = ct.includes('application/json') ? await res.json().catch(() => null) : null;
    if (!res.ok) {
      const err = new Error(data?.message || data?.error || ('Request failed (' + res.status + ')'));
      err.status = res.status;
      err.code = data?.error;
      err.data = data;
      throw err;
    }
    return data;
  }

  function handleUnauthorized(err) {
    if (err && err.status === 401) {
      state.me = null;
      render();
      return true;
    }
    return false;
  }

  function toast(message, kind = '') {
    const box = $('#toasts');
    if (!box) return;
    const t = h('div', { class: 'toast ' + kind, role: 'status', text: message });
    box.append(t);
    setTimeout(() => { t.style.opacity = '0'; t.style.transition = 'opacity .25s'; setTimeout(() => t.remove(), 260); }, 3600);
  }

  // ---------- formatting ----------

  function pad2(n) { return String(n).padStart(2, '0'); }

  function formatDuration(sec) {
    if (!Number.isFinite(sec) || sec <= 0) return '--:--';
    const total = Math.floor(sec);
    const hh = Math.floor(total / 3600);
    const mm = Math.floor((total % 3600) / 60);
    const ss = total % 60;
    return hh > 0 ? `${hh}:${pad2(mm)}:${pad2(ss)}` : `${mm}:${pad2(ss)}`;
  }

  function formatBytes(n) {
    if (!Number.isFinite(n) || n <= 0) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let v = n; let i = 0;
    while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return (i === 0 ? Math.round(v) : v >= 100 ? v.toFixed(0) : v >= 10 ? v.toFixed(1) : v.toFixed(2)) + ' ' + units[i];
  }

  /** Clip recording time in the recorder's local timezone (UTC + recorded offset). */
  function formatRecorded(iso, offsetMin) {
    if (!iso) return '';
    const t = Date.parse(iso);
    if (!Number.isFinite(t)) return '';
    const d = new Date(t + (Number(offsetMin) || 0) * 60000);
    return `${d.getUTCFullYear()}-${pad2(d.getUTCMonth() + 1)}-${pad2(d.getUTCDate())} ${pad2(d.getUTCHours())}:${pad2(d.getUTCMinutes())}`;
  }

  function formatLocal(iso) {
    if (!iso) return '—';
    const d = new Date(iso);
    if (!Number.isFinite(d.getTime())) return '—';
    try {
      return d.toLocaleString(undefined, { year: 'numeric', month: 'short', day: '2-digit', hour: '2-digit', minute: '2-digit' });
    } catch { return d.toISOString().slice(0, 16).replace('T', ' '); }
  }

  function sourceLabel(source) {
    const s = (source || '').toLowerCase();
    return s === 'medal' ? 'Medal Import' : s === 'external' ? 'External' : 'ClipStudio';
  }

  function sourceClass(source) {
    const s = (source || '').toLowerCase();
    return s === 'medal' ? 'src-medal' : s === 'external' ? 'src-external' : 'src-clipstudio';
  }

  function sourceChipClass(source) {
    const s = (source || '').toLowerCase();
    return s === 'medal' ? 'orange' : s === 'external' ? '' : 'teal';
  }

  function isUntitledClip(c) { return c.displayTitle === 'Untitled'; }

  function clipTitleText(c) {
    if (!isUntitledClip(c)) return c.displayTitle || c.title || 'Untitled';
    return c.monitors ? `Untitled · ${c.monitors}` : 'Untitled';
  }

  // ---------- branding ----------

  function defaultLogo() {
    return h('span', { class: 'logo-mark', 'aria-hidden': 'true' }, icon('play'));
  }

  function logoNode(health) {
    if (health?.hasLogo) {
      const img = h('img', { class: 'brand-logo-img', src: '/branding/logo.svg', alt: '' });
      img.addEventListener('error', () => img.replaceWith(defaultLogo()));
      return img;
    }
    return defaultLogo();
  }

  function applyBranding(health) {
    if (!health) return;
    document.title = health.instanceName || 'ClipStudio Cloud';
    const color = health.brandColor;
    if (typeof color === 'string' && color.length <= 32 && window.CSS?.supports?.('color', color)) {
      document.documentElement.style.setProperty('--accent', color);
    }
  }

  // ---------- dialogs & clipboard ----------

  function confirmDialog({ title, message, confirmText = 'Confirm', danger = false }) {
    return new Promise((resolve) => {
      const close = (value) => { backdrop.remove(); document.removeEventListener('keydown', onKey); resolve(value); };
      const onKey = (e) => { if (e.key === 'Escape') close(false); };
      const confirmBtn = h('button', { class: 'btn ' + (danger ? 'btn-danger' : 'btn-primary'), type: 'button', text: confirmText, onclick: () => close(true) });
      const backdrop = h('div', { class: 'modal-backdrop', onclick: (e) => { if (e.target === backdrop) close(false); } },
        h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true' },
          h('h3', { text: title }),
          h('p', { text: message }),
          h('div', { class: 'modal-actions' },
            h('button', { class: 'btn', type: 'button', text: 'Cancel', onclick: () => close(false) }),
            confirmBtn)));
      document.addEventListener('keydown', onKey);
      document.body.append(backdrop);
      confirmBtn.focus();
    });
  }

  function promptDialog({ title, label, initial = '', confirmText = 'Save' }) {
    return new Promise((resolve) => {
      const input = h('input', { class: 'input', type: 'text', value: initial, maxlength: 200, autocomplete: 'off' });
      const close = (value) => { backdrop.remove(); document.removeEventListener('keydown', onKey); resolve(value); };
      const onKey = (e) => { if (e.key === 'Escape') close(null); };
      const form = h('form', { onsubmit: (e) => { e.preventDefault(); const v = input.value.trim(); if (v) close(v); } },
        h('h3', { text: title }),
        h('div', { class: 'field' }, h('label', { text: label }), input),
        h('div', { class: 'modal-actions' },
          h('button', { class: 'btn', type: 'button', text: 'Cancel', onclick: () => close(null) }),
          h('button', { class: 'btn btn-primary', type: 'submit', text: confirmText })));
      const backdrop = h('div', { class: 'modal-backdrop', onclick: (e) => { if (e.target === backdrop) close(null); } },
        h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true' }, form));
      document.addEventListener('keydown', onKey);
      document.body.append(backdrop);
      input.focus();
      input.select();
    });
  }

  async function copyText(text) {
    try {
      if (navigator.clipboard?.writeText) { await navigator.clipboard.writeText(text); toast('Copied to clipboard.', 'ok'); return; }
    } catch { /* fall back below */ }
    try {
      const ta = h('textarea', { style: { position: 'fixed', left: '-9999px', top: '0' } });
      ta.value = text;
      document.body.append(ta);
      ta.select();
      document.execCommand('copy');
      ta.remove();
      toast('Copied to clipboard.', 'ok');
    } catch {
      toast('Copy failed – please select and copy manually.', 'error');
    }
  }

  // ---------- routing & shell ----------

  function navigate(path) {
    if (location.pathname === path) { render(); return; }
    history.pushState(null, '', path);
    render();
  }

  const NAV_ITEMS = [
    ['/', 'Library', 'gallery'],
    ['/devices', 'Devices', 'devices'],
    ['/storage', 'Storage', 'storage'],
    ['/settings', 'Settings', 'settings']
  ];

  function siteFooter() {
    return h('footer', { class: 'site-footer' },
      h('img', { class: 'footer-logo', src: '/brand-logo.png', alt: '' }),
      'ClipStudio · by ',
      h('a', { href: 'https://instagram.com/ben_ghosti', target: '_blank', rel: 'noopener noreferrer' }, 'Ben_Ghosti'),
      ' · © 2026 BenGhosti');
  }

  function shell(active, content) {
    const name = state.health?.instanceName || 'ClipStudio Cloud';
    const brand = h('a', { class: 'brand', href: '/', 'data-link': '' }, logoNode(state.health), h('span', { class: 'brand-name', text: name }));
    const topNav = h('nav', { class: 'top-nav', 'aria-label': 'Main navigation' },
      NAV_ITEMS.map(([href, label, ic]) => h('a', { href, 'data-link': '', class: active === href ? 'active' : '' }, icon(ic), label)));
    const logoutBtn = h('button', { class: 'icon-btn ghost', type: 'button', title: 'Sign out', 'aria-label': 'Sign out', onclick: doLogout }, icon('logout'));
    const header = h('header', { class: 'app-header' }, brand, topNav, h('div', { class: 'header-right' }, h('span', { class: 'header-user', text: state.me?.username || '' }), logoutBtn));
    const main = h('main', { class: 'app-main' }, content);
    const bottomNav = h('nav', { class: 'bottom-nav', 'aria-label': 'Navigation' },
      NAV_ITEMS.map(([href, label, ic]) => h('a', { href, 'data-link': '', class: active === href ? 'active' : '' }, icon(ic), h('span', { text: label }))));
    return [header, main, siteFooter(), bottomNav];
  }

  function mount(nodes) {
    const app = $('#app');
    app.replaceChildren(...nodes.flat().filter(Boolean));
    window.scrollTo(0, 0);
  }

  async function doLogout() {
    try { await api('/api/auth/logout', { method: 'POST', csrf: true, body: {} }); } catch { /* ignore */ }
    state.me = null;
    state.clips = [];
    history.replaceState(null, '', '/login');
    render();
  }

  async function render() {
    const seq = ++renderSeq;
    detailToken++; // stop any running player poll loop
    const path = location.pathname;
    if (!state.me) {
      if (path !== '/login') history.replaceState(null, '', '/login');
      renderLogin();
      return;
    }
    if (path === '/login' || path === '/' || path === '') {
      if (path === '/login' || path === '') history.replaceState(null, '', '/');
      await renderGallery(seq);
      return;
    }
    if (path.startsWith('/clip/')) {
      let id = '';
      try { id = decodeURIComponent(path.slice('/clip/'.length)); } catch { id = ''; }
      if (!id) { history.replaceState(null, '', '/'); await renderGallery(seq); return; }
      await renderDetail(id, seq);
      return;
    }
    if (path === '/devices') { await renderDevices(seq); return; }
    if (path === '/storage') { await renderStorage(seq); return; }
    if (path === '/settings') { renderSettings(); return; }
    history.replaceState(null, '', '/');
    await renderGallery(seq);
  }

  // ---------- login ----------

  function renderLogin() {
    document.title = state.health?.instanceName || 'ClipStudio Cloud';
    const errEl = h('div', { class: 'form-error', role: 'alert' });
    const userInput = h('input', { class: 'input', id: 'login-user', name: 'username', autocomplete: 'username', autocapitalize: 'none', spellcheck: 'false', required: true });
    const passInput = h('input', { class: 'input', id: 'login-pass', name: 'password', type: 'password', autocomplete: 'current-password', required: true });
    const submit = h('button', { class: 'btn btn-primary', type: 'submit', text: 'Sign in' });
    const form = h('form', { novalidate: true },
      h('div', { class: 'field' }, h('label', { for: 'login-user', text: 'Username' }), userInput),
      h('div', { class: 'field' }, h('label', { for: 'login-pass', text: 'Password' }), passInput),
      errEl,
      submit);
    form.addEventListener('submit', async (e) => {
      e.preventDefault();
      errEl.textContent = '';
      if (!userInput.value.trim() || !passInput.value) { errEl.textContent = 'Enter your username and password.'; return; }
      submit.disabled = true;
      try {
        const res = await api('/api/auth/login', { method: 'POST', body: { username: userInput.value.trim(), password: passInput.value } });
        state.me = { username: res.username, role: res.role, csrf: res.csrf };
        try { state.health = await api('/api/v1/health'); applyBranding(state.health); } catch { /* keep old health */ }
        history.replaceState(null, '', '/');
        await render();
      } catch (err) {
        errEl.textContent = err.message || 'Sign in failed.';
        submit.disabled = false;
        passInput.select();
      }
    });
    const card = h('div', { class: 'login-card' },
      h('div', { class: 'login-brand' },
        logoNode(state.health),
        h('h1', { text: state.health?.instanceName || 'ClipStudio Cloud' }),
        h('p', { text: 'Sign in to manage your clips, devices and share links.' })),
      form);
    mount([h('div', { class: 'login-wrap' }, card, siteFooter())]);
    setTimeout(() => userInput.focus(), 0);
  }

  // ---------- gallery ----------

  function emptyState(title, text) {
    return h('div', { class: 'empty-state' }, h('h3', { text: title }), h('p', { text }));
  }

  function clipCard(c) {
    const untitled = isUntitledClip(c);
    const thumb = h('div', { class: 'thumb' },
      h('span', { class: 'thumb-fallback' }, icon('video')),
      h('span', { class: 'src-stripe' }),
      h('span', { class: 'badge', text: formatDuration(c.duration) }));
    const img = h('img', { src: `/api/v1/clips/${encodeURIComponent(c.id)}/thumb`, alt: '', loading: 'lazy', decoding: 'async' });
    img.addEventListener('error', () => thumb.classList.add('no-img'));
    img.addEventListener('load', () => thumb.classList.remove('no-img'));
    thumb.prepend(img);
    return h('a', { class: `clip-card ${sourceClass(c.source)}`, href: `/clip/${encodeURIComponent(c.id)}`, 'data-link': '' },
      thumb,
      h('div', { class: 'card-body' },
        h('div', { class: 'card-title' + (untitled ? ' untitled' : ''), text: clipTitleText(c) }),
        h('div', { class: 'card-sub', text: formatRecorded(c.recordedAtUtc, c.recordedOffsetMin) }),
        h('div', { class: 'card-meta' },
          c.deviceName ? h('span', { class: 'chip purple' }, h('span', { class: 'dot' }), c.deviceName) : null,
          h('span', { class: 'chip', text: formatBytes(c.sizeBytes) }))));
  }

  function buildToolbar(clips) {
    const search = h('input', { class: 'input', type: 'search', placeholder: 'Search title, monitor, device, date…', 'aria-label': 'Search clips', value: filters.q });
    search.addEventListener('input', () => { filters.q = search.value; updateGallery(); });

    const makeSelect = (label, key, options) => {
      const sel = h('select', { class: 'input', 'aria-label': label });
      for (const [value, text] of options) {
        const o = h('option', { value, text });
        if (filters[key] === value) o.selected = true;
        sel.append(o);
      }
      sel.addEventListener('change', () => { filters[key] = sel.value; updateGallery(); });
      return h('div', { class: 'field' }, h('label', { text: label }), sel);
    };

    const devices = new Map();
    for (const c of clips) {
      const id = c.deviceId || 'unknown';
      if (!devices.has(id)) devices.set(id, c.deviceName || 'Unknown device');
    }
    const deviceOptions = [['all', 'All devices'], ...[...devices.entries()].sort((a, b) => a[1].localeCompare(b[1]))];
    const sourceOptions = [['all', 'All sources'], ['clipstudio', 'ClipStudio'], ['medal', 'Medal Import'], ['external', 'External']];
    const titleOptions = [['all', 'All titles'], ['untitled', 'Untitled only'], ['named', 'Named only']];
    const monitorSet = new Set();
    for (const c of clips) {
      for (const m of (c.monitors || '').split(';')) { const t = m.trim(); if (t) monitorSet.add(t); }
    }
    const monitorOptions = [['all', 'All monitors'], ...[...monitorSet].sort((a, b) => a.localeCompare(b)).map((m) => [m, m]), ['none', 'Audio only']];
    const sortOptions = [['newest', 'Newest first'], ['oldest', 'Oldest first'], ['title', 'Title A-Z'], ['largest', 'Largest first'], ['longest', 'Longest first']];

    return h('div', { class: 'toolbar' },
      h('div', { class: 'toolbar-search' }, icon('search'), search),
      h('div', { class: 'toolbar-filters' },
        makeSelect('Device', 'device', deviceOptions),
        makeSelect('Source', 'source', sourceOptions),
        makeSelect('Titles', 'titleKind', titleOptions),
        makeSelect('Monitor', 'monitor', monitorOptions),
        makeSelect('Sort', 'sort', sortOptions)));
  }

  function clearFilters() {
    filters.q = '';
    filters.device = 'all';
    filters.source = 'all';
    filters.titleKind = 'all';
    filters.monitor = 'all';
    filters.sort = 'newest';
  }

  function filterClips(clips) {
    const terms = filters.q.trim().toLowerCase().split(/\s+/).filter(Boolean);
    const out = clips.filter((c) => {
      if (filters.device !== 'all' && (c.deviceId || 'unknown') !== filters.device) return false;
      if (filters.source !== 'all' && (c.source || 'clipstudio').toLowerCase() !== filters.source) return false;
      const untitled = isUntitledClip(c);
      if (filters.titleKind === 'untitled' && !untitled) return false;
      if (filters.titleKind === 'named' && untitled) return false;
      if (filters.monitor === 'none') {
        if ((c.videoTracks || 0) > 0) return false;
      } else if (filters.monitor !== 'all') {
        const mons = (c.monitors || '').split(';').map((s) => s.trim().toLowerCase()).filter(Boolean);
        if (!mons.includes(filters.monitor.toLowerCase())) return false;
      }
      if (!terms.length) return true;
      const date = formatRecorded(c.recordedAtUtc, c.recordedOffsetMin);
      const hay = [
        c.displayTitle, c.title, c.monitors, c.source, sourceLabel(c.source), c.mode, c.deviceName,
        date, c.originalFileName, untitled ? 'untitled' : 'named',
        c.width && c.height ? `${c.width}x${c.height}` : ''
      ].filter(Boolean).join(' ').toLowerCase();
      return terms.every((t) => t === 'untitled' ? untitled : t === 'named' ? !untitled : hay.includes(t));
    });
    const time = (c) => Date.parse(c.recordedAtUtc || 0) || 0;
    const num = (v) => Number(v) || 0;
    switch (filters.sort) {
      case 'oldest': out.sort((a, b) => time(a) - time(b)); break;
      case 'title': out.sort((a, b) => (a.displayTitle || '').localeCompare(b.displayTitle || '', undefined, { sensitivity: 'base' }) || time(b) - time(a)); break;
      case 'largest': out.sort((a, b) => num(b.sizeBytes) - num(a.sizeBytes) || time(b) - time(a)); break;
      case 'longest': out.sort((a, b) => num(b.duration) - num(a.duration) || time(b) - time(a)); break;
      default: out.sort((a, b) => time(b) - time(a));
    }
    return out;
  }

  function updateGallery() {
    if (!galleryCtx) return;
    const { clips, grid, resultLine } = galleryCtx;
    const list = filterClips(clips);
    if (list.length > 0) grid.replaceChildren(...list.map(clipCard));
    else if (clips.length === 0) grid.replaceChildren(emptyState('No clips in the cloud yet', 'Send clips from ClipStudio (desktop app) or upload them with a device token. Devices and tokens are managed on the Devices page.'));
    else grid.replaceChildren(emptyState('No clips match your filters', 'Try a different search term or clear the active filters.'));

    const active = filters.q.trim() !== '' || filters.device !== 'all' || filters.source !== 'all' || filters.titleKind !== 'all' || filters.monitor !== 'all';
    const line = [h('span', { text: `${list.length} of ${clips.length} clip${clips.length === 1 ? '' : 's'}` })];
    if (active) line.push(h('button', { class: 'btn btn-sm btn-ghost', type: 'button', text: 'Clear filters', onclick: () => { clearFilters(); render(); } }));
    resultLine.replaceChildren(...line);
  }

  async function renderGallery(seq) {
    let clips;
    try {
      const res = await api('/api/v1/clips');
      if (seq !== renderSeq) return;
      clips = res.clips || [];
      state.clips = clips;
    } catch (err) {
      if (handleUnauthorized(err)) return;
      mount(shell('/', [h('div', { class: 'panel' }, h('p', { text: 'Could not load clips: ' + (err.message || 'unknown error') }))]));
      return;
    }
    const grid = h('div', { class: 'grid' });
    const resultLine = h('div', { class: 'result-line' });
    galleryCtx = { clips, grid, resultLine };
    const content = [
      h('div', { class: 'page-head' }, h('div', null, h('h1', { text: 'Library' }), h('p', { class: 'sub', text: 'All clips from every device, bundled in the cloud.' }))),
      buildToolbar(clips),
      resultLine,
      grid
    ];
    mount(shell('/', content));
    updateGallery();
  }

  // ---------- clip detail ----------

  function metaItem(label, value) {
    if (value == null || value === '') return null;
    return h('div', { class: 'meta-item' }, h('div', { class: 'k', text: label }), h('div', { class: 'v', text: String(value) }));
  }

  async function renderDetail(id, seq) {
    let clip; let shares;
    try {
      clip = await api(`/api/v1/clips/${encodeURIComponent(id)}`);
      if (seq !== renderSeq) return;
      shares = await api(`/api/v1/clips/${encodeURIComponent(id)}/shares`);
      if (seq !== renderSeq) return;
    } catch (err) {
      if (handleUnauthorized(err)) return;
      const message = err.status === 410 ? 'This clip was deleted from the cloud.' : err.status === 404 ? 'Clip not found.' : 'Could not load clip: ' + (err.message || 'error');
      mount(shell('/', [h('a', { class: 'back-link', href: '/', 'data-link': '' }, icon('back'), 'Back to library'), h('div', { class: 'panel' }, h('p', { text: message }))]));
      return;
    }

    const clipId = clip.id;
    const encId = encodeURIComponent(clipId);
    const titleRow = h('div', { class: 'detail-title-row' });
    const monitorsLine = h('div', { class: 'detail-monitors' });
    const actionsRow = h('div', { class: 'action-row' });
    const playerHost = h('div');
    const playerControls = h('div', { class: 'player-controls-row' });
    const metaGrid = h('div', { class: 'meta-grid' });
    const tagsHost = h('div');

    function buildTitleRow() {
      const untitled = isUntitledClip(clip);
      titleRow.replaceChildren(
        h('h1', { class: 'detail-title' + (untitled ? ' untitled' : ''), text: untitled ? 'Untitled' : (clip.displayTitle || clip.title) }),
        h('button', { class: 'icon-btn', type: 'button', title: 'Rename clip', 'aria-label': 'Rename clip', onclick: startRename }, icon('pencil')));
      monitorsLine.textContent = [clip.monitors || '', formatRecorded(clip.recordedAtUtc, clip.recordedOffsetMin), formatDuration(clip.duration)].filter(Boolean).join(' · ');
    }

    function startRename() {
      const input = h('input', { class: 'input', type: 'text', value: isUntitledClip(clip) ? '' : clip.title, maxlength: 200, placeholder: 'Clip title', 'aria-label': 'Clip title' });
      const err = h('div', { class: 'form-error' });
      const save = async () => {
        const title = input.value.trim();
        if (!title) { err.textContent = 'Enter a title.'; return; }
        try {
          const updated = await api(`/api/v1/clips/${encId}`, { method: 'PATCH', csrf: true, body: { title } });
          clip = updated;
          buildTitleRow();
          buildMeta();
          toast('Clip renamed.', 'ok');
        } catch (e) {
          if (handleUnauthorized(e)) return;
          err.textContent = e.message || 'Rename failed.';
        }
      };
      const cancel = () => { buildTitleRow(); };
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); save(); } if (e.key === 'Escape') cancel(); });
      const box = h('div', { class: 'rename-box' }, input,
        h('button', { class: 'btn btn-primary btn-sm', type: 'button', text: 'Save', onclick: save }),
        h('button', { class: 'btn btn-sm', type: 'button', text: 'Cancel', onclick: cancel }));
      titleRow.replaceChildren(h('div', { style: { width: '100%' } }, box, err));
      setTimeout(() => { input.focus(); input.select(); }, 0);
    }

    function buildActions() {
      const download = h('a', { class: 'btn', href: `/api/v1/clips/${encId}/stream`, download: (clip.displayTitle === 'Untitled' ? (clip.monitors || 'Clip') : clip.displayTitle).replace(/[\\/:*?"<>|]+/g, '_') + '.mkv', title: 'Download original MKV' }, icon('download'), 'Download');
      const renameBtn = h('button', { class: 'btn', type: 'button', onclick: startRename }, icon('pencil'), 'Rename');
      const shareBtn = h('button', { class: 'btn', type: 'button', onclick: () => { const el = $('#share-panel'); if (el) { el.scrollIntoView({ behavior: 'smooth', block: 'start' }); const input = el.querySelector('select, input'); if (input) input.focus({ preventScroll: true }); } } }, icon('share'), 'Share');
      const delBtn = h('button', { class: 'btn btn-danger', type: 'button', onclick: doDelete }, icon('trash'), 'Delete');
      actionsRow.replaceChildren(renameBtn, download, shareBtn, delBtn);
    }

    async function doDelete() {
      const ok = await confirmDialog({
        title: 'Delete clip from cloud?',
        message: 'The clip is moved to the cloud trash (purged automatically after the configured retention period). All share links for it stop working immediately.',
        confirmText: 'Delete',
        danger: true
      });
      if (!ok) return;
      try {
        await api(`/api/v1/clips/${encId}`, { method: 'DELETE', csrf: true });
        toast('Clip moved to cloud trash.', 'ok');
        navigate('/');
      } catch (e) {
        if (handleUnauthorized(e)) return;
        toast(e.message || 'Delete failed.', 'error');
      }
    }

    function buildMeta() {
      const items = [
        metaItem('Recorded', formatRecorded(clip.recordedAtUtc, clip.recordedOffsetMin)),
        metaItem('Duration', formatDuration(clip.duration)),
        metaItem('Resolution', clip.width && clip.height ? `${clip.width}×${clip.height}${clip.fps ? ' @ ' + (Math.round(clip.fps * 100) / 100) + ' fps' : ''}` : 'Audio only'),
        metaItem('Video codec', clip.videoCodec),
        metaItem('Audio codec', clip.audioCodec),
        metaItem('Video tracks', clip.videoTracks ? `${clip.videoTracks}${(clip.videoTitles || []).length ? ' · ' + clip.videoTitles.join(', ') : ''}` : '0'),
        metaItem('Audio tracks', clip.audioTracks ? `${clip.audioTracks}${(clip.audioTitles || []).length ? ' · ' + clip.audioTitles.join(', ') : ''}` : '0'),
        metaItem('Encoder', clip.encoder),
        metaItem('Source', sourceLabel(clip.source)),
        metaItem('Mode', clip.mode),
        metaItem('Monitors', clip.monitors),
        metaItem('Device', clip.deviceName || 'Unknown'),
        metaItem('Size', formatBytes(clip.sizeBytes)),
        metaItem('Bitrate', clip.bitrate ? `${(Math.round(clip.bitrate * 100) / 100)} Mbps` : ''),
        metaItem('Uploaded', formatLocal(clip.uploadedAt)),
        metaItem('Updated', formatLocal(clip.updatedAt)),
        metaItem('Version', clip.version),
        metaItem('Original file', clip.originalFileName),
        metaItem('Medal source ID', clip.medalSourceId),
        metaItem('Clip ID', clip.id),
        metaItem('SHA-256', clip.sha256),
        metaItem('Pending tag update', clip.pendingRetag ? 'Yes (queued)' : '')
      ].filter(Boolean);
      metaGrid.replaceChildren(...items);

      const tagEntries = clip.tags ? Object.entries(clip.tags) : [];
      if (tagEntries.length) {
        const rows = tagEntries.sort((a, b) => a[0].localeCompare(b[0])).map(([k, v]) => h('tr', null, h('td', { text: k }), h('td', { text: String(v) })));
        tagsHost.replaceChildren(h('details', { class: 'tags' }, h('summary', { text: `All Matroska tags (${tagEntries.length})` }), h('table', { class: 'tag-table' }, h('tbody', null, rows))));
      } else tagsHost.replaceChildren();
    }

    function buildPlayerControls() {
      const children = [];
      if ((clip.videoTracks || 0) > 1) {
        const sel = h('select', { class: 'input', 'aria-label': 'Video track' });
        (clip.videoTitles || []).forEach((t, i) => sel.append(h('option', { value: String(i), text: `${i + 1}. ${t}` })));
        sel.addEventListener('change', () => { playerState.vt = Number(sel.value); initPlayer(); });
        children.push(h('div', { class: 'track-select' }, h('span', { text: 'Video' }), sel));
      }
      if ((clip.audioTracks || 0) > 0) {
        const titles = clip.audioTitles || [];
        let defaultAt = 0;
        const mixIndex = titles.findIndex((t) => (t || '').toLowerCase() === 'mix');
        if (mixIndex >= 0) defaultAt = mixIndex;
        playerState.at = defaultAt;
        if ((clip.audioTracks || 0) > 1) {
          const sel = h('select', { class: 'input', 'aria-label': 'Audio track' });
          for (let i = 0; i < clip.audioTracks; i++) sel.append(h('option', { value: String(i), text: `${i + 1}. ${titles[i] || 'Audio ' + (i + 1)}` }));
          sel.value = String(defaultAt);
          sel.addEventListener('change', () => { playerState.at = Number(sel.value); initPlayer(); });
          children.push(h('div', { class: 'track-select' }, h('span', { text: 'Audio' }), sel));
        }
      }
      playerControls.replaceChildren(...children);
    }

    const playerState = { vt: 0, at: null };

    function initPlayer() {
      const token = ++detailToken;
      const base = `/api/v1/clips/${encId}/proxy?vt=${playerState.vt}` + (playerState.at != null ? `&at=${playerState.at}` : '');
      const statusUrl = base + '&status=1';
      const video = h('video', { controls: true, playsinline: true, preload: 'metadata', 'controlslist': 'nodownload' });
      const fill = h('div', { class: 'progress-fill' });
      const titleEl = h('div', { class: 'status-title', text: 'Preparing preview…' });
      const subEl = h('div', { class: 'status-sub', text: 'The browser preview is being created on the server.' });
      const spinner = h('div', { class: 'spinner' });
      const track = h('div', { class: 'progress-track' }, fill);
      const retryBtn = h('button', { class: 'btn btn-sm', type: 'button', text: 'Try again' });
      retryBtn.style.display = 'none';
      const statusEl = h('div', { class: 'player-status' }, spinner, titleEl, subEl, track, retryBtn);
      const shellEl = h('div', { class: 'player-shell' }, video, statusEl);
      playerHost.replaceChildren(shellEl);

      function setProgress(p) {
        const pct = Math.max(0, Math.min(100, Number(p) || 0));
        fill.style.width = pct + '%';
        subEl.textContent = pct > 0 ? `Preparing preview… ${Math.round(pct)}%` : 'The browser preview is being created on the server.';
      }
      function showError(msg) {
        if (token !== detailToken) return;
        spinner.style.display = 'none';
        track.style.display = 'none';
        titleEl.textContent = 'Preview not available';
        subEl.textContent = msg || 'The preview could not be generated.';
        retryBtn.style.display = '';
      }
      retryBtn.addEventListener('click', async () => {
        spinner.style.display = ''; track.style.display = ''; retryBtn.style.display = 'none';
        titleEl.textContent = 'Preparing preview…'; fill.style.width = '0%';
        try { await fetch(base + '&retry=1', { credentials: 'same-origin' }); } catch { /* poll reports errors */ }
        poll();
      });

      async function poll() {
        if (token !== detailToken) return;
        let res; let data = null;
        try {
          res = await fetch(statusUrl, { credentials: 'same-origin' });
          data = await res.json().catch(() => null);
        } catch {
          if (token !== detailToken) return;
          showError('Network error while preparing the preview.');
          return;
        }
        if (token !== detailToken) return;
        if (res.status === 401 || res.status === 410) { handleUnauthorized({ status: 401 }); return; }
        if (res.status === 404) { showError(data?.message || 'Clip file not found on the server.'); return; }
        const st = data?.state;
        if (st === 'ready') {
          statusEl.classList.add('hidden');
          video.src = base;
          video.load();
          const p = video.play();
          if (p && typeof p.catch === 'function') p.catch(() => { /* autoplay may be blocked; user presses play */ });
          return;
        }
        if (st === 'failed') { showError(data?.error || 'The preview could not be generated.'); return; }
        setProgress(data?.progress || 0);
        setTimeout(poll, 750);
      }

      video.addEventListener('error', () => {
        if (token !== detailToken || !video.getAttribute('src')) return;
        statusEl.classList.remove('hidden');
        spinner.style.display = 'none';
        track.style.display = 'none';
        titleEl.textContent = 'Playback error';
        subEl.textContent = 'The browser could not play this preview. Try another audio track or reload the page.';
        retryBtn.style.display = '';
      });

      poll();
    }

    // Share panel
    function buildSharePanel() {
      let sharesList = shares.slice();
      const newBox = h('div');
      const listHost = h('div', { class: 'share-list' });

      const expiry = h('select', { class: 'input', 'aria-label': 'Link expiry' },
        h('option', { value: '1', text: '1 day' }),
        h('option', { value: '7', text: '7 days' }),
        h('option', { value: '30', text: '30 days' }),
        h('option', { value: 'never', text: 'Never expires' }),
        h('option', { value: 'custom', text: 'Custom days…' }));
      const customDays = h('input', { class: 'input', type: 'number', min: '1', max: '3650', step: '1', placeholder: 'Days (1–3650)', 'aria-label': 'Custom expiry days' });
      customDays.style.display = 'none';
      expiry.addEventListener('change', () => { customDays.style.display = expiry.value === 'custom' ? '' : 'none'; });
      const pin = h('input', { class: 'input', type: 'text', maxlength: '8', placeholder: 'Optional PIN (6-8 chars)', autocomplete: 'off', 'aria-label': 'Optional PIN' });
      const errEl = h('div', { class: 'form-error', role: 'alert' });
      const createBtn = h('button', { class: 'btn btn-primary', type: 'submit' }, icon('share'), 'Create share link');

      function statusChip(status) {
        return status === 'active' ? h('span', { class: 'chip teal' }, h('span', { class: 'dot' }), 'Active')
          : status === 'expired' ? h('span', { class: 'chip warn' }, h('span', { class: 'dot' }), 'Expired')
            : h('span', { class: 'chip danger' }, h('span', { class: 'dot' }), 'Revoked');
      }

      function renderShareList() {
        if (!sharesList.length) {
          listHost.replaceChildren(h('p', { class: 'form-hint', text: 'No share links yet. Create one above – links are view-only and can be revoked at any time.', style: { paddingTop: '8px' } }));
          return;
        }
        listHost.replaceChildren(...sharesList.map((sh) => {
          const actions = sh.status !== 'revoked'
            ? [h('button', { class: 'icon-btn danger', type: 'button', title: 'Revoke link', 'aria-label': 'Revoke share link', onclick: () => revokeShare(sh) }, icon('close'))]
            : [];
          return h('div', { class: 'share-item' },
            h('div', { class: 'share-item-top' },
              h('div', { style: { display: 'flex', gap: '6px', flexWrap: 'wrap', alignItems: 'center' } },
                statusChip(sh.status),
                sh.hasPin ? h('span', { class: 'chip purple' }, h('span', { class: 'dot' }), 'PIN') : null,
                h('span', { class: 'chip', text: `${sh.viewCount || 0} view${sh.viewCount === 1 ? '' : 's'}` })),
              h('div', { style: { display: 'flex', gap: '6px' } }, ...actions)),
            h('div', { class: 'url-row' },
              h('span', { class: 'url mono', text: sh.url || sh.tokenPrefix + '…', title: sh.url || '' }),
              sh.url ? h('button', { class: 'icon-btn', type: 'button', title: 'Copy link', 'aria-label': 'Copy share link', onclick: () => copyText(sh.url) }, icon('copy')) : null),
            h('div', { class: 'share-meta' },
              h('span', { text: 'Created ' + formatLocal(sh.createdAt) }),
              h('span', { text: sh.expiresAt ? 'Expires ' + formatLocal(sh.expiresAt) : 'Never expires' }),
              sh.lastViewAt ? h('span', { text: 'Last view ' + formatLocal(sh.lastViewAt) }) : null,
              sh.revokedAt ? h('span', { text: 'Revoked ' + formatLocal(sh.revokedAt) }) : null));
        }));
      }

      async function revokeShare(sh) {
        const ok = await confirmDialog({ title: 'Revoke share link?', message: 'Anyone with this link will immediately lose access. This cannot be undone.', confirmText: 'Revoke', danger: true });
        if (!ok) return;
        try {
          await api(`/api/v1/clips/${encId}/shares/${encodeURIComponent(sh.id)}`, { method: 'DELETE', csrf: true });
          sharesList = await api(`/api/v1/clips/${encId}/shares`);
          renderShareList();
          toast('Share link revoked.', 'ok');
        } catch (e) {
          if (handleUnauthorized(e)) return;
          toast(e.message || 'Revoke failed.', 'error');
        }
      }

      const form = h('form', { class: 'share-create', novalidate: true },
        h('div', { class: 'share-grid' },
          h('div', { class: 'field' }, h('label', { text: 'Expiry' }), expiry),
          h('div', { class: 'field' }, h('label', { text: 'PIN (optional)' }), pin)),
        h('div', { class: 'field', style: { display: 'none' } }, customDays),
        errEl,
        h('div', { class: 'share-note' }, icon('lock'), h('span', { text: 'View only - the clip streams through a private preview, no download link is offered. Screen capture cannot be prevented by browsers.' })),
        createBtn);

      expiry.addEventListener('change', () => {
        const wrap = customDays.parentElement;
        wrap.style.display = expiry.value === 'custom' ? '' : 'none';
      });

      form.addEventListener('submit', async (e) => {
        e.preventDefault();
        errEl.textContent = '';
        let days = null;
        if (expiry.value === 'custom') {
          days = Number(customDays.value);
          if (!Number.isInteger(days) || days < 1 || days > 3650) { errEl.textContent = 'Enter a number of days between 1 and 3650.'; return; }
        } else if (expiry.value !== 'never') {
          days = Number(expiry.value);
        }
        const pinValue = pin.value.trim();
        if (pinValue && (pinValue.length < 6 || pinValue.length > 8 || /\s/.test(pinValue))) { errEl.textContent = 'PIN must be 6-8 characters without spaces.'; return; }
        createBtn.disabled = true;
        try {
          const created = await api(`/api/v1/clips/${encId}/shares`, { method: 'POST', csrf: true, body: { expiresInDays: days, pin: pinValue || null } });
          pin.value = '';
          newBox.replaceChildren(h('div', { class: 'share-new' },
            h('div', { class: 'label', text: 'New share link – copy it now' }),
            h('div', { class: 'share-url-row' },
              h('span', { class: 'share-url mono', text: created.url }),
              h('button', { class: 'btn btn-sm btn-primary', type: 'button', onclick: () => copyText(created.url) }, icon('copy'), 'Copy')),
            h('div', { class: 'share-meta' },
              h('span', { text: created.expiresAt ? 'Expires ' + formatLocal(created.expiresAt) : 'Never expires' }),
              created.hasPin ? h('span', { text: 'PIN protected' }) : null)));
          sharesList = await api(`/api/v1/clips/${encId}/shares`);
          renderShareList();
          toast('Share link created.', 'ok');
        } catch (err2) {
          if (handleUnauthorized(err2)) return;
          errEl.textContent = err2.message || 'Could not create share link.';
        } finally {
          createBtn.disabled = false;
        }
      });

      renderShareList();
      return h('section', { class: 'panel', id: 'share-panel' },
        h('h2', null, icon('share'), 'Share links'),
        h('p', { class: 'panel-sub', text: 'Create view-only links with optional expiry and PIN protection.' }),
        form, newBox, listHost);
    }

    buildTitleRow();
    buildActions();
    buildMeta();
    buildPlayerControls();
    initPlayer();

    const content = [
      h('a', { class: 'back-link', href: '/', 'data-link': '' }, icon('back'), 'Back to library'),
      h('div', { class: 'detail-layout' },
        h('div', { class: 'detail-main' },
          h('div', null, titleRow, monitorsLine),
          actionsRow,
          playerHost,
          playerControls,
          h('section', { class: 'panel' }, h('h2', null, icon('video'), 'Clip details'), metaGrid, tagsHost)),
        h('div', { class: 'detail-side' }, buildSharePanel()))
    ];
    mount(shell('/', content));
    document.title = (isUntitledClip(clip) ? 'Untitled' : clip.displayTitle) + ' – ' + (state.health?.instanceName || 'ClipStudio Cloud');
  }

  // ---------- devices ----------

  async function renderDevices(seq) {
    let devices;
    try {
      devices = await api('/api/v1/devices');
      if (seq !== renderSeq) return;
    } catch (err) {
      if (handleUnauthorized(err)) return;
      mount(shell('/devices', [h('div', { class: 'panel' }, h('p', { text: 'Could not load devices.' }))]));
      return;
    }

    const tokenHost = h('div');
    const grid = h('div', { class: 'grid-2' });
    const listHost = h('div');
    let current = devices;

    function renderList() {
      if (!current.length) { listHost.replaceChildren(emptyState('No devices yet', 'Add a device to get a token for the ClipStudio desktop app.')); return; }
      listHost.replaceChildren(...current.map((d) => {
        const revoked = !!d.revokedAt;
        const actions = revoked ? [] : [
          h('button', { class: 'btn btn-sm', type: 'button', onclick: () => renameDevice(d) }, icon('pencil'), 'Rename'),
          h('button', { class: 'btn btn-sm btn-danger', type: 'button', onclick: () => revokeDevice(d) }, icon('trash'), 'Revoke')
        ];
        return h('div', { class: 'device-card' + (revoked ? ' revoked' : '') },
          h('div', { class: 'device-head' },
            h('span', { class: 'device-name', text: d.name }),
            revoked ? h('span', { class: 'chip danger' }, h('span', { class: 'dot' }), 'Revoked') : h('span', { class: 'chip teal' }, h('span', { class: 'dot' }), 'Active')),
          h('div', { class: 'device-facts' },
            h('div', null, h('div', { class: 'k', text: 'Created' }), h('div', { class: 'v', text: formatLocal(d.createdAt) })),
            h('div', null, h('div', { class: 'k', text: 'Last seen' }), h('div', { class: 'v', text: d.lastSeenAt ? formatLocal(d.lastSeenAt) : 'Never' })),
            h('div', null, h('div', { class: 'k', text: 'Uploads' }), h('div', { class: 'v', text: String(d.uploads ?? 0) })),
            h('div', null, h('div', { class: 'k', text: 'Active clips' }), h('div', { class: 'v', text: String(d.clipCount ?? 0) })),
            h('div', null, h('div', { class: 'k', text: 'Token prefix' }), h('div', { class: 'v mono', text: d.tokenPrefix + '…' })),
            h('div', null, h('div', { class: 'k', text: 'Last IP' }), h('div', { class: 'v mono', text: d.lastIp || '—' })),
            d.revokedAt ? h('div', null, h('div', { class: 'k', text: 'Revoked' }), h('div', { class: 'v', text: formatLocal(d.revokedAt) })) : null),
          actions.length ? h('div', { class: 'device-actions' }, ...actions) : null);
      }));
    }

    async function refresh() {
      try { current = await api('/api/v1/devices'); renderList(); } catch (e) { if (!handleUnauthorized(e)) toast(e.message || 'Could not refresh devices.', 'error'); }
    }

    async function renameDevice(d) {
      const name = await promptDialog({ title: 'Rename device', label: 'Device name', initial: d.name });
      if (!name || name === d.name) return;
      try {
        await api(`/api/v1/devices/${encodeURIComponent(d.id)}`, { method: 'PATCH', csrf: true, body: { name } });
        await refresh();
        toast('Device renamed.', 'ok');
      } catch (e) {
        if (!handleUnauthorized(e)) toast(e.message || 'Rename failed.', 'error');
      }
    }

    async function revokeDevice(d) {
      const ok = await confirmDialog({ title: `Revoke "${d.name}"?`, message: 'The device token stops working immediately. Clips already uploaded stay in the cloud.', confirmText: 'Revoke', danger: true });
      if (!ok) return;
      try {
        await api(`/api/v1/devices/${encodeURIComponent(d.id)}`, { method: 'DELETE', csrf: true });
        await refresh();
        toast('Device revoked.', 'ok');
      } catch (e) {
        if (!handleUnauthorized(e)) toast(e.message || 'Revoke failed.', 'error');
      }
    }

    const nameInput = h('input', { class: 'input', type: 'text', placeholder: 'e.g. Gaming PC', maxlength: 80, 'aria-label': 'Device name' });
    const addErr = h('div', { class: 'form-error', role: 'alert' });
    const addBtn = h('button', { class: 'btn btn-primary', type: 'submit' }, icon('devices'), 'Add device');
    const addForm = h('form', { class: 'form-row', novalidate: true },
      h('div', { class: 'field', style: { flex: '1 1 220px' } }, h('label', { text: 'New device name' }), nameInput),
      addBtn);
    addForm.addEventListener('submit', async (e) => {
      e.preventDefault();
      addErr.textContent = '';
      const name = nameInput.value.trim();
      if (!name) { addErr.textContent = 'Enter a device name.'; return; }
      addBtn.disabled = true;
      try {
        const res = await api('/api/v1/devices', { method: 'POST', csrf: true, body: { name } });
        nameInput.value = '';
        tokenHost.replaceChildren(h('div', { class: 'token-box' },
          h('div', { class: 'label', text: `Device token for "${res.device.name}" – shown only once` }),
          h('code', { text: res.token }),
          h('div', { class: 'row' },
            h('button', { class: 'btn btn-sm btn-primary', type: 'button', onclick: () => copyText(res.token) }, icon('copy'), 'Copy token'),
            h('span', { class: 'form-hint', text: 'Paste this token into ClipStudio on the device. Keep it secret.' }))));
        await refresh();
        toast('Device added.', 'ok');
      } catch (err) {
        if (handleUnauthorized(err)) return;
        addErr.textContent = err.message || 'Could not add device.';
      } finally {
        addBtn.disabled = false;
      }
    });

    renderList();
    const content = [
      h('div', { class: 'page-head' }, h('div', null, h('h1', { text: 'Devices' }), h('p', { class: 'sub', text: 'Devices upload clips with a personal token. Clips from every device appear together in the library.' }))),
      h('section', { class: 'panel' }, h('h2', null, icon('devices'), 'Add device'), addForm, addErr,
        h('p', { class: 'form-hint', style: { marginTop: '10px' }, text: 'Platform: Windows (ClipStudio desktop app). The token is displayed once after creation.' })),
      tokenHost,
      h('div', { class: 'page-head', style: { marginTop: '22px', marginBottom: '10px' } }, h('div', null, h('h2', { text: 'Registered devices' }))),
      listHost
    ];
    mount(shell('/devices', content));
  }

  // ---------- storage ----------

  async function renderStorage(seq) {
    let data;
    try {
      data = await api('/api/v1/admin/storage');
      if (seq !== renderSeq) return;
    } catch (err) {
      if (handleUnauthorized(err)) return;
      mount(shell('/storage', [h('div', { class: 'panel' }, h('p', { text: 'Could not load storage information.' }))]));
      return;
    }

    const statRefs = {};
    function statCard(key, title, cls = '') {
      const v = h('div', { class: 'v', text: '—' });
      const s = h('div', { class: 's' });
      statRefs[key] = { v, s };
      return h('div', { class: 'stat ' + cls }, h('div', { class: 'k', text: title }), v, s);
    }
    function applyStats(d) {
      statRefs.clips.v.textContent = formatBytes(d.clipsBytes); statRefs.clips.s.textContent = `${d.clipsCount ?? 0} clip${d.clipsCount === 1 ? '' : 's'}`;
      statRefs.trash.v.textContent = formatBytes(d.trashBytes); statRefs.trash.s.textContent = `${d.trashCount ?? 0} in trash`;
      statRefs.thumbs.v.textContent = formatBytes(d.thumbsBytes); statRefs.thumbs.s.textContent = 'Thumbnails';
      statRefs.proxies.v.textContent = formatBytes(d.proxiesBytes); statRefs.proxies.s.textContent = `${d.proxiesCount ?? 0} browser preview${d.proxiesCount === 1 ? '' : 's'}`;
      statRefs.tmp.v.textContent = formatBytes(d.tmpBytes); statRefs.tmp.s.textContent = 'Upload temp files';
      statRefs.db.v.textContent = formatBytes(d.dbBytes); statRefs.db.s.textContent = 'SQLite database';
      statRefs.clipsFree.v.textContent = formatBytes(d.clipsFreeBytes); statRefs.clipsFree.s.textContent = 'Free space on clips medium';
      statRefs.appFree.v.textContent = formatBytes(d.appFreeBytes); statRefs.appFree.s.textContent = 'Free space on appdata medium';
    }

    const resultBox = h('div', { class: 'result-box', style: { display: 'none' } });
    function showResult(text, kind) { resultBox.style.display = ''; resultBox.className = 'result-box ' + (kind || ''); resultBox.textContent = text; }

    async function refreshStats() {
      try { applyStats(await api('/api/v1/admin/storage')); } catch { /* ignore */ }
    }

    async function runAction(btn, fn) {
      btn.disabled = true;
      try {
        const msg = await fn();
        if (msg) showResult(msg, 'ok');
        await refreshStats();
      } catch (e) {
        if (handleUnauthorized(e)) return;
        showResult(e.message || 'Action failed.', 'error');
      } finally {
        btn.disabled = false;
      }
    }

    const btnReindex = h('button', { class: 'btn', type: 'button', onclick: () => runAction(btnReindex, async () => {
      showResult('Rebuilding index from MKV tags…');
      const res = await api('/api/v1/admin/reindex', { method: 'POST', csrf: true });
      let msg = `Rebuilt index: ${res.indexed} clip${res.indexed === 1 ? '' : 's'} (${res.added} new, ${res.updated} updated${res.skipped ? ', ' + res.skipped + ' skipped' : ''}).`;
      if (res.errors?.length) msg += '\n' + res.errors.slice(0, 8).join('\n');
      return msg;
    }) }, icon('refresh'), 'Rebuild index from MKVs');

    const btnProxies = h('button', { class: 'btn', type: 'button', onclick: () => runAction(btnProxies, async () => {
      const res = await api('/api/v1/admin/cache/clear', { method: 'POST', csrf: true, body: { what: 'proxies' } });
      return `Cleared browser preview cache (${formatBytes(res.bytesFreed)} freed).`;
    }) }, icon('trash'), 'Clear proxy cache');

    const btnThumbs = h('button', { class: 'btn', type: 'button', onclick: () => runAction(btnThumbs, async () => {
      const res = await api('/api/v1/admin/cache/clear', { method: 'POST', csrf: true, body: { what: 'thumbs' } });
      return `Cleared thumbnails (${formatBytes(res.bytesFreed)} freed). They are regenerated on demand.`;
    }) }, icon('trash'), 'Clear thumbnails');

    const btnTmp = h('button', { class: 'btn', type: 'button', onclick: () => runAction(btnTmp, async () => {
      const res = await api('/api/v1/admin/cache/clear', { method: 'POST', csrf: true, body: { what: 'tmp' } });
      return `Cleared temporary files (${formatBytes(res.bytesFreed)} freed).`;
    }) }, icon('trash'), 'Clear temp files');

    const btnTrash = h('button', { class: 'btn btn-danger', type: 'button', onclick: async () => {
      const ok = await confirmDialog({ title: 'Empty trash now?', message: 'All clips in the cloud trash are permanently deleted. This cannot be undone.', confirmText: 'Empty trash', danger: true });
      if (!ok) return;
      runAction(btnTrash, async () => {
        const res = await api('/api/v1/admin/trash/empty', { method: 'POST', csrf: true });
        return `Trash emptied: ${res.purged} clip${res.purged === 1 ? '' : 's'} permanently removed.`;
      });
    } }, icon('trash'), 'Empty trash');

    const content = [
      h('div', { class: 'page-head' }, h('div', null, h('h1', { text: 'Storage' }), h('p', { class: 'sub', text: 'Clip storage and appdata usage on the server.' }))),
      h('div', { class: 'stats-grid' },
        statCard('clips', 'Clips', 'accent'),
        statCard('trash', 'Trash', 'warn'),
        statCard('thumbs', 'Thumbnails'),
        statCard('proxies', 'Browser previews'),
        statCard('tmp', 'Temp files'),
        statCard('db', 'Database'),
        statCard('clipsFree', 'Free (clips)'),
        statCard('appFree', 'Free (appdata)')),
      h('section', { class: 'panel', style: { marginTop: '16px' } },
        h('h2', null, icon('storage'), 'Maintenance'),
        h('p', { class: 'panel-sub', text: 'The index is rebuilt from the Matroska tags of the master MKVs. Caches can be cleared at any time – thumbnails and browser previews are regenerated when needed.' }),
        h('div', { class: 'action-list' }, btnReindex, btnTrash, btnProxies, btnThumbs, btnTmp),
        resultBox)
    ];
    mount(shell('/storage', content));
    applyStats(data);
  }

  // ---------- settings ----------

  function renderSettings() {
    const curPass = h('input', { class: 'input', type: 'password', autocomplete: 'current-password', 'aria-label': 'Current password' });
    const newPass = h('input', { class: 'input', type: 'password', autocomplete: 'new-password', 'aria-label': 'New password' });
    const confirmPass = h('input', { class: 'input', type: 'password', autocomplete: 'new-password', 'aria-label': 'Confirm new password' });
    const errEl = h('div', { class: 'form-error', role: 'alert' });
    const okEl = h('div', { class: 'form-error', style: { color: '#a7f3d0' }, role: 'status' });
    const submit = h('button', { class: 'btn btn-primary', type: 'submit' }, icon('lock'), 'Change password');
    const form = h('form', { novalidate: true, style: { display: 'flex', flexDirection: 'column', gap: '12px', maxWidth: '440px' } },
      h('div', { class: 'field' }, h('label', { text: 'Current password' }), curPass),
      h('div', { class: 'field' }, h('label', { text: 'New password (min. 12 characters)' }), newPass),
      h('div', { class: 'field' }, h('label', { text: 'Confirm new password' }), confirmPass),
      errEl, okEl, submit);
    form.addEventListener('submit', async (e) => {
      e.preventDefault();
      errEl.textContent = ''; okEl.textContent = '';
      if (newPass.value.length < 12) { errEl.textContent = 'The new password must be at least 12 characters long.'; return; }
      if (newPass.value !== confirmPass.value) { errEl.textContent = 'The new passwords do not match.'; return; }
      submit.disabled = true;
      try {
        await api('/api/v1/admin/password', { method: 'POST', csrf: true, body: { currentPassword: curPass.value, newPassword: newPass.value } });
        curPass.value = ''; newPass.value = ''; confirmPass.value = '';
        okEl.textContent = 'Password changed. Other sessions were signed out.';
        toast('Password changed.', 'ok');
      } catch (err) {
        if (handleUnauthorized(err)) return;
        errEl.textContent = err.message || 'Could not change password.';
      } finally {
        submit.disabled = false;
      }
    });

    const revokeAllBtn = h('button', { class: 'btn btn-danger', type: 'button', onclick: async () => {
      const ok = await confirmDialog({ title: 'Sign out all sessions?', message: 'Every browser session (including this one) is signed out and must log in again. Device tokens keep working.', confirmText: 'Sign out all', danger: true });
      if (!ok) return;
      try { await api('/api/v1/admin/sessions/revoke-all', { method: 'POST', csrf: true }); } catch { /* session already gone */ }
      state.me = null;
      history.replaceState(null, '', '/login');
      render();
    } }, icon('logout'), 'Sign out all sessions');

    const content = [
      h('div', { class: 'page-head' }, h('div', null, h('h1', { text: 'Settings' }), h('p', { class: 'sub', text: 'Administrator account and instance information.' }))),
      h('section', { class: 'panel' }, h('h2', null, icon('lock'), 'Change password'), form),
      h('section', { class: 'panel' },
        h('h2', null, icon('logout'), 'Sessions'),
        h('p', { class: 'panel-sub', text: 'Sign out everywhere, e.g. after using a shared computer.' }),
        revokeAllBtn),
      h('section', { class: 'panel' },
        h('h2', null, icon('settings'), 'Instance'),
        h('div', { class: 'meta-grid' },
          metaItem('Instance name', state.health?.instanceName),
          metaItem('Version', state.health?.version),
          metaItem('Brand color', state.health?.brandColor),
          metaItem('Account', state.me?.username),
          metaItem('Clips in cloud', state.health?.clips != null ? String(state.health.clips) : null)),
        h('p', { class: 'form-hint', style: { marginTop: '12px' }, text: 'Instance name, colors and the base URL are configured through environment variables on the server (CLIPSTUDIO__*).' }))
    ];
    mount(shell('/settings', content));
  }

  // ---------- boot ----------

  async function boot() {
    try {
      state.health = await api('/api/v1/health');
      applyBranding(state.health);
    } catch { /* the app still works, branding falls back to defaults */ }
    try { state.me = await api('/api/v1/me'); } catch { state.me = null; }

    window.addEventListener('popstate', () => render());
    document.addEventListener('click', (e) => {
      const a = e.target.closest('a[data-link]');
      if (!a) return;
      if (e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || e.button !== 0) return;
      e.preventDefault();
      navigate(a.getAttribute('href'));
    });
    await render();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();
