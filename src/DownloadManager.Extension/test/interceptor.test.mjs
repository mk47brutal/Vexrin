import test from 'node:test';
import assert from 'node:assert/strict';
import { createInterceptor } from '../lib/interceptor.js';
import { DEFAULT_SETTINGS } from '../lib/settings.js';

const settings = (extra = {}) => ({ ...DEFAULT_SETTINGS, enabled: true, ...extra });
const file = (extra = {}) => ({ id: 7, url: 'https://files.example.com/a.zip', state: 'in_progress', fileSize: 5_000_000, ...extra });

/** Builds an interceptor wired to fakes; `log` records every observable call in order. */
function rig({ result = { ok: true, data: {} }, cfg = settings(), hint, current, storage } = {}) {
  const log = [];
  const timers = [];
  let sendGate = null;
  const downloads = {
    cancel: async (id) => { log.push(['cancel', id]); },
    erase: async (q) => { log.push(['erase', q.id]); },
    search: async () => (current ? [current()] : []),
  };
  const interceptor = createInterceptor({
    downloads,
    loadSettings: async () => cfg,
    getHint: () => hint,
    buildContext: async (url, referrer) => ({ cookieHeader: 'sid=1', userAgent: 'UA/1', ...(referrer ? { referrer } : {}) }),
    send: async (command, payload) => {
      log.push(['send', command, payload]);
      if (sendGate) await sendGate;
      return typeof result === 'function' ? result() : result;
    },
    notify: (title, message) => log.push(['notify', title, message]),
    describeError: (e) => `E:${e.code}`,
    storage,
    setTimer: (fn) => { timers.push(fn); return timers.length; },
    clearTimer: () => {},
  });
  return {
    interceptor, log, timers,
    gate() { let release; sendGate = new Promise((r) => { release = r; }); return release; },
    count: (name) => log.filter((e) => e[0] === name).length,
    async fireTimers() { const pending = timers.splice(0); for (const fn of pending) await fn(); },
  };
}

test('the browser download is cancelled only after Vexrin accepted it', async () => {
  const r = rig();
  const release = r.gate();
  const pending = r.interceptor.intercept(file());
  await new Promise((resolve) => setImmediate(resolve));

  assert.equal(r.count('send'), 1);
  assert.equal(r.count('cancel'), 0, 'must not cancel while Vexrin has not answered');
  assert.equal(r.count('erase'), 0);

  release();
  assert.equal(await pending, 'accepted');
  const order = r.log.map((e) => e[0]);
  assert.ok(order.indexOf('send') < order.indexOf('cancel'));
  assert.ok(order.indexOf('cancel') < order.indexOf('erase'));
});

test('payload carries url, source, file name, mime, referrer, cookies and user agent', async () => {
  const r = rig({ hint: { contentDisposition: 'attachment; filename="Setup 1.0.exe"', mime: 'application/octet-stream' } });
  await r.interceptor.intercept(file({ referrer: 'https://site.example/page', mime: 'application/octet-stream' }));
  const [, command, payload] = r.log.find((e) => e[0] === 'send');
  assert.equal(command, 'add_download');
  assert.deepEqual(payload, {
    url: 'https://files.example.com/a.zip', source: 'browser', fileName: 'Setup 1.0.exe', mime: 'application/octet-stream',
    referrer: 'https://site.example/page', cookieHeader: 'sid=1', userAgent: 'UA/1',
  });
});

test('Vexrin unavailable: the browser download is untouched and never retried', async () => {
  const r = rig({ result: { ok: false, error: { code: 'host_not_installed', message: 'x' } } });
  assert.equal(await r.interceptor.intercept(file()), 'kept');

  assert.equal(r.count('cancel'), 0);
  assert.equal(r.count('erase'), 0);
  assert.equal(r.count('notify'), 1);

  // Events that follow a download (progress, filename, completion, the recheck timer) must not call the host again.
  r.interceptor.onChanged({ id: 7, state: { current: 'complete' } });
  r.interceptor.onChanged({ id: 7, filename: { current: 'C:\\a.zip' } });
  await r.interceptor.intercept(file());
  r.interceptor.scheduleRecheck(7);
  await r.fireTimers();
  assert.equal(r.count('send'), 1);
  assert.equal(r.count('notify'), 1);
});

test('fallback disabled: a failed hand-off cancels the browser download and says so', async () => {
  const r = rig({ cfg: settings({ fallbackToBrowser: false }), result: { ok: false, error: { code: 'timeout', message: 'x' } } });
  assert.equal(await r.interceptor.intercept(file()), 'blocked');
  assert.equal(r.count('cancel'), 1);
  assert.equal(r.count('erase'), 0);
  assert.deepEqual(r.log.find((e) => e[0] === 'notify').slice(1), ['Download not started', 'E:timeout']);
});

test('created + changed + timer events for one download hand it over exactly once', async () => {
  const r = rig({ current: () => file() });
  const release = r.gate();
  const created = r.interceptor.onCreated(file());
  r.interceptor.onChanged({ id: 7, state: { current: 'in_progress' } });
  const second = r.interceptor.intercept(file());
  await r.fireTimers();
  release();
  assert.equal(await created, 'accepted');
  assert.equal(await second, 'skipped');
  assert.equal(r.count('send'), 1);
  assert.equal(r.count('cancel'), 1);
});

test('low-confidence downloads are re-evaluated once the browser knows more', async () => {
  const r = rig();
  const unknown = { id: 9, url: 'https://x.example.com/blob', state: 'in_progress', fileSize: -1 };
  assert.equal(await r.interceptor.intercept(unknown), 'declined');
  assert.equal(r.count('send'), 0);

  const known = { ...unknown, filename: 'C:\\Users\\me\\Downloads\\tool.exe', mime: 'application/octet-stream' };
  assert.equal(await r.interceptor.intercept(known), 'accepted');
  assert.equal(r.count('send'), 1);
});

test('a download the browser already finished is not cancelled or erased after Vexrin accepts', async () => {
  const r = rig({ current: () => file({ state: 'complete' }) });
  assert.equal(await r.interceptor.intercept(file()), 'accepted');
  assert.equal(r.count('cancel'), 0);
  assert.equal(r.count('erase'), 0);
});

test('a decision to keep a download in the browser survives a service-worker restart', async () => {
  const store = {};
  const storage = { get: async (k) => ({ [k]: store[k] }), set: async (o) => Object.assign(store, o) };
  const failing = { ok: false, error: { code: 'host_not_installed', message: 'x' } };

  const first = rig({ result: failing, storage });
  assert.equal(await first.interceptor.intercept(file()), 'kept');

  const afterRestart = rig({ result: failing, storage });
  assert.equal(await afterRestart.interceptor.intercept(file()), 'skipped');
  assert.equal(afterRestart.count('send'), 0);
});

test('POST downloads stay with the browser', async () => {
  const r = rig({ hint: { method: 'POST', mime: 'application/octet-stream' } });
  assert.equal(await r.interceptor.intercept(file()), 'declined');
  assert.equal(r.count('send'), 0);
});

test('unexpected errors never touch the browser download', async () => {
  const r = rig({ result: () => { throw new Error('boom'); } });
  assert.equal(await r.interceptor.intercept(file()), 'skipped');
  assert.equal(r.count('cancel'), 0);
  assert.equal(r.count('erase'), 0);
});

test('erasing a download forgets it', async () => {
  const r = rig({ result: { ok: false, error: { code: 'app_unavailable', message: 'x' } } });
  await r.interceptor.intercept(file());
  r.interceptor.onErased(7);
  assert.equal(await r.interceptor.intercept(file()), 'kept'); // a new download that reuses the id is evaluated afresh
});

test('a hand-off that refreshed a waiting download says so', async () => {
  const r = rig({ result: { ok: true, data: { refreshed: true, fileName: 'a.zip' } } });
  assert.equal(await r.interceptor.intercept(file()), 'accepted');
  assert.deepEqual(r.log.find((e) => e[0] === 'notify').slice(1), ['Download address updated in Vexrin', 'a.zip']);
  assert.equal(r.count('cancel'), 1);   // the browser's copy is dropped: Vexrin continues the original download
});
