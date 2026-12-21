// Passive timings only. No text, keys, URLs or session identifiers are collected.
function observeComposer() {
  if (window.location?.hostname !== '127.0.0.1' || window.top !== window ||
      typeof MutationObserver !== 'function') return () => {};
  const selector = '[data-composer-card] [data-composer-input][role="textbox"]';
  let frame, timeout, editor, change, stopped = false;
  console.info('dshmobile:mounted');
  const events = new AbortController();
  const observer = new MutationObserver(schedule);
  function stop() {
    stopped = true;
    observer.disconnect();
    change?.disconnect();
    events.abort();
    cancelAnimationFrame(frame);
    clearTimeout(timeout);
  }
  function schedule() {
    if (!stopped && !frame) frame = requestAnimationFrame(check);
  }
  function check() {
    frame = 0;
    if (!editor?.isConnected) editor = document.querySelector(selector);
    if (!editor || !editor.isContentEditable || editor.closest('[inert],[aria-disabled="true"],[aria-hidden="true"]')) return;
    const rect = editor.getBoundingClientRect();
    const x = rect.left + rect.width / 2, y = rect.top + rect.height / 2;
    const viewport = window.visualViewport;
    if (!rect.width || !rect.height || (viewport && (x < viewport.offsetLeft || y < viewport.offsetTop ||
        x >= viewport.offsetLeft + viewport.width || y >= viewport.offsetTop + viewport.height)) ||
        !editor.contains(document.elementFromPoint(x, y)) ||
        (editor.checkVisibility && !editor.checkVisibility({opacityProperty:true, visibilityProperty:true}))) {
      schedule();
      return;
    }
    observer.disconnect();
    console.info('dshmobile:editable');
    const options = {passive:true, capture:true, signal:events.signal};
    function focus(event) {
      if (!event.isTrusted) return;
      console.info('dshmobile:focus');
      editor.removeEventListener('focus', focus, true);
    }
    editor.addEventListener('focus', focus, options);
    function accepted(signal) {
      if (events.signal.aborted || !editor.isContentEditable || !editor.isConnected) return;
      cancelAnimationFrame(frame);
      change?.disconnect();
      events.abort();
      console.info(signal);
      frame = requestAnimationFrame(() => {
        if (editor.isConnected) console.info('dshmobile:feedback');
        stop();
      });
    }
    // Some rich editors consume beforeinput and reconcile their own DOM, without a native input.
    // Report that path separately. Observe only this editor and only until the next frame.
    editor.addEventListener('beforeinput', event => {
      if (!event.isTrusted || !editor.isContentEditable || change) return;
      console.info('dshmobile:beforeinput');
      change = new MutationObserver(() => accepted('dshmobile:mutation'));
      change.observe(editor, {childList:true, subtree:true, characterData:true});
      frame = requestAnimationFrame(() => { change.disconnect(); change = undefined; });
    }, options);
    editor.addEventListener('input', event => {
      if (event.isTrusted) accepted('dshmobile:input');
    }, options);
  }
  observer.observe(document.body, {subtree:true, childList:true, attributes:true,
    attributeFilter:['contenteditable', 'aria-disabled', 'inert', 'aria-hidden']});
  timeout = setTimeout(stop, 45000);
  schedule();
  return stop;
}

window.__ModuleLoader__.load({
  id: 'dshmobile-web-responsive',
  factory: () => ({
    apply(ctx) {
      ctx.effect(() => {
        const id = 'dshmobile-web-responsive-v2';
        if (document.getElementById(id)) return () => {};
        const style = document.createElement('style');
        style.id = id;
        // The track stays 36 x 20. Transparent borders count towards layout and hit testing.
        style.textContent = `
          @media (pointer: coarse), (max-width: 600px) {
            [data-plugin-panel] :is([data-plugin-package], [data-plugin-item], [data-plugin-row])
              button[role="switch"][aria-checked]:not([data-plugin-config] *) {
              box-sizing: border-box;
              width: 48px;
              height: 48px;
              padding: 2px;
              border: solid transparent;
              border-width: 14px 6px;
              background-clip: padding-box;
              border-radius: 16px / 24px;
            }
            button[data-sidebar-opener],
            [data-conversation-header-corner] button[aria-label]:not([role="switch"]) {
              min-inline-size: 44px;
              min-block-size: 44px;
              touch-action: manipulation;
            }
            [data-plugin-panel] :is([data-plugin-name], [data-plugin-source], [data-plugin-runtime-error],
              [data-plugin-item-detail], [data-plugin-config]) {
              min-inline-size: 0;
              max-inline-size: 100%;
              overflow-wrap: anywhere;
            }
            [data-plugin-panel] [data-plugin-config] :is(textarea, select, input:not([type]), input[type="text"], input[type="url"]) {
              box-sizing: border-box;
              min-inline-size: 0;
              max-inline-size: 100%;
              min-block-size: 44px;
              font-size: max(16px, 1em);
            }
          }
          @media (max-width: 600px), (max-height: 480px) and (pointer: coarse) {
            [data-composer-card] [data-input-scroll] {
              max-block-size: clamp(64px, 30dvh, 192px);
            }
            [data-composer-card] [data-composer-input] {
              overflow-wrap: anywhere;
              min-inline-size: 0;
            }
            [data-composer-card] [data-composer-chip] {
              max-inline-size: 100%;
            }
          }`;
        document.head.appendChild(style);
        const stop = observeComposer();
        return () => { stop(); style.remove(); };
      });
    }
  })
});
