import test from 'node:test';
import assert from 'node:assert/strict';
import { youtubeVideoId, isYouTubeVideoUrl, canonicalYouTubeUrl, normalizeYouTubeFormat, YOUTUBE_FORMATS } from '../lib/youtube.js';
import { normalizeSettings, DEFAULT_SETTINGS } from '../lib/settings.js';
import { classifyResponse } from '../lib/media-sniffer.js';

const ID = 'dQw4w9WgXcQ';

test('recognises the common YouTube link shapes', () => {
  assert.equal(youtubeVideoId(`https://www.youtube.com/watch?v=${ID}`), ID);
  assert.equal(youtubeVideoId(`https://youtube.com/watch?v=${ID}&list=PL123&t=42s`), ID);
  assert.equal(youtubeVideoId(`https://m.youtube.com/watch?v=${ID}`), ID);
  assert.equal(youtubeVideoId(`https://music.youtube.com/watch?v=${ID}`), ID);
  assert.equal(youtubeVideoId(`https://youtu.be/${ID}?si=abc`), ID);
  assert.equal(youtubeVideoId(`https://www.youtube.com/shorts/${ID}`), ID);
  assert.equal(youtubeVideoId(`https://www.youtube.com/embed/${ID}`), ID);
});

test('rejects links that are not a single video', () => {
  for (const url of [
    'https://www.youtube.com/', 'https://www.youtube.com/playlist?list=PL123', 'https://www.youtube.com/@channel',
    'https://www.youtube.com/watch', 'https://www.youtube.com/watch?v=short', `https://notyoutube.com/watch?v=${ID}`,
    `https://youtube.com.evil.example/watch?v=${ID}`, `ftp://www.youtube.com/watch?v=${ID}`, 'not a url', '',
  ]) assert.equal(isYouTubeVideoUrl(url), false, url);
});

test('canonical URL drops everything except the video id', () => {
  assert.equal(canonicalYouTubeUrl(`https://youtu.be/${ID}?t=9&si=x`), `https://www.youtube.com/watch?v=${ID}`);
  assert.equal(canonicalYouTubeUrl('https://example.com/'), null);
});

test('format ids match the desktop app and fall back to best', () => {
  assert.deepEqual(YOUTUBE_FORMATS.map((f) => f.id), ['best', '2160', '1440', '1080', '720', '480', '360', 'audio-mp3', 'audio-m4a']);
  assert.equal(normalizeYouTubeFormat('720'), '720');
  assert.equal(normalizeYouTubeFormat('4k'), 'best');
  assert.equal(normalizeYouTubeFormat(undefined), 'best');
});

test('the YouTube quality setting is validated', () => {
  assert.equal(DEFAULT_SETTINGS.youtubeFormat, 'best');
  assert.equal(normalizeSettings({ youtubeFormat: 'audio-mp3' }).youtubeFormat, 'audio-mp3');
  assert.equal(normalizeSettings({ youtubeFormat: 'rm -rf' }).youtubeFormat, 'best');
});

test('googlevideo chunks are never offered as downloads', () => {
  const hit = classifyResponse({
    url: 'https://rr1---sn-abc.googlevideo.com/videoplayback?expire=1&range=0-999999',
    statusCode: 206,
    responseHeaders: [{ name: 'Content-Type', value: 'video/mp4' }, { name: 'Content-Length', value: '99999999' }],
  });
  assert.equal(hit, null);
});
