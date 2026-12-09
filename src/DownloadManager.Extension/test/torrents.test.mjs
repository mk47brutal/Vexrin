import test from 'node:test';
import assert from 'node:assert/strict';
import { isMagnetLink, evaluateTorrent } from '../lib/torrents.js';
import { createInterceptor } from '../lib/interceptor.js';
import { DEFAULT_SETTINGS, normalizeSettings } from '../lib/settings.js';

const on = (extra = {}) => ({ ...DEFAULT_SETTINGS, enabled: true, ...extra });
const MAGNET = 'magnet:?xt=urn:btih:C12FE1C06BBA254A9DC9F519B335AA7C1367A88A&dn=x';

test('magnet links need an info hash', () => {
  assert.equal(isMagnetLink(MAGNET), true);
  assert.equal(isMagnetLink('magnet:?xt=urn:btmh:1220' + 'a'.repeat(64)), true);
  assert.equal(isMagnetLink('magnet:?dn=only-a-name'), false);
  assert.equal(isMagnetLink('https://example.com/?xt=urn:btih:abc'), false);
  assert.equal(isMagnetLink(null), false);
});

test('torrent setting defaults on and can be turned off', () => {
  assert.equal(normalizeSettings({}).torrents, true);
  assert.equal(normalizeSettings({ torrents: false }).torrents, false);
});

test('.torrent downloads are recognised by name, address or type', () => {
  const base = { id: 1, state: 'in_progress', url: 'https://tracker.example/download?id=5' };
  assert.equal(evaluateTorrent({ ...base, filename: 'C:\\Users\\a\\Downloads\\ubuntu.iso.torrent' }, on()).send, true);
  assert.equal(evaluateTorrent({ ...base, url: 'https://x.example/files/a.torrent' }, on()).send, true);
  assert.equal(evaluateTorrent({ ...base, mime: 'application/x-bittorrent' }, on()).send, true);
  assert.equal(evaluateTorrent(base, on(), { contentDisposition: 'attachment; filename="b.torrent"' }).fileName, 'b.torrent');
  assert.equal(evaluateTorrent({ ...base, filename: 'a.zip' }, on()).send, false);
});

test('torrent hand-off respects the switches, excluded sites and POST requests', () => {
  const item = { id: 1, state: 'in_progress', url: 'https://x.example/a.torrent' };
  assert.equal(evaluateTorrent(item, { ...on(), enabled: false }).send, false);
  assert.equal(evaluateTorrent(item, on({ torrents: false })).send, false);
  assert.equal(evaluateTorrent(item, on({ excludedSites: ['x.example'] })).send, false);
  assert.equal(evaluateTorrent(item, on(), { method: 'POST' }).send, false);
  assert.equal(evaluateTorrent({ ...item, byExtensionId: 'abc' }, on()).send, false);
  // Small files are fine: a .torrent is only a few kilobytes, so the minimum-size rule does not apply.
  assert.equal(evaluateTorrent({ ...item, fileSize: 2000 }, on({ minSizeMB: 5 })).send, true);
});

function rig(result) {
  const log = [];
  const interceptor = createInterceptor({
    downloads: {
      cancel: async (id) => log.push(['cancel', id]),
      erase: async (q) => log.push(['erase', q.id]),
      search: async () => [],
    },
    loadSettings: async () => on(),
    buildContext: async () => ({ cookieHeader: 'sid=1' }),
    send: async (command, payload) => { log.push(['send', command, payload]); return result; },
    notify: (title) => log.push(['notify', title]),
    setTimer: () => 1,
    clearTimer: () => {},
  });
  return { interceptor, log };
}

test('a .torrent download becomes add_torrent with the browser context, then leaves the browser', async () => {
  const { interceptor, log } = rig({ ok: true, data: { torrent: true, fileName: 'a.torrent' } });
  const outcome = await interceptor.intercept({ id: 3, state: 'in_progress', url: 'https://x.example/a.torrent', fileSize: 3000 });
  assert.equal(outcome, 'accepted');
  const [, command, payload] = log.find((e) => e[0] === 'send');
  assert.equal(command, 'add_torrent');
  assert.equal(payload.url, 'https://x.example/a.torrent');
  assert.equal(payload.source, 'browser');
  assert.equal(payload.cookieHeader, 'sid=1');
  assert.equal(payload.mime, undefined); // add_torrent does not accept 'mime'
  assert.ok(log.some((e) => e[0] === 'cancel'));
  assert.ok(log.some((e) => e[0] === 'notify' && e[1] === 'Torrent opened in Vexrin'));
});

test('when Vexrin cannot be reached the .torrent download stays with the browser', async () => {
  const { interceptor, log } = rig({ ok: false, error: { code: 'app_unavailable' } });
  const outcome = await interceptor.intercept({ id: 4, state: 'in_progress', url: 'https://x.example/a.torrent' });
  assert.equal(outcome, 'kept');
  assert.equal(log.some((e) => e[0] === 'cancel'), false);
});

test('a .torrent the browser already finished is still handed over when it is recent', () => {
  const now = Date.parse('2026-12-09T08:00:00Z');
  const base = { id: 9, url: 'https://tracker.example/download.php?id=5', filename: 'C:\\Users\\a\\Downloads\\ubuntu.torrent', state: 'complete' };
  const recent = evaluateTorrent({ ...base, startTime: '2026-12-09T07:59:58Z' }, on(), undefined, now);
  assert.equal(recent.send, true);
  assert.equal(evaluateTorrent({ ...base, startTime: '2026-12-09T07:30:00Z' }, on(), undefined, now).send, false);
  assert.equal(evaluateTorrent({ ...base, startTime: undefined }, on(), undefined, now).send, false);
  assert.equal(evaluateTorrent({ ...base, state: 'interrupted', startTime: '2026-12-09T07:59:58Z' }, on(), undefined, now).send, false);
  // Ordinary finished files are still left alone.
  assert.equal(evaluateTorrent({ ...base, filename: 'C:\\Users\\a\\Downloads\\a.zip', startTime: '2026-12-09T07:59:58Z' }, on(), undefined, now).send, false);
});

test('a finished .torrent goes to Vexrin and the browser keeps its copy', async () => {
  const log = [];
  const interceptor = createInterceptor({
    downloads: {
      cancel: async (id) => log.push(['cancel', id]),
      erase: async (q) => log.push(['erase', q.id]),
      search: async ({ id }) => [{ id, state: 'complete' }],
    },
    loadSettings: async () => on(),
    send: async (command, payload) => { log.push(['send', command, payload]); return { ok: true, data: { torrent: true } }; },
    notify: () => {},
    setTimer: () => 1,
    clearTimer: () => {},
  });
  const outcome = await interceptor.intercept({
    id: 5, state: 'complete', startTime: new Date().toISOString(),
    url: 'https://tracker.example/download.php?id=5', filename: 'C:\\Users\\a\\Downloads\\ubuntu.torrent',
  });
  assert.equal(outcome, 'accepted');
  assert.equal(log.find((e) => e[0] === 'send')?.[1], 'add_torrent');
  assert.equal(log.some((e) => e[0] === 'cancel' || e[0] === 'erase'), false);
});
