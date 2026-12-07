// Browser request context (cookies, referrer, user agent) that lets Vexrin repeat a request the way the
// browser would have made it. Pure helpers plus one thin chrome.cookies wrapper; no other chrome.* access.
import { isHttpUrl } from './eligibility.js';

/** Must match the 'cookieHeader' limit enforced by the native host and the app (DownloadManager.Core/Ipc/IpcParser.cs). */
export const MAX_COOKIE_HEADER = 16384;

// The host and the app reject control characters in the Cookie header; one odd cookie must not fail the whole hand-off.
const CONTROL_CHARS = /[\u0000-\u001f\u007f]/;

/** Joins cookies into a Cookie header, dropping whole cookies (never cutting one in half) once the limit is reached. */
export function joinCookies(cookies, max = MAX_COOKIE_HEADER) {
  const parts = [];
  let length = 0;
  for (const c of cookies ?? []) {
    if (!c?.name || typeof c.value !== 'string') continue;
    const part = `${c.name}=${c.value}`;
    if (CONTROL_CHARS.test(part)) continue;
    const next = length + part.length + (parts.length ? 2 : 0);
    if (next > max) continue;
    parts.push(part);
    length = next;
  }
  return parts.join('; ');
}

export async function getCookieHeader(url, cookiesApi = globalThis.chrome?.cookies) {
  if (!isHttpUrl(url) || !cookiesApi?.getAll) return undefined;
  try {
    const header = joinCookies(await cookiesApi.getAll({ url }));
    return header || undefined;
  } catch {
    return undefined;
  }
}

/**
 * Optional add_download fields for a URL: { referrer?, cookieHeader?, userAgent? }.
 * Cookies are read for exactly this URL and travel only over the local native-messaging pipe to the app.
 */
export async function buildBrowserContext(url, referrer, {
  cookiesApi = globalThis.chrome?.cookies,
  userAgent = globalThis.navigator?.userAgent,
} = {}) {
  const cookieHeader = await getCookieHeader(url, cookiesApi);
  return {
    ...(isHttpUrl(referrer) ? { referrer } : {}),
    ...(cookieHeader ? { cookieHeader } : {}),
    ...(userAgent && userAgent.length <= 512 ? { userAgent } : {}),
  };
}
