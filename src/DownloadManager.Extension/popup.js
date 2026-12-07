import { loadSettings, saveSettings } from './lib/settings.js';
import { sendCommand as sendOnce, describeError, createNativeSession } from './lib/native.js';

// The popup refreshes every 2 s: keep one native-host process for its lifetime instead of starting one per request.
const session = createNativeSession();
const sendCommand = (command, payload = {}, options = {}) => sendOnce(command, payload, { ...options, send: session.send });
addEventListener('pagehide', () => session.close());
import { isHttpUrl } from './lib/eligibility.js';
import { buildBrowserContext } from './lib/context.js';
import { getCaptures } from './lib/captures.js';
import { fileNameFromUrl } from './lib/media-sniffer.js';
import { YOUTUBE_FORMATS, canonicalYouTubeUrl, isYouTubeVideoUrl, normalizeYouTubeFormat } from './lib/youtube.js';

const $ = (id) => document.getElementById(id);
let connected = false;

function setPill(text, kind) {
  const el = $('conn');
  el.textContent = text;
  el.className = 'pill ' + kind;
}

function showMessage(text, bad = false) {
  const el = $('msg');
  el.textContent = text;
  el.style.color = bad ? 'var(--bad)' : 'var(--muted)';
}

function formatBytes(n) {
  if (!(n >= 0)) return '';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
  return `${i === 0 ? n : n.toFixed(1)} ${units[i]}`;
}

function actionButton(label, command, id) {
  const b = document.createElement('button');
  b.type = 'button';
  b.textContent = label;
  b.addEventListener('click', async () => {
    const r = await sendCommand(command, { id });
    if (!r.ok) showMessage(describeError(r.error), true);
    refresh();
  });
  return b;
}

function renderRecent(downloads) {
  const list = $('recent');
  list.replaceChildren();
  if (!downloads.length) {
    const li = document.createElement('li');
    li.className = 'muted';
    li.textContent = 'No downloads yet.';
    list.append(li);
    return;
  }
  for (const d of downloads) {
    // File names come from remote servers: only ever use textContent.
    const li = document.createElement('li');
    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = d.fileName;
    name.title = d.fileName;

    const meta = document.createElement('div');
    meta.className = 'meta';
    const pct = typeof d.percent === 'number' ? ` - ${d.percent.toFixed(0)}%` : '';
    meta.textContent = `${d.status}${pct}${d.totalBytes >= 0 ? ' - ' + formatBytes(d.totalBytes) : ''}`;

    li.append(name, meta);
    if (d.status === 'downloading') {
      const p = document.createElement('progress');
      p.max = 100;
      if (typeof d.percent === 'number') p.value = d.percent;
      li.append(p);
    }

    const actions = document.createElement('div');
    actions.className = 'row';
    if (d.status === 'downloading') actions.append(actionButton('Pause', 'pause_download', d.id));
    if (['paused', 'failed', 'queued', 'cancelled'].includes(d.status)) actions.append(actionButton('Resume', 'resume_download', d.id));
    if (['downloading', 'paused', 'queued'].includes(d.status)) actions.append(actionButton('Cancel', 'cancel_download', d.id));
    if (actions.children.length) li.append(actions);
    list.append(li);
  }
}

let activeTab = null;
let popupSettings = null;
let ytBound = false;

async function renderMedia() {
  const section = $('mediaSection');
  const list = $('media');
  const note = $('mediaNote');
  const { items, streams } = activeTab?.id != null ? await getCaptures(activeTab.id) : { items: [], streams: 0 };
  section.hidden = items.length === 0 && streams === 0;
  list.replaceChildren();

  for (const c of items) {
    const li = document.createElement('li');
    const info = document.createElement('div');
    info.className = 'info';
    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = fileNameFromUrl(c.url); // remote data: textContent only
    name.title = c.url;
    const meta = document.createElement('div');
    meta.className = 'meta';
    meta.textContent = `${c.kind}${c.size >= 0 ? ' - ' + formatBytes(c.size) : ''}`;
    info.append(name, meta);

    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'primary';
    b.textContent = 'Download';
    b.addEventListener('click', async () => {
      const context = await buildBrowserContext(c.url, activeTab?.url);
      const r = await sendCommand('add_download', { url: c.url, source: 'popup-media', ...context });
      if (r.ok) { b.textContent = r.data.duplicate ? 'Queued' : 'Sent'; b.disabled = true; }
      else showMessage(describeError(r.error), true);
      refresh();
    });
    li.append(info, b);
    list.append(li);
  }

  // A streamed (HLS/DASH) video has no single file to grab: Vexrin reads it from the page with yt-dlp instead.
  if (streams > 0 && isHttpUrl(activeTab?.url) && !isYouTubeVideoUrl(activeTab.url)) {
    const li = document.createElement('li');
    const info = document.createElement('div');
    info.className = 'info';
    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = 'Streamed video on this page';
    const meta = document.createElement('div');
    meta.className = 'meta';
    meta.textContent = 'HLS/DASH - saved as one file by Vexrin';
    info.append(name, meta);
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'primary';
    b.textContent = 'Choose quality';
    b.addEventListener('click', () => showQualities(activeTab.url, 'popup-stream'));
    li.append(info, b);
    list.append(li);
  }

  note.hidden = true;
  note.textContent = '';
}

/** IDM-style picker: asks Vexrin which qualities the page's video really has, then downloads the one clicked. */
async function showQualities(pageUrl, source) {
  const section = $('qualitySection');
  const list = $('qualities');
  const status = $('qualityStatus');
  section.hidden = false;
  list.replaceChildren();
  $('qualityTitle').textContent = 'Choose quality';
  status.textContent = 'Reading the video on this page...';

  const context = await buildBrowserContext(pageUrl, pageUrl);
  const r = await sendCommand('probe_media', { url: pageUrl, ...context });
  if (!r.ok) { status.textContent = describeError(r.error); return; }

  const { title, duration, qualities = [] } = r.data;
  $('qualityTitle').textContent = title || 'Choose quality';           // remote text: textContent only
  status.textContent = qualities.length
    ? (duration ? `Length ${formatDuration(duration)}. Sizes are estimates.` : 'Sizes are estimates.')
    : 'No downloadable video was found on this page.';

  for (const q of qualities) {
    const li = document.createElement('li');
    const info = document.createElement('div');
    info.className = 'info';
    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = q.label;
    const meta = document.createElement('div');
    meta.className = 'meta';
    meta.textContent = q.bytes > 0 ? '~' + formatBytes(q.bytes) : 'size unknown';
    info.append(name, meta);
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'primary';
    b.textContent = 'Download';
    b.addEventListener('click', async () => {
      b.disabled = true;
      const add = await sendCommand('add_download', { url: pageUrl, source, media: q.id, ...context });
      if (add.ok) b.textContent = add.data.duplicate ? 'Queued' : 'Sent';
      else { b.disabled = false; showMessage(describeError(add.error), true); }
      refresh();
    });
    li.append(info, b);
    list.append(li);
  }
}

function formatDuration(seconds) {
  const s = Math.round(seconds);
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
  return (h ? `${h}:${String(m).padStart(2, '0')}` : `${m}`) + ':' + String(r).padStart(2, '0');
}

function renderYouTube(settings) {
  const section = $('ytSection');
  section.hidden = !isYouTubeVideoUrl(activeTab?.url);
  if (section.hidden) return;

  const select = $('ytFormat');
  if (!select.options.length) {
    for (const f of YOUTUBE_FORMATS) select.add(new Option(f.label, f.id));
    select.value = normalizeYouTubeFormat(settings.youtubeFormat);
  }

  if (ytBound) return;
  ytBound = true;
  $('ytMore').addEventListener('click', () => showQualities(canonicalYouTubeUrl(activeTab.url), 'popup-youtube'));
  $('ytGo').addEventListener('click', async () => {
    const button = $('ytGo');
    const r = await sendCommand('add_download', {
      url: canonicalYouTubeUrl(activeTab.url), media: select.value, source: 'popup-youtube',
    });
    if (r.ok) { button.textContent = r.data.duplicate ? 'Queued' : 'Sent'; button.disabled = true; }
    else showMessage(describeError(r.error), true);
    refresh();
  });
}

let refreshing = false;
async function refresh() {
  if (refreshing) return;
  refreshing = true;
  try { await refreshOnce(); } finally { refreshing = false; }
}

async function refreshOnce() {
  const ping = await sendCommand('ping', {}, { timeoutMs: 5000 });
  const hint = $('hint');

  if (!ping.ok) {
    connected = false;
    setPill('Host missing', 'bad');
    hint.hidden = false;
    hint.textContent = describeError(ping.error);
    renderRecent([]);
    return;
  }
  if (!ping.data.appConnected) {
    connected = false;
    setPill('App not running', 'warn');
    hint.hidden = false;
    hint.textContent = 'Start Vexrin. It also starts automatically when you send it a download.';
    renderRecent([]);
    return;
  }

  connected = true;
  setPill('Connected', 'ok');
  hint.hidden = true;
  const recent = await sendCommand('get_recent_downloads', { limit: 8 });
  if (recent.ok) renderRecent(recent.data.downloads ?? []);
}

async function init() {
  const settings = await loadSettings();
  popupSettings = settings;
  $('enabled').checked = settings.enabled;
  $('enabled').addEventListener('change', async (e) => {
    await saveSettings({ enabled: e.target.checked });
  });

  $('addForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const url = $('url').value.trim();
    if (!isHttpUrl(url)) { showMessage('Only http and https links are supported.', true); return; }
    const r = await sendCommand('add_download', { url, source: 'popup' });
    if (r.ok) {
      showMessage(r.data.duplicate ? 'Already in Vexrin.' : 'Added to Vexrin.');
      $('url').value = '';
    } else {
      showMessage(describeError(r.error), true);
    }
    refresh();
  });

  $('openFolder').addEventListener('click', async () => {
    const r = await sendCommand('open_downloads_folder');
    if (!r.ok) showMessage(describeError(r.error), true);
  });

  $('options').addEventListener('click', (e) => { e.preventDefault(); chrome.runtime.openOptionsPage(); });

  try { [activeTab] = await chrome.tabs.query({ active: true, currentWindow: true }); } catch { activeTab = null; }
  renderYouTube(settings);
  await refresh();
  await renderMedia();
  setInterval(() => { if (connected) refresh(); renderMedia(); }, 2000);
}

init();
