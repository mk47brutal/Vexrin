// Magnet links: a plain left-click opens the torrent in Vexrin (where the files are chosen).
// When integration is off, torrents are turned off, or Vexrin cannot be reached, the browser opens the link as usual.
(() => {
  if (window.__vexrinMagnet) return;
  window.__vexrinMagnet = true;

  const MAGNET = /^magnet:\?/i;

  function magnetFrom(event) {
    for (const node of event.composedPath?.() ?? []) {
      if (node instanceof HTMLAnchorElement && MAGNET.test(node.href)) return node.href;
      if (node === document) break;
    }
    return null;
  }

  function openNormally(href) {
    try { window.location.href = href; } catch { /* nothing else to do */ }
  }

  document.addEventListener('click', (event) => {
    if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    const href = magnetFrom(event);
    if (!href) return;
    event.preventDefault();
    event.stopPropagation();
    try {
      chrome.runtime.sendMessage({ type: 'vexrin-magnet', magnet: href }).then(
        (reply) => { if (!reply?.handled) openNormally(href); },
        () => openNormally(href),
      );
    } catch {
      openNormally(href); // the extension was updated or removed while the page stayed open
    }
  }, true);
})();
