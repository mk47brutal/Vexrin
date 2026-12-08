// Connects the website to GitHub Releases: every link marked data-release-download gets the newest
// Vexrin-Setup-<version>.exe, and elements marked data-release-version show its version and size.
// Without JavaScript, or when GitHub cannot be reached, the links keep pointing at the releases page.
(() => {
  const API = 'https://api.github.com/repos/mk47brutal/Vexrin/releases/latest';
  const ALLOWED = 'https://github.com/mk47brutal/Vexrin/releases/download/';
  const INSTALLER = /^Vexrin-Setup-(\d+(?:\.\d+){1,3})\.exe$/i;
  const size = (bytes) => `${Math.round(bytes / 1048576)} MB`;

  fetch(API, { headers: { Accept: 'application/vnd.github+json' } })
    .then((r) => (r.ok ? r.json() : Promise.reject(new Error(`GitHub ${r.status}`))))
    .then((release) => {
      if (!release || release.draft || release.prerelease) return;
      const asset = (release.assets || []).find((a) =>
        INSTALLER.test(a.name) && typeof a.browser_download_url === 'string' && a.browser_download_url.startsWith(ALLOWED));
      if (!asset) return;
      const version = INSTALLER.exec(asset.name)[1];
      const label = `Version ${version} · ${size(asset.size)} · Windows`;

      for (const link of document.querySelectorAll('a[data-release-download]')) {
        link.href = asset.browser_download_url;
        link.title = `Download Vexrin ${version} for Windows (${size(asset.size)})`;
      }
      for (const el of document.querySelectorAll('[data-release-version]')) {
        el.textContent = label;
        el.hidden = false;
      }
      const demoFile = document.getElementById('intelFile');
      if (demoFile) demoFile.textContent = asset.name;
    })
    .catch(() => { /* keep the releases-page links */ });
})();
