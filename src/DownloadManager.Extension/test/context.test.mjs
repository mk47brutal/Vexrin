import test from 'node:test';
import assert from 'node:assert/strict';
import { joinCookies, getCookieHeader, buildBrowserContext, MAX_COOKIE_HEADER } from '../lib/context.js';
import { COMMAND_TIMEOUT_MS, DEFAULT_TIMEOUT_MS, sendCommand } from '../lib/native.js';

test('cookies are joined; invalid ones are skipped', () => {
  assert.equal(joinCookies([{ name: 'a', value: '1' }, { name: 'b', value: '2' }, { name: '', value: 'x' }, { name: 'c', value: 'bad\nvalue' }]), 'a=1; b=2');
});

test('an oversized cookie jar drops whole cookies instead of cutting one in half', () => {
  const big = { name: 'big', value: 'x'.repeat(MAX_COOKIE_HEADER) };
  assert.equal(joinCookies([{ name: 'a', value: '1' }, big, { name: 'b', value: '2' }]), 'a=1; b=2');
  assert.ok(joinCookies(Array.from({ length: 5000 }, (_, i) => ({ name: `c${i}`, value: 'v'.repeat(20) }))).length <= MAX_COOKIE_HEADER);
});

test('cookies are read for the exact url and only for http(s)', async () => {
  const seen = [];
  const api = { getAll: async (q) => { seen.push(q.url); return [{ name: 's', value: '1' }]; } };
  assert.equal(await getCookieHeader('https://a.example/f.zip', api), 's=1');
  assert.equal(await getCookieHeader('file:///c:/a.zip', api), undefined);
  assert.deepEqual(seen, ['https://a.example/f.zip']);
  assert.equal(await getCookieHeader('https://a.example/', { getAll: async () => { throw new Error('x'); } }), undefined);
  assert.equal(await getCookieHeader('https://a.example/', undefined), undefined);
});

test('browser context only contains valid fields', async () => {
  const api = { getAll: async () => [] };
  assert.deepEqual(await buildBrowserContext('https://a.example/', 'javascript:1', { cookiesApi: api, userAgent: 'UA' }), { userAgent: 'UA' });
  assert.deepEqual(await buildBrowserContext('https://a.example/', 'https://p.example/', { cookiesApi: api, userAgent: '' }), { referrer: 'https://p.example/' });
});

test('add_download outwaits the host launching the app (12 s + 20 s)', () => {
  assert.ok(COMMAND_TIMEOUT_MS.add_download > 12000 + 20000);
  assert.ok(DEFAULT_TIMEOUT_MS >= 20000);
});

test('a slow host is reported as a timeout, never hangs', async () => {
  const r = await sendCommand('ping', {}, { timeoutMs: 20, send: () => new Promise(() => {}) });
  assert.equal(r.error.code, 'timeout');
});
