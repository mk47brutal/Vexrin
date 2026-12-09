import { loadSettings, saveSettings } from './lib/settings.js';
import { normalizeSite } from './lib/eligibility.js';
import { YOUTUBE_FORMATS } from './lib/youtube.js';

const $ = (id) => document.getElementById(id);
const BOOLS = ['enabled', 'interceptDownloads', 'fallbackToBrowser', 'notifyOnSend', 'pageButtons', 'sniffMedia', 'torrents'];

async function load() {
  const s = await loadSettings();
  const select = $('youtubeFormat');
  if (!select.options.length) for (const f of YOUTUBE_FORMATS) select.add(new Option(f.label, f.id));
  select.value = s.youtubeFormat;
  for (const key of BOOLS) $(key).checked = s[key];
  $('minSizeMB').value = String(s.minSizeMB);
  $('excludedSites').value = s.excludedSites.join('\n');
}

async function save() {
  const lines = $('excludedSites').value.split(/\r?\n/).map((l) => l.trim()).filter(Boolean);
  const invalid = lines.filter((l) => normalizeSite(l) === null);
  const status = $('status');
  if (invalid.length) {
    status.textContent = `Not saved - invalid site entries: ${invalid.join(', ')}`;
    status.style.color = 'var(--bad)';
    return;
  }

  const partial = { excludedSites: lines, minSizeMB: Number($('minSizeMB').value) || 0, youtubeFormat: $('youtubeFormat').value };
  for (const key of BOOLS) partial[key] = $(key).checked;
  await saveSettings(partial);
  status.textContent = 'Saved.';
  status.style.color = 'var(--ok)';
  await load();
}

$('save').addEventListener('click', save);

// The page button can be dragged; its spot is stored per site (content/overlay.js). This puts it back top right.
$('resetButtonPositions').addEventListener('click', async (e) => {
  e.preventDefault();
  await chrome.storage.local.remove('buttonPositions');
  const status = $('status');
  status.textContent = 'Button positions reset. Reload open pages to see it.';
  status.style.color = 'var(--ok)';
});
load();
