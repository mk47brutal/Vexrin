// Vexrin page buttons: a small "Download" button that appears over videos and larger images while the
// pointer is over them. Runs as a content script; talks only to the extension's own background worker.
// It never reads page data beyond the element's own address, and never sends anything on its own.
(() => {
  if (window.__fetchlyOverlay) return;
  window.__fetchlyOverlay = true;

  const MIN_VIDEO = { w: 200, h: 120 };
  const MIN_IMAGE = { w: 140, h: 100 };
  let enabled = false;

  function applySettings(s) { enabled = !!(s && s.enabled && s.pageButtons !== false); if (!enabled) hide(true); }
  try {
    chrome.storage.local.get('settings').then((r) => applySettings(r.settings)).catch(() => {});
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area === 'local' && changes.settings) applySettings(changes.settings.newValue);
    });
  } catch { return; }

  // ---- UI (closed shadow root so page styles and scripts cannot touch it) ----
  // Built with DOM calls, not innerHTML: pages that enforce Trusted Types reject string-to-HTML assignments.
  const host = document.createElement('div');
  host.style.cssText = 'all:initial;position:fixed;top:0;left:0;width:0;height:0;z-index:2147483647;';
  const root = host.attachShadow({ mode: 'closed' });
  const style = document.createElement('style');
  style.textContent = `
    button{all:initial;position:fixed;display:none;box-sizing:border-box;cursor:pointer;
      font:600 12px/1 "Segoe UI",system-ui,sans-serif;color:#fff;background:#2563eb;
      padding:8px 12px;border-radius:999px;box-shadow:0 2px 8px rgba(0,0,0,.35);
      white-space:nowrap;user-select:none;touch-action:none}
    button:hover{background:#1d4ed8}
    button[data-dragging]{cursor:grabbing;box-shadow:0 4px 14px rgba(0,0,0,.45)}
    button[data-state=ok]{background:#15803d}
    button[data-state=bad]{background:#b91c1c}`;
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = 'Download with Vexrin';
  button.title = 'Click to download. Drag to move the button (remembered for this site).';
  root.append(style, button);

  let target = null;
  let hideTimer = 0;
  let overButton = false;

  // ---- Where the button sits on a video or image: a spot relative to it, remembered per site ----
  // x = 0 left edge ... 1 right edge, y = 0 top ... 1 bottom (inside an 8 px margin). Default: top right.
  const POSITIONS_KEY = 'buttonPositions';
  const MAX_SITES = 200;
  const site = location.hostname;
  let spot = { x: 1, y: 0 };
  try {
    chrome.storage.local.get(POSITIONS_KEY).then((r) => {
      const saved = r && r[POSITIONS_KEY] && r[POSITIONS_KEY][site];
      if (saved && Number.isFinite(saved.x) && Number.isFinite(saved.y)) {
        spot = { x: Math.min(1, Math.max(0, saved.x)), y: Math.min(1, Math.max(0, saved.y)) };
        if (target) place();
      }
    }).catch(() => {});
  } catch { /* storage unavailable: default spot */ }

  function saveSpot() {
    try {
      chrome.storage.local.get(POSITIONS_KEY).then((r) => {
        const all = Object.assign({}, r && r[POSITIONS_KEY]);
        delete all[site];
        all[site] = { x: Math.round(spot.x * 1000) / 1000, y: Math.round(spot.y * 1000) / 1000 };
        const sites = Object.keys(all);
        for (const old of sites.slice(0, Math.max(0, sites.length - MAX_SITES))) delete all[old];
        return chrome.storage.local.set({ [POSITIONS_KEY]: all });
      }).catch(() => {});
    } catch { /* best effort */ }
  }

  function mount() {
    const parent = document.fullscreenElement && document.fullscreenElement.tagName !== 'VIDEO'
      ? document.fullscreenElement : document.documentElement;
    try { if (host.parentNode !== parent) parent.appendChild(host); } catch { /* ignore */ }
  }

  /** Everything under the pointer, including inside open shadow roots (many custom video players live there). */
  function elementsAt(x, y) {
    const out = [];
    const seen = new Set();
    const walk = (scope) => {
      for (const el of scope.elementsFromPoint(x, y)) {
        if (seen.has(el)) continue;
        seen.add(el);
        if (el.shadowRoot) walk(el.shadowRoot);   // inner elements first: they sit on top of their host
        out.push(el);
      }
    };
    walk(document);
    return out;
  }

  function describe(el) {
    if (el instanceof HTMLVideoElement) {
      const r = el.getBoundingClientRect();
      if (r.width < MIN_VIDEO.w || r.height < MIN_VIDEO.h) return null;
      return { el, kind: 'video', label: 'Download video' };
    }
    if (el instanceof HTMLImageElement) {
      const r = el.getBoundingClientRect();
      if (r.width < MIN_IMAGE.w || r.height < MIN_IMAGE.h) return null;
      const src = el.currentSrc || el.src;
      if (!/^https?:/i.test(src)) return null;
      return { el, kind: 'image', label: 'Download image' };
    }
    return null;
  }

  /**
   * The largest visible video whose box contains the point, described, or null. Only looks at the page's own
   * <video> elements (cheap even on large pages); videos inside shadow roots are found by elementsAt.
   */
  function videoAt(x, y) {
    const videos = document.getElementsByTagName('video');
    let best = null;
    let bestArea = 0;
    for (const v of videos) {
      const r = v.getBoundingClientRect();
      if (x < r.left || x > r.right || y < r.top || y > r.bottom) continue;
      const style = getComputedStyle(v);
      if (style.visibility === 'hidden' || style.display === 'none' || Number(style.opacity) === 0) continue;
      const t = describe(v);
      const area = r.width * r.height;
      if (t && area > bestArea) { best = t; bestArea = area; }
    }
    return best;
  }

  function sourceOf(t) {
    const src = t.el.currentSrc || t.el.src || '';
    return /^https?:/i.test(src) ? src : '';
  }

  function place() {
    if (!target) return;
    const r = target.el.getBoundingClientRect();
    const visible = r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth;
    if (!visible || !target.el.isConnected) { hide(true); return; }
    button.style.display = 'block';
    const w = button.offsetWidth || 150;
    const h = button.offsetHeight || 28;
    const wantLeft = r.left + 8 + spot.x * Math.max(0, r.width - w - 16);
    const wantTop = r.top + 8 + spot.y * Math.max(0, r.height - h - 16);
    const left = Math.min(Math.max(8, wantLeft), Math.max(8, innerWidth - w - 8));
    const top = Math.min(Math.max(8, wantTop), Math.max(8, innerHeight - h - 8));
    button.style.left = left + 'px';
    button.style.top = top + 'px';
  }

  // ---- Dragging: press and move more than a few pixels; a plain click still downloads ----
  const DRAG_THRESHOLD = 5;
  let drag = null;          // { startX, startY, offsetX, offsetY, moved }
  let suppressClick = false;

  button.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || !target) return;
    const b = button.getBoundingClientRect();
    drag = { startX: e.clientX, startY: e.clientY, offsetX: e.clientX - b.left, offsetY: e.clientY - b.top, moved: false };
    try { button.setPointerCapture(e.pointerId); } catch { /* not supported */ }
  });

  button.addEventListener('pointermove', (e) => {
    if (!drag || !target) return;
    if (!drag.moved && Math.hypot(e.clientX - drag.startX, e.clientY - drag.startY) < DRAG_THRESHOLD) return;
    drag.moved = true;
    button.dataset.dragging = '';
    e.preventDefault();
    e.stopPropagation();
    const r = target.el.getBoundingClientRect();
    const w = button.offsetWidth || 150;
    const h = button.offsetHeight || 28;
    const spanX = Math.max(1, r.width - w - 16);
    const spanY = Math.max(1, r.height - h - 16);
    spot = {
      x: Math.min(1, Math.max(0, (e.clientX - drag.offsetX - r.left - 8) / spanX)),
      y: Math.min(1, Math.max(0, (e.clientY - drag.offsetY - r.top - 8) / spanY)),
    };
    place();
  });

  function endDrag(e) {
    if (!drag) return;
    const moved = drag.moved;
    drag = null;
    delete button.dataset.dragging;
    try { button.releasePointerCapture(e.pointerId); } catch { /* already released */ }
    if (moved) {
      suppressClick = true;   // the click that follows a drag must not download
      setTimeout(() => { suppressClick = false; }, 0);
      saveSpot();
    }
  }
  button.addEventListener('pointerup', endDrag);
  button.addEventListener('pointercancel', endDrag);

  function show(t) {
    if (!enabled) return;
    clearTimeout(hideTimer);
    if (!target || target.el !== t.el) {
      target = t;
      button.dataset.state = '';
      button.textContent = t.label + ' with Vexrin';
      mount();
    }
    place();
  }

  function hide(now) {
    clearTimeout(hideTimer);
    const run = () => {
      if (overButton && !now) return;
      target = null;
      button.style.display = 'none';
    };
    if (now) run(); else hideTimer = setTimeout(run, 700);
  }

  let lastMove = 0;
  document.addEventListener('pointermove', (e) => {
    if (!enabled || drag) return;   // while dragging, the button stays with its video
    const now = performance.now();
    if (now - lastMove < 80) return;
    lastMove = now;

    // Resolve what's under the pointer, preferring a video over an image. Sites like Instagram lay a poster
    // <img> (or a transparent tap layer) over the <video>, so the top hit is often not the video itself;
    // returning on the first hit would show an "image" button and never find the video underneath.
    let vid = null, img = null;
    for (const el of elementsAt(e.clientX, e.clientY)) {
      if (el === host) return; // pointer is on our button
      const t = describe(el);
      if (!t) continue;
      if (t.kind === 'video') { vid = t; break; }
      if (!img) img = t; // keep the image, but keep looking for a video stacked under it
    }
    // Players such as YouTube's cover the <video> with control layers, and a video (or a parent) with
    // pointer-events:none never shows up in elementsFromPoint. Fall back to where videos are on screen.
    if (!vid) { const v = videoAt(e.clientX, e.clientY); if (v) vid = v; }
    const t = vid || img;
    if (t) { show(t); return; }
    if (target) hide(false);
  }, { passive: true, capture: true });

  addEventListener('scroll', () => { if (target) place(); }, { passive: true, capture: true });
  addEventListener('resize', () => { if (target) place(); }, { passive: true });
  document.addEventListener('fullscreenchange', () => { mount(); });
  button.addEventListener('pointerenter', () => { overButton = true; clearTimeout(hideTimer); });
  button.addEventListener('pointerleave', () => { if (drag) return; overButton = false; hide(false); });

  function flash(text, state) {
    button.textContent = text;
    button.dataset.state = state;
    place();
    setTimeout(() => { if (target) { button.dataset.state = ''; button.textContent = target.label + ' with Vexrin'; place(); } }, 2500);
  }

  button.addEventListener('click', async (e) => {
    e.preventDefault();
    e.stopPropagation();
    if (suppressClick) { suppressClick = false; return; }
    if (!target) return;
    button.textContent = 'Sending...';
    try {
      const reply = await chrome.runtime.sendMessage({
        type: 'fetchly-download',
        kind: target.kind,
        url: sourceOf(target),
        pageUrl: location.href,
      });
      flash(reply?.message || (reply?.ok ? 'Sent to Vexrin' : 'Could not send'), reply?.ok ? 'ok' : 'bad');
    } catch {
      flash('Reload the page to use Vexrin', 'bad'); // extension was updated or reloaded
    }
  }, true);
})();
