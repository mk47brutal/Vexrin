// Vexrin integration - MV3 service worker.
// Event listeners must be registered synchronously at the top level so the worker can be woken by them.
import { loadSettings, saveSettings } from './lib/settings.js';
import { uniqueHttpUrls, isStreamingManifest, isHttpUrl } from './lib/eligibility.js';
import { sendCommand, describeError } from './lib/native.js';
import { buildBrowserContext } from './lib/context.js';
import { createInterceptor } from './lib/interceptor.js';
import { isMagnetLink } from './lib/torrents.js';
import { classifyResponse, pickBest } from './lib/media-sniffer.js';
import { record, clear, getCaptures } from './lib/captures.js';
import { collectMediaOnPage, collectSelectedLinks, collectDownloadLinksOnPage } from './lib/page-scan.js';
import { YOUTUBE_FORMATS, YOUTUBE_URL_PATTERNS, canonicalYouTubeUrl, isYouTubeVideoUrl, normalizeYouTubeFormat } from './lib/youtube.js';

const MENU = Object.freeze({
  link: 'fetchly-link',
  media: 'fetchly-media',
  selection: 'fetchly-selection',
  page: 'fetchly-page',
  pageLinks: 'fetchly-page-links',
  ytPage: 'fetchly-yt-page',
  ytLink: 'fetchly-yt-link',
});

function notify(title, message) {
  chrome.notifications.create({ type: 'basic', iconUrl: 'icons/icon128.png', title, message: message || ' ' });
}

function createMenus() {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: MENU.link, title: 'Download link with Vexrin', contexts: ['link'] });
    chrome.contextMenus.create({ id: MENU.media, title: 'Download media with Vexrin', contexts: ['video', 'audio'] });
    chrome.contextMenus.create({ id: MENU.selection, title: 'Download links in selection with Vexrin', contexts: ['selection'] });
    chrome.contextMenus.create({ id: MENU.page, title: 'Find downloadable media on this page', contexts: ['page'] });
    chrome.contextMenus.create({ id: MENU.pageLinks, title: 'Find downloadable links on this page', contexts: ['page'] });

    chrome.contextMenus.create({
      id: MENU.ytPage, title: 'Download this YouTube video with Vexrin', contexts: ['page'],
      documentUrlPatterns: [...YOUTUBE_URL_PATTERNS],
    });
    chrome.contextMenus.create({
      id: MENU.ytLink, title: 'Download YouTube video with Vexrin', contexts: ['link'],
      targetUrlPatterns: [...YOUTUBE_URL_PATTERNS],
    });
    for (const [parentId, contexts] of [[MENU.ytPage, ['page']], [MENU.ytLink, ['link']]]) {
      for (const f of YOUTUBE_FORMATS) {
        chrome.contextMenus.create({ id: `${parentId}|${f.id}`, parentId, title: f.label, contexts });
      }
    }
  });
}

/**
 * The integration switch is opt-in, but an extension whose buttons never appear until the user finds a switch
 * feels broken. If the user has never saved settings and the Vexrin app answers the native host, turn it on.
 * A deliberate "off" stays off: settings are only written when none exist yet.
 */
async function enableWhenVexrinIsInstalled() {
  try {
    const { settings } = await chrome.storage.local.get('settings');
    if (settings) return false;
    const reply = await sendCommand('ping');
    if (!reply.ok) return false;
    await saveSettings({ enabled: true });
    return true;
  } catch {
    return false;
  }
}

chrome.runtime.onInstalled.addListener(async (details) => {
  createMenus();
  const enabled = await enableWhenVexrinIsInstalled();
  if (details.reason === 'install' && !enabled) chrome.runtime.openOptionsPage();
});

// ---------------------------------------------------------------------------
// Intelligent browser-download interception
// ---------------------------------------------------------------------------
// Recent response metadata lets the detector see server evidence that is not present on
// chrome.downloads.DownloadItem: Content-Disposition, the final MIME type and the request method.
const responseHints = new Map();
const MAX_RESPONSE_HINTS = 800;
const RESPONSE_HINT_TTL_MS = 60_000;

function headerValue(headers, name) {
  const wanted = name.toLowerCase();
  return (headers ?? []).find((h) => String(h?.name ?? '').toLowerCase() === wanted)?.value ?? '';
}

function rememberResponse(details) {
  const { url, responseHeaders: headers } = details;
  if (!isHttpUrl(url)) return;
  const contentLength = Number(headerValue(headers, 'content-length'));
  responseHints.set(url, {
    mime: headerValue(headers, 'content-type'),
    contentDisposition: headerValue(headers, 'content-disposition'),
    size: Number.isFinite(contentLength) && contentLength > 0 ? contentLength : -1,
    method: details.method,
    seenAt: Date.now(),
  });

  if (responseHints.size > MAX_RESPONSE_HINTS) {
    const oldest = [...responseHints.entries()]
      .sort((a, b) => a[1].seenAt - b[1].seenAt)
      .slice(0, Math.ceil(MAX_RESPONSE_HINTS * 0.2));
    for (const [key] of oldest) responseHints.delete(key);
  }
}

function getResponseHint(url) {
  const hint = responseHints.get(url);
  if (!hint) return undefined;
  if (Date.now() - hint.seenAt > RESPONSE_HINT_TTL_MS) {
    responseHints.delete(url);
    return undefined;
  }
  return hint;
}

chrome.webRequest.onHeadersReceived.addListener(
  rememberResponse,
  { urls: ['http://*/*', 'https://*/*'], types: ['main_frame', 'sub_frame', 'xmlhttprequest', 'other', 'media'] },
  ['responseHeaders'],
);

chrome.webRequest.onBeforeRedirect.addListener(
  // Keep the redirecting response's metadata attached to the original URL as well, so signed-download chains
  // that change URL before downloads.onCreated can still be recognised.
  rememberResponse,
  { urls: ['http://*/*', 'https://*/*'], types: ['main_frame', 'sub_frame', 'xmlhttprequest', 'other'] },
  ['responseHeaders'],
);

const interceptor = createInterceptor({
  downloads: chrome.downloads,
  loadSettings,
  getHint: (item) => getResponseHint(item.finalUrl) ?? getResponseHint(item.url),
  buildContext: (url, referrer) => buildBrowserContext(url, referrer),
  send: sendCommand,
  notify,
  describeError,
  storage: chrome.storage.session,
});

// Evaluate immediately for obvious attachments, then re-check once the browser has resolved the file name,
// final URL and MIME type (catches signed URLs without taking over ordinary pages).
// The browser's own download is only cancelled after Vexrin has accepted it - see lib/interceptor.js.
chrome.downloads.onCreated.addListener((item) => { interceptor.onCreated(item); });
chrome.downloads.onChanged.addListener((delta) => { interceptor.onChanged(delta); });
chrome.downloads.onErased.addListener((id) => { interceptor.onErased(id); });

// ---------------------------------------------------------------------------
// Video / audio detection (network responses seen per tab)
// ---------------------------------------------------------------------------
async function refreshBadge(tabId) {
  try {
    const { items } = await getCaptures(tabId);
    await chrome.action.setBadgeBackgroundColor({ tabId, color: '#2563eb' });
    await chrome.action.setBadgeText({ tabId, text: items.length ? String(Math.min(items.length, 99)) : '' });
  } catch { /* tab closed */ }
}

chrome.webRequest.onResponseStarted.addListener(
  async (details) => {
    if (details.tabId < 0) return;
    const hit = classifyResponse(details);
    if (!hit) return;
    const settings = await loadSettings();
    if (!settings.enabled || !settings.sniffMedia) return;
    await record(details.tabId, hit);
    refreshBadge(details.tabId);
  },
  { urls: ['http://*/*', 'https://*/*'], types: ['media', 'xmlhttprequest', 'other'] },
  ['responseHeaders'],
);

chrome.webNavigation?.onCommitted?.addListener((d) => {
  if (d.frameId === 0) { clear(d.tabId).then(() => refreshBadge(d.tabId)); }
});
chrome.tabs.onRemoved.addListener((tabId) => { clear(tabId); });

// ---------------------------------------------------------------------------
// Messages from the page button (content script)
// ---------------------------------------------------------------------------
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (sender.id !== chrome.runtime.id) return false;
  if (msg?.type === 'vexrin-magnet') {
    handleMagnet(msg.magnet).then(sendResponse, () => sendResponse({ handled: false }));
    return true;
  }
  if (msg?.type !== 'fetchly-download') return false;
  handlePageButton(msg, sender).then(sendResponse, () => sendResponse({ ok: false, message: 'Something went wrong.' }));
  return true;
});

/**
 * A magnet link was clicked (or chosen from the menu). Vexrin shows its file list. Returns { handled: false } when
 * the browser should open the link itself (integration off, torrents off, or Vexrin unreachable with fallback on).
 */
async function handleMagnet(magnet) {
  const settings = await loadSettings();
  if (!settings.enabled || !settings.torrents || !isMagnetLink(magnet)) return { handled: false };
  const result = await sendCommand('add_torrent', { magnet, source: 'magnet-link' });
  if (result.ok) {
    if (settings.notifyOnSend) {
      notify(result.data?.duplicate ? 'Torrent already in Vexrin' : 'Torrent opened in Vexrin', result.data?.fileName || 'Choose the files in Vexrin');
    }
    return { handled: true };
  }
  if (settings.fallbackToBrowser) return { handled: false };
  notify('Torrent not opened', describeError(result.error));
  return { handled: true };
}

/** add_download with the browser's cookies / user agent / referrer, so logged-in and hotlink-protected files work. */
async function addDownload(url, source, referrer, extra = {}) {
  const context = await buildBrowserContext(url, referrer);
  return sendCommand('add_download', { url, source, ...context, ...extra });
}

async function handlePageButton(msg, sender) {
  const settings = await loadSettings();
  if (!settings.enabled) return { ok: false, message: 'Vexrin integration is off.' };

  const pageUrl = isHttpUrl(msg.pageUrl) ? msg.pageUrl : sender.tab?.url;
  if (msg.kind !== 'image') {
    const youtube = [msg.pageUrl, sender.tab?.url].find((u) => isYouTubeVideoUrl(u));
    if (youtube) return sendMediaPage(youtube, settings.youtubeFormat, 'page-button');
  }

  let url = isHttpUrl(msg.url) && !isStreamingManifest(msg.url) ? msg.url : '';
  if (!url && msg.kind !== 'image') {
    // A blob: or HLS/DASH player: prefer a whole file the page loaded (faster, multi-connection); otherwise let
    // Vexrin read the video from the page itself with yt-dlp, like IDM does for streamed video.
    const { items } = await getCaptures(sender.tab?.id);
    url = (pickBest(items, 'video') ?? pickBest(items, 'audio'))?.url ?? '';
    if (!url && isHttpUrl(pageUrl)) return sendMediaPage(pageUrl, settings.youtubeFormat, 'page-button');
  }
  if (!url) return { ok: false, message: 'This image has no downloadable address.' };

  return reply(await addDownload(url, 'page-button', pageUrl));
}

/** Popup / notification text for an add_download result. */
function reply(r) {
  if (!r.ok) return { ok: false, message: describeError(r.error) };
  if (r.data.refreshed) return { ok: true, message: 'Download address updated in Vexrin' };
  if (r.data.duplicate) return { ok: true, message: 'Already in Vexrin' };
  return { ok: true, message: r.data.downloadedBefore ? 'Sent to Vexrin (downloaded before)' : 'Sent to Vexrin' };
}

/**
 * Asks Vexrin to download the video on a page with yt-dlp: YouTube, or any other site whose player streams
 * (HLS/DASH) or plays from a blob: URL. The page's cookies and user agent go along, so signed-in videos work.
 */
async function sendMediaPage(url, format, source) {
  const link = isYouTubeVideoUrl(url) ? canonicalYouTubeUrl(url) : (isHttpUrl(url) ? url : '');
  if (!link) return { ok: false, message: 'This page has no address Vexrin can open.' };
  return reply(await addDownload(link, source, url, { media: normalizeYouTubeFormat(format) }));
}

async function sendUrls(urls, source, referrer) {
  const settings = await loadSettings();
  if (!settings.enabled) {
    notify('Vexrin integration is off', 'Turn it on in the Vexrin popup or settings.');
    return;
  }

  const list = uniqueHttpUrls(urls);
  if (list.length === 0) {
    notify('Nothing to download', 'No http(s) link was found.');
    return;
  }

  let added = 0;
  let duplicates = 0;
  let again = 0;
  let lastError = null;
  for (const url of list) {
    const r = await addDownload(url, source, referrer);
    if (r.ok) {
      if (r.data.duplicate) duplicates++; else added++;
      if (r.data.downloadedBefore) again++;
    } else {
      lastError = r.error;
      // Every remaining link would fail the same way; stop instead of waiting on the host once per link.
      if (['host_not_installed', 'host_not_allowed', 'app_unavailable', 'timeout', 'license_required'].includes(r.error.code)) break;
    }
  }

  if (lastError && added === 0 && duplicates === 0) {
    notify('Could not send to Vexrin', describeError(lastError));
  } else if (settings.notifyOnSend) {
    const parts = [];
    if (added) parts.push(`${added} added`);
    if (duplicates) parts.push(`${duplicates} already queued`);
    if (again) parts.push(`${again} downloaded before`);
    if (lastError) parts.push('some failed: ' + describeError(lastError));
    notify('Vexrin', parts.join(', '));
  }
}

async function runScan(tabId, func) {
  try {
    const [injection] = await chrome.scripting.executeScript({ target: { tabId }, func });
    return injection?.result;
  } catch {
    return undefined;
  }
}

function explainNoMedia(scan) {
  if (scan?.drm) return 'This page uses DRM-protected media. Vexrin cannot and will not download it.';
  if (scan && (scan.blobCount > 0 || scan.manifestCount > 0)) {
    return 'This page streams its video. Use "Download media with Vexrin" on the video, or the button over it.';
  }
  return 'No directly downloadable audio or video was found on this page.';
}

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const [menuId, ytFormat] = String(info.menuItemId).split('|');
  if (ytFormat && (menuId === MENU.ytPage || menuId === MENU.ytLink)) {
    const settings = await loadSettings();
    if (!settings.enabled) {
      notify('Vexrin integration is off', 'Turn it on in the Vexrin popup or settings.');
      return;
    }
    const url = menuId === MENU.ytLink ? info.linkUrl : (info.pageUrl ?? tab?.url);
    const r = await sendMediaPage(url, ytFormat, 'context-menu');
    if (!r.ok) notify('Could not send to Vexrin', r.message);
    else if (settings.notifyOnSend) notify('Vexrin', r.message);
    return;
  }

  switch (info.menuItemId) {
    case MENU.link:
      if (isMagnetLink(info.linkUrl)) {
        const settings = await loadSettings();
        if (!settings.enabled) { notify('Vexrin integration is off', 'Turn it on in the Vexrin popup or settings.'); break; }
        const result = await sendCommand('add_torrent', { magnet: info.linkUrl, source: 'context-menu' });
        if (!result.ok) notify('Torrent not opened', describeError(result.error));
        break;
      }
      await sendUrls([info.linkUrl], 'context-menu', info.pageUrl);
      break;

    case MENU.media: {
      const src = info.srcUrl ?? '';
      if (src.startsWith('blob:') || isStreamingManifest(src) || !isHttpUrl(src)) {
        // Streamed video: download it from the page with yt-dlp instead.
        const settings = await loadSettings();
        const r = await sendMediaPage(info.pageUrl ?? tab?.url, settings.youtubeFormat, 'context-menu');
        notify(r.ok ? 'Vexrin' : 'Could not send to Vexrin', r.message);
      } else {
        await sendUrls([src], 'context-menu', info.pageUrl);
      }
      break;
    }

    case MENU.selection: {
      const links = tab?.id != null ? await runScan(tab.id, collectSelectedLinks) : undefined;
      if (links?.length) await sendUrls(links, 'selection', tab?.url);
      else notify('Nothing to download', 'No http(s) links were found in the selection.');
      break;
    }

    case MENU.page: {
      const scan = tab?.id != null ? await runScan(tab.id, collectMediaOnPage) : undefined;
      if (scan?.urls?.length) await sendUrls(scan.urls, 'page-scan', tab?.url);
      else if (scan && !scan.drm && (scan.blobCount > 0 || scan.manifestCount > 0) && isHttpUrl(tab?.url)) {
        const settings = await loadSettings();
        const r = await sendMediaPage(tab.url, settings.youtubeFormat, 'page-scan');
        notify(r.ok ? 'Vexrin' : 'Could not send to Vexrin', r.message);
      } else notify('No downloadable media', explainNoMedia(scan));
      break;
    }

    case MENU.pageLinks: {
      const links = tab?.id != null ? await runScan(tab.id, collectDownloadLinksOnPage) : undefined;
      if (links?.length) await sendUrls(links, 'page-links', tab?.url);
      else notify('No likely downloads found', 'Vexrin did not find links that look like files or download endpoints.');
      break;
    }
  }
});
