// Bump every version string in the repo to one value, in one step.
// Usage: node scripts/bump-version.mjs <x.y.z> [release-date yyyy-mm-dd]
// Updates the app csproj, Directory.Build.props (version + release date), the extension manifest,
// the installer, docs/index.html, and inserts a CHANGELOG heading. Then run validate-release.mjs.
import { readFileSync, writeFileSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const version = (process.argv[2] || '').replace(/^v/, '');
if (!/^\d+\.\d+\.\d+$/.test(version)) {
  console.error('Usage: node scripts/bump-version.mjs <x.y.z> [yyyy-mm-dd]');
  process.exit(1);
}
const date = process.argv[3] || new Date().toISOString().slice(0, 10);
if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) { console.error(`Bad date: ${date}`); process.exit(1); }

const edit = (rel, fn) => {
  const p = join(root, rel);
  const before = readFileSync(p, 'utf8');
  const after = fn(before);
  writeFileSync(p, after);
  if (after === before) console.warn(`  unchanged: ${rel}`);
  else console.log(`  bumped:    ${rel}`);
};
// replace that must match, or we fail loudly rather than ship a half-bumped repo
const must = (re, repl) => (s) => {
  if (!re.test(s)) throw new Error(`pattern not found: ${re}`);
  return s.replace(re, repl);
};

edit('src/DownloadManager.App/DownloadManager.App.csproj', must(/<Version>[^<]+<\/Version>/, `<Version>${version}</Version>`));
edit('Directory.Build.props', (s) => must(/<Version>[^<]+<\/Version>/, `<Version>${version}</Version>`)(s)
  .replace(/(<ReleaseDate[^>]*>)\d{4}-\d{2}-\d{2}(<\/ReleaseDate>)/, `$1${date}$2`));
edit('src/DownloadManager.Extension/manifest.json', must(/("version":\s*")[^"]+(")/, `$1${version}$2`));
edit('installer/Fetchly.iss', must(/#define AppVersion "[^"]+"/, `#define AppVersion "${version}"`));
edit('docs/index.html', must(/("softwareVersion":")[^"]+(")/, `$1${version}$2`));

// CHANGELOG: ensure the top "## " heading is this version; insert a stub if not.
edit('CHANGELOG.md', (s) => {
  const lines = s.split('\n');
  const top = lines.find((l) => l.startsWith('## '));
  if (top && top.startsWith(`## ${version}`)) return s; // already there
  const after = lines.findIndex((l) => l.startsWith('# ')); // the "# Changelog" title
  const at = after >= 0 ? after + 1 : 0;
  lines.splice(at, 0, '', `## ${version} — ${date}`, '- (release notes)');
  return lines.join('\n');
});

console.log(`\nBumped to ${version} (${date}). Edit the CHANGELOG notes, then run:`);
console.log(`  node scripts/validate-release.mjs ${version}`);
