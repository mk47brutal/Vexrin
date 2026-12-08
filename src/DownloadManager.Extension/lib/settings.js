// Settings live in chrome.storage.local only. Nothing is synced or sent anywhere.
import { normalizeSite } from './eligibility.js';
import { DEFAULT_YOUTUBE_FORMAT, normalizeYouTubeFormat } from './youtube.js';

export const DEFAULT_SETTINGS = Object.freeze({
  enabled: false,            // master switch - integration is opt-in
  interceptDownloads: true,  // once enabled: send browser downloads to Vexrin (false = leave them to the browser)
  fallbackToBrowser: true,   // if Vexrin is unreachable, let the browser download the file itself
  notifyOnSend: true,
  pageButtons: true,         // show the "Download with Vexrin" button over videos and images (when enabled)
  sniffMedia: true,          // remember video/audio files the page loads so they can be downloaded from the popup
  torrents: true,            // magnet links and .torrent downloads open in Vexrin's torrent window (when enabled)
  minSizeMB: 0,              // ignore browser downloads smaller than this (0 = no limit)
  excludedSites: [],         // hosts that are never intercepted
  youtubeFormat: DEFAULT_YOUTUBE_FORMAT, // quality used by the YouTube page button (the menus and popup let you choose)
});

export function normalizeSettings(raw) {
  const s = { ...DEFAULT_SETTINGS };
  if (raw && typeof raw === 'object') {
    for (const key of ['enabled', 'interceptDownloads', 'fallbackToBrowser', 'notifyOnSend', 'pageButtons', 'sniffMedia', 'torrents']) {
      if (typeof raw[key] === 'boolean') s[key] = raw[key];
    }
    const size = Number(raw.minSizeMB);
    if (Number.isFinite(size) && size >= 0) s.minSizeMB = Math.min(size, 100000);
    s.youtubeFormat = normalizeYouTubeFormat(raw.youtubeFormat);
    if (Array.isArray(raw.excludedSites)) {
      const hosts = raw.excludedSites.map(normalizeSite).filter(Boolean);
      s.excludedSites = [...new Set(hosts)];
    }
  }
  return s;
}

export async function loadSettings(area = globalThis.chrome?.storage?.local) {
  const stored = area ? await area.get('settings') : {};
  return normalizeSettings(stored.settings);
}

export async function saveSettings(partial, area = globalThis.chrome?.storage?.local) {
  const merged = normalizeSettings({ ...(await loadSettings(area)), ...partial });
  await area.set({ settings: merged });
  return merged;
}
