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

  // Page scrollbar: hide the native one and float a thin translucent thumb over the content (no track).
  if (window.top === window) {
    const st = document.createElement('style');
    st.textContent = 'html{scrollbar-width:none!important}html::-webkit-scrollbar{display:none!important}';
    const bar = document.createElement('div');
    bar.style.cssText = 'position:fixed;top:0;right:2px;width:4px;border-radius:4px;background:rgba(128,128,128,.45);' +
      'z-index:2147483647;opacity:0;transition:opacity .25s,width .12s;pointer-events:auto;cursor:default;will-change:transform;';
    let hide = 0, drag = null;
    const se = () => document.scrollingElement || document.documentElement;
    const update = () => {
      const s = se(), vh = window.innerHeight, sh = s.scrollHeight;
      if (sh <= vh + 1) { bar.style.display = 'none'; return; }
      bar.style.display = '';
      const h = Math.max(24, vh * vh / sh), y = (vh - h) * (s.scrollTop / (sh - vh));
      bar.style.height = h + 'px'; bar.style.transform = 'translateY(' + y + 'px)';
    };
    const show = () => {
      update(); bar.style.opacity = '1'; clearTimeout(hide);
      hide = setTimeout(() => { if (!drag) bar.style.opacity = '0'; }, 900);
    };
    bar.addEventListener('mouseenter', () => { bar.style.width = '6px'; show(); });
    bar.addEventListener('mouseleave', () => { bar.style.width = '4px'; show(); });
    bar.addEventListener('mousedown', (e) => {
      e.preventDefault(); e.stopPropagation();
      drag = { y: e.clientY, top: se().scrollTop };
    });
    window.addEventListener('mousemove', (e) => {
      if (!drag) return;
      const s = se(), vh = window.innerHeight, h = parseFloat(bar.style.height) || 24;
      s.scrollTop = drag.top + (e.clientY - drag.y) * (s.scrollHeight - vh) / Math.max(1, vh - h);
    }, true);
    window.addEventListener('mouseup', () => { if (drag) { drag = null; show(); } }, true);
    window.addEventListener('scroll', show, { passive: true });
    window.addEventListener('resize', update);
    const mount = () => {
      (document.head || document.documentElement).appendChild(st);
      document.documentElement.appendChild(bar); update();
    };
    if (document.documentElement) mount(); else document.addEventListener('DOMContentLoaded', mount);
  }
})();
