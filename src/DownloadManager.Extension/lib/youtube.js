// Pure helpers for YouTube video links. Mirrors DownloadManager.Core/VideoSites.cs and MediaFormats.cs.
// No chrome.* access (unit-tested with Node).

export const YOUTUBE_FORMATS = Object.freeze([
  { id: 'best', label: 'Best quality (video + audio)' },
  { id: '2160', label: '2160p (4K) video' },
  { id: '1440', label: '1440p (2K) video' },
  { id: '1080', label: '1080p video' },
  { id: '720', label: '720p video' },
  { id: '480', label: '480p video' },
  { id: '360', label: '360p video' },
  { id: 'audio-mp3', label: 'Audio only (MP3)' },
  { id: 'audio-m4a', label: 'Audio only (M4A, original quality)' },
]);

export const DEFAULT_YOUTUBE_FORMAT = 'best';

/** URL match patterns for the context menu (watch pages, Shorts, short links). */
export const YOUTUBE_URL_PATTERNS = Object.freeze([
  '*://www.youtube.com/watch*',
  '*://m.youtube.com/watch*',
  '*://music.youtube.com/watch*',
  '*://www.youtube.com/shorts/*',
  '*://youtu.be/*',
]);

const ID = /^[A-Za-z0-9_-]{11}$/;

/** The 11-character video id of a watch / shorts / live / embed / youtu.be link, or null. */
export function youtubeVideoId(url) {
  let u;
  try { u = new URL(url); } catch { return null; }
  if (u.protocol !== 'http:' && u.protocol !== 'https:') return null;

  const host = u.hostname.toLowerCase();
  const parts = u.pathname.split('/').filter(Boolean);
  let candidate = null;

  if (host === 'youtu.be') {
    candidate = parts[0] ?? null;
  } else if (host === 'youtube.com' || host.endsWith('.youtube.com')) {
    if (parts.length === 1 && parts[0] === 'watch') candidate = u.searchParams.get('v');
    else if (parts.length === 2 && ['shorts', 'live', 'embed', 'v'].includes(parts[0])) candidate = parts[1];
  }
  return candidate && ID.test(candidate) ? candidate : null;
}

export function isYouTubeVideoUrl(url) {
  return youtubeVideoId(url) !== null;
}

/** Link without playlist, time or tracking parameters. */
export function canonicalYouTubeUrl(url) {
  const id = youtubeVideoId(url);
  return id ? `https://www.youtube.com/watch?v=${id}` : null;
}

export function normalizeYouTubeFormat(value) {
  return YOUTUBE_FORMATS.some((f) => f.id === value) ? value : DEFAULT_YOUTUBE_FORMAT;
}
