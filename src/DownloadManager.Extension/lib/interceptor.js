// Takes a browser download over for Vexrin without ever losing it.
//
// Rules this module guarantees (and test/interceptor.test.mjs verifies):
//  1. The browser's own download is cancelled only AFTER Vexrin has accepted the request.
//  2. If Vexrin cannot be reached, the browser download is left completely alone and is not retried for the
//     same download (no repeated 20-second native-host attempts, no notification storms).
//  3. One download is handed over at most once, however many events (created / changed / timer) fire for it.
//
// Every browser API is injected so the logic runs under Node without a browser.
import { evaluateDownload } from './eligibility.js';
import { evaluateTorrent } from './torrents.js';

export const RECHECK_DELAY_MS = 350;
const MAX_KEPT = 300;
const KEPT_KEY = 'keptDownloads';

export function createInterceptor({
  downloads,
  loadSettings,
  getHint = () => undefined,
  buildContext = async () => ({}),
  send,
  notify = () => {},
  describeError = (e) => e?.message ?? 'Something went wrong.',
  storage,                       // optional chrome.storage.session: remembers browser-kept ids across worker restarts
  setTimer = setTimeout,
  clearTimer = clearTimeout,
  recheckDelayMs = RECHECK_DELAY_MS,
}) {
  const accepted = new Set();    // handed to Vexrin and removed from the browser
  const inFlight = new Set();    // a decision / native-host call is running right now
  const kept = new Set();        // stays with the browser for good (Vexrin unavailable)
  const timers = new Map();
  let keptLoaded;

  function loadKept() {
    keptLoaded ??= (async () => {
      try {
        const stored = await storage?.get(KEPT_KEY);
        for (const id of stored?.[KEPT_KEY] ?? []) kept.add(id);
      } catch { /* session storage unavailable: in-memory only */ }
    })();
    return keptLoaded;
  }

  async function keepInBrowser(id) {
    kept.add(id);
    try {
      if (kept.size > MAX_KEPT) for (const old of [...kept].slice(0, kept.size - MAX_KEPT)) kept.delete(old);
      await storage?.set({ [KEPT_KEY]: [...kept] });
    } catch { /* best effort */ }
  }

  function clearTimerFor(id) {
    const timer = timers.get(id);
    if (timer !== undefined) clearTimer(timer);
    timers.delete(id);
  }

  async function removeFromBrowser(id) {
    try {
      const [current] = (await downloads.search({ id })) ?? [];
      // A small file can finish before Vexrin answers. Then the browser copy is the real one: leave it be.
      if (current?.state === 'complete') return false;
      await downloads.cancel(id);
      await downloads.erase({ id });
      return true;
    } catch {
      return false;              // the browser may have completed or removed it in the meantime
    }
  }

  /** Returns 'accepted' | 'declined' | 'kept' | 'blocked' | 'skipped'. Never throws. */
  async function intercept(item) {
    if (!item || item.id == null) return 'skipped';
    const id = item.id;
    if (accepted.has(id) || inFlight.has(id) || kept.has(id)) return 'skipped';
    inFlight.add(id);            // claimed synchronously, before any await
    try {
      await loadKept();
      if (kept.has(id)) return 'skipped';

      const settings = await loadSettings();
      const hint = getHint(item);
      // A .torrent file opens Vexrin's torrent window (choose files there) instead of being saved as a file.
      const torrent = evaluateTorrent(item, settings, hint);
      const verdict = torrent.send ? torrent : evaluateDownload(item, settings, hint);
      if (!torrent.send && !verdict.intercept) return 'declined';

      clearTimerFor(id);
      const context = await buildContext(verdict.url, verdict.referrer);
      const result = torrent.send
        ? await send('add_torrent', {
          url: verdict.url,
          source: 'browser',
          ...(verdict.fileName ? { fileName: verdict.fileName } : {}),
          ...context,
        })
        : await send('add_download', {
          url: verdict.url,
          source: 'browser',
          ...(verdict.fileName ? { fileName: verdict.fileName } : {}),
          ...(item.mime ? { mime: item.mime } : {}),
          ...context,
        });

      if (result.ok) {
        accepted.add(id);
        await removeFromBrowser(id);
        if (settings.notifyOnSend) {
          notify(
            torrent.send ? (result.data?.duplicate ? 'Torrent already in Vexrin' : 'Torrent opened in Vexrin')
              : result.data?.refreshed ? 'Download address updated in Vexrin'
                : result.data?.duplicate ? 'Already in Vexrin'
                  : result.data?.downloadedBefore ? 'Sent to Vexrin (downloaded before)' : 'Sent to Vexrin',
            result.data?.fileName || verdict.fileName || 'Download added',
          );
        }
        return 'accepted';
      }

      await keepInBrowser(id);
      if (settings.fallbackToBrowser) {
        notify('Vexrin unavailable - continuing in the browser', describeError(result.error));
        return 'kept';
      }
      try { await downloads.cancel(id); } catch { /* browser may already be done */ }
      notify('Download not started', describeError(result.error));
      return 'blocked';
    } catch {
      return 'skipped';          // unexpected failure: do not touch the browser download
    } finally {
      inFlight.delete(id);
    }
  }

  /** Re-evaluate shortly: filename, final URL and MIME type are often not known when the download is created. */
  function scheduleRecheck(id) {
    if (timers.has(id) || accepted.has(id) || kept.has(id)) return;
    const timer = setTimer(async () => {
      timers.delete(id);
      // The first evaluation may still be running (cookies, native host). Look again once it has finished.
      if (inFlight.has(id)) { scheduleRecheck(id); return; }
      try {
        const [item] = (await downloads.search({ id })) ?? [];
        if (item) await intercept(item);
      } catch { /* the download may have disappeared */ }
    }, recheckDelayMs);
    timers.set(id, timer);
  }

  function onCreated(item) {
    const done = intercept(item);
    if (item?.id != null) scheduleRecheck(item.id);
    return done;
  }

  function onChanged(delta) {
    if (!delta || accepted.has(delta.id) || kept.has(delta.id)) return;
    if (delta.finalUrl || delta.filename || delta.mime || delta.fileSize || delta.state) scheduleRecheck(delta.id);
  }

  function onErased(id) {
    clearTimerFor(id);
    accepted.delete(id);
    kept.delete(id);
  }

  return { intercept, scheduleRecheck, onCreated, onChanged, onErased };
}
