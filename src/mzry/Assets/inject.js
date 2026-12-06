(() => {
  // mzry: minimal page hook. Runs in every frame; it only forwards a few gestures to the browser shell.
  if (window.__mzry) return; window.__mzry = 1;
  const wv = window.chrome && window.chrome.webview;
  if (!wv) return;
  const post = (m) => { try { wv.postMessage(m); } catch (_) {} };

  const linkOf = (e) => {
    const path = e.composedPath ? e.composedPath() : [];
    for (const n of path) if (n && n.tagName === 'A' && n.href) return n;
    return null;
  };
  const usable = (a) => {
    const h = a.href || '';
    return /^(https?|file|ftp):/i.test(h);
  };

  // No hover tooltips: lift the element's title while the pointer is over it, put it back on leave.
  document.addEventListener('mouseover', (e) => {
    for (let n = e.target; n && n.nodeType === 1; n = n.parentElement) {
      const t = n.getAttribute('title');
      if (t) { n.setAttribute('data-mzry-title', t); n.removeAttribute('title'); }
    }
  }, true);
  document.addEventListener('mouseout', (e) => {
    for (let n = e.target; n && n.nodeType === 1; n = n.parentElement) {
      if (n.contains(e.relatedTarget)) break;
      const t = n.getAttribute('data-mzry-title');
      if (t !== null) { n.setAttribute('title', t); n.removeAttribute('data-mzry-title'); }
    }
  }, true);

  // Ctrl+Left-click on a link -> new background tab. Bubble phase + defaultPrevented check keeps page handlers intact.
  document.addEventListener('click', (e) => {
    if (e.defaultPrevented || e.button !== 0 || !(e.ctrlKey || e.metaKey) || e.shiftKey || e.altKey) return;
    const a = linkOf(e); if (!a || !usable(a)) return;
    e.preventDefault();
    post({ t: 'open', url: a.href });
  }, false);

  // Middle-click on a link -> new background tab.
  document.addEventListener('auxclick', (e) => {
    if (e.defaultPrevented || e.button !== 1) return;
    const a = linkOf(e); if (!a || !usable(a)) return;
    e.preventDefault();
    post({ t: 'open', url: a.href });
  }, false);

  // Mouse side buttons (XButton1/XButton2) -> back / forward.
  const nav = (e) => {
    if (e.button === 3 || e.button === 4) {
      e.preventDefault();
      if (e.type === 'mouseup') post({ t: e.button === 3 ? 'back' : 'forward' });
    }
  };
  window.addEventListener('mousedown', nav, true);
  window.addEventListener('mouseup', nav, true);
})();
