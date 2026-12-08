// Static release consistency checks. Run: node scripts/validate-release.mjs [expectedVersion]
// Verifies that app, native host, extension, installer, packaging scripts and changelog agree on one version,
// and that the native host name / extension ID are identical everywhere. Exit code 1 on any problem.
import { readFileSync, existsSync, readdirSync, statSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const read = (p) => readFileSync(join(root, p), 'utf8');
const problems = [];
const check = (ok, msg) => { if (!ok) problems.push(msg); };

const csprojVersion = (p) => /<Version>([^<]+)<\/Version>/.exec(read(p))?.[1];
const appVersion = csprojVersion('src/DownloadManager.App/DownloadManager.App.csproj');
const expected = process.argv[2]?.replace(/^v/, '') || appVersion;
check(!!appVersion, 'App csproj has no <Version>');

// ---- versions
check(appVersion === expected, `App version ${appVersion} != ${expected}`);
const hostVersion = csprojVersion('src/DownloadManager.NativeHost/DownloadManager.NativeHost.csproj');
check(hostVersion === undefined || hostVersion === expected, `NativeHost csproj <Version> ${hostVersion} != ${expected}`);
check(csprojVersion('Directory.Build.props') === expected, `Directory.Build.props <Version> must be ${expected}`);
const manifest = JSON.parse(read('src/DownloadManager.Extension/manifest.json'));
check(manifest.version === expected, `extension manifest version ${manifest.version} != ${expected}`);
check(/#define AppVersion "([^"]+)"/.exec(read('installer/Fetchly.iss'))?.[1] === expected, 'installer default AppVersion is not ' + expected);
check(new RegExp(`^## ${expected.replace('.', '\\.')}\\b`, 'm').test(read('CHANGELOG.md').split('\n').filter((l) => l.startsWith('## '))[0] ?? ''), `CHANGELOG top entry is not ${expected}`);

check(/<ReleaseDate[^>]*>\d{4}-\d{2}-\d{2}<\/ReleaseDate>/.test(read('Directory.Build.props')), 'Directory.Build.props needs <ReleaseDate>yyyy-MM-dd</ReleaseDate> (used by the license updates window)');

// ---- website: version in the structured data, and every download button connected to the latest release
const site = read('docs/index.html');
check(new RegExp(`"softwareVersion":"${expected.replaceAll('.', '\\.')}"`).test(site), `docs/index.html softwareVersion is not ${expected}`);
for (const page of ['docs/index.html', 'docs/download-manager.html', 'docs/idm-alternative.html']) {
  const html = read(page);
  check(html.includes('data-release-download') && html.includes('src="release.js"'), `${page} download buttons are not connected to release.js`);
}

// ---- no stale version literals in release plumbing
for (const f of ['.github/workflows/release.yml', '.github/workflows/build.yml', 'scripts/build-installer.ps1', 'scripts/build-exe.ps1',
  'scripts/package-edge-extension.ps1', 'installer/Fetchly.iss', 'docs/EDGE-STORE.md']) {
  check(!/\b1\.(?:3\.[01]|2\.0|0\.0)\b/.test(read(f)), `${f} still contains a stale 1.x version`);
}

// ---- native host name / extension ID
const hostName = 'com.fetchly.nativehost';
const walk = (dir) => readdirSync(join(root, dir)).flatMap((n) => {
  if (['.git', 'node_modules', 'bin', 'obj', 'artifacts'].includes(n)) return [];
  const rel = join(dir, n);
  return statSync(join(root, rel)).isDirectory() ? walk(rel) : [rel];
});
const textFiles = walk('.').filter((f) => /\.(cs|js|mjs|ps1|iss|json|yml|md|html|bat)$/i.test(f) && !f.endsWith('validate-release.mjs'));
for (const f of textFiles) check(!/com\.vexrin\.nativehost/i.test(read(f)), `${f} references the stale host name com.vexrin.nativehost`);
check(read('src/DownloadManager.Core/Ipc/IpcProtocol.cs').includes(`"${hostName}"`), 'IpcProtocol.HostName mismatch');
check(read('src/DownloadManager.Extension/lib/native.js').includes(`'${hostName}'`), 'extension HOST_NAME mismatch');
check(read('scripts/register-native-host.ps1').includes(`'${hostName}'`), 'register-native-host.ps1 host name mismatch');

const id = read('src/DownloadManager.Extension/extension-id.txt').trim();
const hex = createHash('sha256').update(Buffer.from(manifest.key, 'base64')).digest('hex').slice(0, 32);
const derived = [...hex].map((c) => String.fromCharCode(97 + parseInt(c, 16))).join('');
check(derived === id, `manifest key derives ${derived}, extension-id.txt has ${id}`);
check(read('scripts/setup-browser-extension.ps1').includes(id), 'setup-browser-extension.ps1 uses a different extension ID');
check(read('installer/Fetchly.iss').includes(id), 'installer registry key uses a different extension ID');

// ---- files that must / must not ship with the extension
const ext = 'src/DownloadManager.Extension';
for (const f of readdirSync(join(root, ext))) check(!/\.(bak|orig|tmp)$/i.test(f), `stray file ${ext}/${f} would be packaged`);
const referenced = [manifest.background.service_worker, manifest.action.default_popup, manifest.options_ui.page,
  ...manifest.content_scripts.flatMap((c) => c.js), ...Object.values(manifest.icons)];
for (const f of referenced) check(existsSync(join(root, ext, f)), `manifest references missing file ${f}`);

// ---- native host launches the app that is really built
check(read('src/DownloadManager.NativeHost/AppForwarder.cs').includes('"Vexrin.exe"'), 'AppForwarder does not launch Vexrin.exe');

if (problems.length) {
  console.error(`Release validation FAILED (${problems.length}):\n - ` + problems.join('\n - '));
  process.exit(1);
}
console.log(`Release validation passed for version ${expected}; host ${hostName}; extension ${id}.`);
