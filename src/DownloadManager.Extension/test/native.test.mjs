import test from 'node:test';
import assert from 'node:assert/strict';
import { buildRequest, sendCommand, classifyNativeError, COMMANDS, PROTOCOL_VERSION } from '../lib/native.js';

test('requests are versioned and carry a unique id', () => {
  const a = buildRequest('ping');
  const b = buildRequest('ping');
  assert.equal(a.v, PROTOCOL_VERSION);
  assert.equal(a.command, 'ping');
  assert.notEqual(a.id, b.id);
});

test('unknown commands are rejected before sending', () => {
  assert.throws(() => buildRequest('rm_rf'));
});

test('command list matches the documented protocol', () => {
  assert.deepEqual([...COMMANDS].sort(), [
    'add_download', 'cancel_download', 'get_recent_downloads', 'get_status',
    'open_downloads_folder', 'pause_download', 'ping', 'probe_media', 'resume_download',
  ]);
});

test('successful replies are unwrapped', async () => {
  const r = await sendCommand('ping', {}, { send: async (req) => ({ v: 1, id: req.id, ok: true, data: { pong: true } }) });
  assert.deepEqual(r, { ok: true, data: { pong: true } });
});

test('error replies keep code and message', async () => {
  const r = await sendCommand('add_download', { url: 'x' }, { send: async () => ({ v: 1, ok: false, error: { code: 'invalid_url', message: 'bad' } }) });
  assert.deepEqual(r, { ok: false, error: { code: 'invalid_url', message: 'bad' } });
});

test('malformed or wrong-version replies are reported, not trusted', async () => {
  for (const reply of [null, 'x', { ok: true }, { v: 2, ok: true }]) {
    const r = await sendCommand('ping', {}, { send: async () => reply });
    assert.equal(r.ok, false);
    assert.equal(r.error.code, 'bad_response');
  }
});

test('missing host is classified', async () => {
  const r = await sendCommand('ping', {}, { send: async () => { throw new Error('Specified native messaging host not found.'); } });
  assert.equal(r.error.code, 'host_not_installed');
  assert.equal(classifyNativeError(new Error('Access to the specified native messaging host is forbidden.')).code, 'host_not_allowed');
  assert.equal(classifyNativeError(new Error('Native host has exited.')).code, 'host_exited');
});

test('slow hosts time out', async () => {
  const r = await sendCommand('ping', {}, { timeoutMs: 30, send: () => new Promise(() => {}) });
  assert.equal(r.error.code, 'timeout');
});

// ---- persistent session (popup) ----------------------------------------------------------------------------
import { createNativeSession } from '../lib/native.js';

function fakePort() {
  const msgL = [], discL = [];
  const port = {
    posted: [], disconnected: false,
    onMessage: { addListener: (f) => msgL.push(f) },
    onDisconnect: { addListener: (f) => discL.push(f) },
    postMessage(m) { this.posted.push(m); },
    disconnect() { this.disconnected = true; },
    reply(m) { msgL.forEach((f) => f(m)); },
    drop() { discL.forEach((f) => f()); },
  };
  return port;
}

test('session reuses one host process for many requests and matches replies by id', async () => {
  const ports = [];
  const s = createNativeSession(() => { const p = fakePort(); ports.push(p); return p; });
  const a = sendCommand('ping', {}, { send: s.send });
  const b = sendCommand('get_recent_downloads', { limit: 2 }, { send: s.send });
  await Promise.resolve();
  assert.equal(ports.length, 1);
  const [ra, rb] = ports[0].posted;
  ports[0].reply({ v: 1, id: rb.id, ok: true, data: { downloads: [] } });   // out of order
  ports[0].reply({ v: 1, id: ra.id, ok: true, data: { pong: true } });
  assert.deepEqual(await a, { ok: true, data: { pong: true } });
  assert.deepEqual(await b, { ok: true, data: { downloads: [] } });
  assert.equal(s.pendingCount, 0);
});

test('host disconnect fails waiting requests with the browser reason and reconnects next time', async () => {
  const ports = [];
  globalThis.chrome = { runtime: { lastError: { message: 'Specified native messaging host not found.' } } };
  const s = createNativeSession(() => { const p = fakePort(); ports.push(p); return p; });
  const a = sendCommand('ping', {}, { send: s.send });
  await Promise.resolve();
  ports[0].drop();
  const r = await a;
  assert.equal(r.error.code, 'host_not_installed');
  delete globalThis.chrome;

  const b = sendCommand('ping', {}, { send: s.send });
  await Promise.resolve();
  assert.equal(ports.length, 2);
  ports[1].reply({ v: 1, id: ports[1].posted[0].id, ok: true, data: {} });
  assert.equal((await b).ok, true);
});

test('timed-out requests do not break later replies; close() fails what is left', async () => {
  const ports = [];
  const s = createNativeSession(() => { const p = fakePort(); ports.push(p); return p; });
  const slow = await sendCommand('ping', {}, { send: s.send, timeoutMs: 10 });
  assert.equal(slow.error.code, 'timeout');
  ports[0].reply({ v: 1, id: ports[0].posted[0].id, ok: true, data: {} }); // late: ignored
  const waiting = sendCommand('get_status', {}, { send: s.send });
  await Promise.resolve();
  s.close();
  assert.equal((await waiting).ok, false);
  assert.equal(ports[0].disconnected, true);
});
