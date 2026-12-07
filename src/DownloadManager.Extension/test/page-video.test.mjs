// Loads the real service worker against a fake chrome.* API and checks what the page button sends to Vexrin.
import test from 'node:test';
import assert from 'node:assert/strict';

const listeners = {};
const sent = [];
const ev = (name) => ({ addListener: (f) => { listeners[name] = f; } });
const store = { local: { settings: { enabled: true, youtubeFormat: '720' } }, session: {} };
const area = (k) => ({
  get: async (key) => (typeof key === 'string' ? { [key]: store[k][key] } : { ...store[k] }),
  set: async (o) => Object.assign(store[k], o),
  remove: async (key) => { delete store[k][key]; },
});
let nextReply = (req) => ({ v: 1, id: req.id, ok: true, data: { id: 'x', duplicate: false, downloadedBefore: false } });

globalThis.chrome = {
  runtime: { id: 'ext', onInstalled: ev('installed'), onMessage: ev('message'), lastError: undefined,
    sendNativeMessage: async (_h, req) => { sent.push(req); return nextReply(req); }, openOptionsPage() {} },
  contextMenus: { removeAll: (cb) => cb?.(), create() {}, onClicked: ev('menu') },
  webRequest: { onHeadersReceived: ev('hdr'), onBeforeRedirect: ev('redir'), onResponseStarted: ev('resp') },
  downloads: { onCreated: ev('dlc'), onChanged: ev('dlch'), onErased: ev('dle'), search: async () => [], cancel: async () => {}, erase: async () => {} },
  storage: { local: area('local'), session: area('session'), onChanged: ev('st') },
  cookies: { getAll: async ({ url }) => (url.startsWith('https://videos.example.com') ? [{ name: 'sid', value: 'abc' }] : []) },
  notifications: { create() {} },
  action: { setBadgeText: async () => {}, setBadgeBackgroundColor: async () => {} },
  webNavigation: { onCommitted: ev('nav') },
  tabs: { onRemoved: ev('tabrm') },
  scripting: { executeScript: async () => [] },
};
globalThis.navigator ??= { userAgent: 'TestBrowser/1' };

await import('../background.js');

function click(msg, tab = { id: 5, url: msg.pageUrl }) {
  return new Promise((resolve) => listeners.message({ type: 'fetchly-download', ...msg }, { id: 'ext', tab }, resolve));
}

test('a blob: or HLS player with no whole file captured is sent as a page video (yt-dlp) with cookies', async () => {
  sent.length = 0;
  const r = await click({ kind: 'video', url: '', pageUrl: 'https://videos.example.com/watch/42' });
  assert.equal(r.ok, true);
  const p = sent[0].payload;
  assert.equal(sent[0].command, 'add_download');
  assert.equal(p.url, 'https://videos.example.com/watch/42');
  assert.equal(p.media, '720');
  assert.equal(p.cookieHeader, 'sid=abc');
  assert.equal(p.source, 'page-button');
});

test('an .m3u8 source is not sent as a file', async () => {
  sent.length = 0;
  await click({ kind: 'video', url: 'https://cdn.example.net/master.m3u8', pageUrl: 'https://videos.example.com/watch/7' });
  assert.equal(sent[0].payload.url, 'https://videos.example.com/watch/7');
  assert.equal(sent[0].payload.media, '720');
});

test('a whole video file the page loaded is preferred over the page download', async () => {
  sent.length = 0;
  store.session['captures:9'] = { items: [{ kind: 'video', url: 'https://cdn.example.net/movie.mp4', size: 9e8, mime: 'video/mp4' }], streams: 0 };
  await click({ kind: 'video', url: '', pageUrl: 'https://videos.example.com/watch/9' }, { id: 9, url: 'https://videos.example.com/watch/9' });
  assert.equal(sent[0].payload.url, 'https://cdn.example.net/movie.mp4');
  assert.equal(sent[0].payload.media, undefined);
});

test('a direct mp4 source is a normal file download; images never become page videos', async () => {
  sent.length = 0;
  await click({ kind: 'video', url: 'https://cdn.example.net/a.mp4', pageUrl: 'https://site.example/p' });
  assert.equal(sent[0].payload.url, 'https://cdn.example.net/a.mp4');
  assert.equal(sent[0].payload.media, undefined);

  sent.length = 0;
  const r = await click({ kind: 'image', url: '', pageUrl: 'https://site.example/p' });
  assert.equal(r.ok, false);
  assert.equal(sent.length, 0);
});

test('the reply says when the file was downloaded before', async () => {
  nextReply = (req) => ({ v: 1, id: req.id, ok: true, data: { duplicate: false, downloadedBefore: true } });
  const r = await click({ kind: 'video', url: 'https://cdn.example.net/b.mp4', pageUrl: 'https://site.example/p' });
  assert.equal(r.message, 'Sent to Vexrin (downloaded before)');
});
