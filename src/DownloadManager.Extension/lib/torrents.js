// BitTorrent hand-off: magnet links and .torrent downloads go to Vexrin's torrent window.
// Pure functions (no chrome.*) so they run under Node tests.
import { isHttpUrl, isExcluded, browserFileName, parseContentDisposition } from './eligibility.js';

const TORRENT_MIME = new Set(['application/x-bittorrent', 'application/bittorrent']);

/** A .torrent that already finished in the browser is still handed over if it started this recently. */
export const RECENT_COMPLETE_MS = 5 * 60 * 1000;

/** A magnet link with a BitTorrent info hash (v1 "btih" or v2 "btmh"). */
export function isMagnetLink(value) {
  if (typeof value !== 'string' || value.length > 8192) return false;
  return /^magnet:\?/i.test(value.trim()) && /[?&]xt(?:\.\d+)?=urn:bt(?:ih|mh):[0-9a-z]+/i.test(value);
}

function hasTorrentExtension(name) {
  return typeof name === 'string' && /\.torrent$/i.test(name.trim());
}

function urlPathIsTorrent(url) {
  try { return /\.torrent$/i.test(new URL(url).pathname); } catch { return false; }
}

/**
 * Should this browser download open in Vexrin's torrent window instead of being saved as a file?
 * Returns { send: boolean, reason, url, referrer, fileName }.
 */
export function evaluateTorrent(item, settings, responseHint = undefined, now = Date.now()) {
  if (!settings?.enabled) return { send: false, reason: 'integration-disabled' };
  if (!settings.torrents) return { send: false, reason: 'torrents-off' };
  if (!item || item.byExtensionId) return { send: false, reason: 'started-by-extension' };
  // .torrent files are tiny: the browser usually finishes one before its name and type are even known, so a
  // just-finished one counts too (Vexrin fetches it again with the browser's cookies; the browser copy stays).
  if (item.state === 'complete') {
    const started = Date.parse(item.startTime ?? '');
    if (!Number.isFinite(started) || now - started > RECENT_COMPLETE_MS) return { send: false, reason: 'finished-long-ago' };
  } else if (item.state && item.state !== 'in_progress') {
    return { send: false, reason: 'not-in-progress' };
  }

  const url = item.finalUrl || item.url || '';
  if (!isHttpUrl(url)) return { send: false, reason: 'unsupported-scheme' };
  for (const candidate of [item.url, item.finalUrl, item.referrer]) {
    if (candidate && isExcluded(candidate, settings.excludedSites)) return { send: false, reason: 'excluded-site' };
  }
  // A POST (a form that generates the file) cannot be repeated by Vexrin.
  const method = String(responseHint?.method ?? '').toUpperCase();
  if (method && method !== 'GET') return { send: false, reason: 'non-get-request' };

  const mime = String(item.mime || responseHint?.mime || '').split(';')[0].trim().toLowerCase();
  const fileName = parseContentDisposition(responseHint?.contentDisposition).fileName || browserFileName(item.filename);
  const torrent = TORRENT_MIME.has(mime) || hasTorrentExtension(fileName) || urlPathIsTorrent(url);
  if (!torrent) return { send: false, reason: 'not-a-torrent' };

  return {
    send: true,
    reason: 'torrent',
    url,
    referrer: isHttpUrl(item.referrer) ? item.referrer : undefined,
    fileName: fileName || undefined,
  };
}
