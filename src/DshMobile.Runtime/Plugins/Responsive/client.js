// Passive timings only. No text, keys, URLs or session identifiers are collected.
function observeComposer() {
  if (window.location?.hostname !== '127.0.0.1' || window.top !== window ||
      typeof MutationObserver !== 'function') return () => {};
  const selector = '[data-composer-card] [data-composer-input][role="textbox"]';
  let frame, timeout, editor, change, found = false, stopped = false;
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
    if (editor && !found) {
      found = true;
      console.info('dshmobile:editor-found');
    }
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

// Diagnostic only. Emit transition categories, never field values, identifiers or URLs.
function observeViewport() {
  const vp = window.visualViewport;
  if (window.location?.hostname !== '127.0.0.1' || window.top !== window ||
      !vp?.addEventListener) return () => {};
  const events = new AbortController();
  const options = {passive:true, capture:true, signal:events.signal};
  let frame = 0, last = '';
  function measure() {
    frame = 0;
    const field = document.activeElement;
    if (!field?.matches?.('input,textarea,select,[contenteditable="true"]')) { last = ''; return; }
    const rect = field.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    const state = rect.top < vp.offsetTop - 1 || rect.bottom > vp.offsetTop + vp.height + 1 ||
      rect.left < vp.offsetLeft - 1 || rect.right > vp.offsetLeft + vp.width + 1 ?
      'field-clipped' : 'field-visible';
    if (last !== state) console.info('dshmobile:' + state);
    last = state;
  }
  function schedule() {
    if (!frame) frame = requestAnimationFrame(measure);
  }
  vp.addEventListener('resize', schedule, options);
  vp.addEventListener('scroll', schedule, options);
  document.addEventListener('focusin', schedule, options);
  document.addEventListener('focusout', schedule, options);
  return () => { events.abort(); cancelAnimationFrame(frame); };
}

// Per-surface rules for the verified rc.3 modules. No interaction handlers or DOM rewrites.
// Keep each style independently disposable. A missing panel or unsupported selector is a no-op.
const pluginRules = {
  manager: `
    /* rc.3 reuses the list scroller for details. Give a newly mounted detail its
       own scroll origin and move the trailing space inside it. Keep the list intact. */
    [data-plugin-panel] [data-plugin-body]:has(> :is([data-plugin-item-detail], [data-plugin-row-detail], [data-plugin-detail])) {
      padding-block-end: 0;
    }
    [data-plugin-panel] [data-plugin-body] > :is([data-plugin-item-detail], [data-plugin-row-detail], [data-plugin-detail]) {
      box-sizing: border-box;
      flex: 1 1 auto;
      min-block-size: 0;
      overflow-y: auto;
      padding-block-end: 48px;
    }
    [data-plugin-panel] :is([data-plugin-package], [data-plugin-item]) > div > div > div > button[type="button"][aria-label]:not([role]),
    [data-plugin-panel] [data-plugin-row] button[type="button"]:not([role]) {
      min-inline-size: 0;
      max-inline-size: 100%;
      white-space: normal;
      overflow-wrap: anywhere;
      text-align: start;
    }
    [data-plugin-panel] :is([data-plugin-package], [data-plugin-item]) > div > div > span[id] {
      -webkit-line-clamp: 2;
      overflow-wrap: anywhere;
    }
    [data-plugin-panel] [data-plugin-toolbar] button,
    [data-plugin-panel] [data-client-sync-failure] button,
    [data-plugin-panel] :is([data-plugin-item-detail], [data-plugin-row-detail], [data-plugin-detail])
      > [data-window-drag] button[type="button"][aria-label]:not([role]),
    [data-plugin-panel] [data-plugin-group] h3 + button,
    [data-plugin-panel] [data-mine-group] > div > h2 + button[type="button"][aria-label],
    [data-plugin-panel] :is([data-plugin-item-detail], [data-plugin-row-detail], [data-plugin-detail])
      > [data-window-drag] > button[aria-label] {
      box-sizing: border-box;
      min-inline-size: 48px;
      min-block-size: 48px;
      max-inline-size: 100%;
      white-space: normal;
      overflow-wrap: anywhere;
    }
    [data-plugin-panel] [data-plugin-source] dl > div {
      display: grid;
      grid-template-columns: minmax(0, 1fr);
      gap: 4px;
    }
    [data-plugin-panel] [data-plugin-source] :is(dt, dd, code),
    [data-plugin-panel] :is([data-plugin-runtime-error], [data-client-sync-failure], [data-package-meta-error]) {
      min-inline-size: 0;
      max-inline-size: 100%;
      margin-inline: 0;
      overflow-wrap: anywhere;
      white-space: normal;
    }
  `,
  content: `
    :is([data-plugin-panel] [data-plugin-config], [data-cordis-business-view]) {
      min-inline-size: 0;
      max-inline-size: 100%;
      overflow-wrap: anywhere;
    }
    :is([data-plugin-panel] [data-plugin-config], [data-cordis-business-view]) :is(pre, table) {
      box-sizing: border-box;
      max-inline-size: 100%;
      overflow-x: auto;
      overscroll-behavior-inline: contain;
    }
    :is([data-plugin-panel] [data-plugin-config], [data-cordis-business-view]) table {
      display: block;
    }
    :is([data-plugin-panel] [data-plugin-config], [data-cordis-business-view]) pre {
      white-space: pre;
      overflow-wrap: normal;
    }
    :is([data-plugin-panel] [data-plugin-config], [data-cordis-business-view]) img:not([height]) {
      max-inline-size: 100%;
      block-size: auto;
    }
    [data-plugin-panel] [data-plugin-config] :is(fieldset, legend, label, [role="alert"]) {
      box-sizing: border-box;
      min-inline-size: 0;
      max-inline-size: 100%;
      overflow-wrap: anywhere;
    }
    [data-plugin-panel] [data-plugin-config] :is(input, select, textarea, [role="alert"]) {
      scroll-margin-block: 16px;
    }
    [data-plugin-panel] [data-plugin-config] :is(input[type="password"], input[type="number"],
      input[type="email"], input[type="search"], input[type="url"], input[type="text"], input:not([type]),
      select, textarea, button[type="submit"], button[type="reset"]) {
      box-sizing: border-box;
      max-inline-size: 100%;
      min-inline-size: min(48px, 100%);
      min-block-size: 48px;
      font-size: max(16px, 1em);
    }
  `,
  install: `
    /* The installer and registry use portals outside data-plugin-panel.
       Require both the spec field and source chooser to identify the idle wizard. */
    [role="dialog"][aria-modal="true"]:is(:has([data-install-phase]),
      :has(input[data-modal-autofocus][type="text"]):has(button[aria-expanded][aria-controls][aria-haspopup="dialog"])) {
      box-sizing: border-box;
      max-inline-size: 100%;
      max-block-size: 100%;
      min-inline-size: 0;
      overflow-wrap: anywhere;
      overflow-y: auto;
    }
    [role="dialog"][aria-modal="true"]:is(:has([data-install-phase]),
      :has(input[data-modal-autofocus][type="text"]):has(button[aria-expanded][aria-controls][aria-haspopup="dialog"]))
      :is(button, input[type="text"]),
    fieldset[data-install-registry] :is(label, input:not([type="radio"])) {
      box-sizing: border-box;
      min-inline-size: min(48px, 100%);
      max-inline-size: 100%;
      min-block-size: 48px;
      block-size: auto;
      overflow-wrap: anywhere;
      white-space: normal;
      scroll-margin-block: 12px;
    }
    [role="dialog"][aria-modal="true"]:has(button[aria-haspopup="dialog"][aria-controls])
      input[type="text"][data-modal-autofocus] {
      font-size: max(16px, 1em);
      inline-size: 100%;
    }
    /* The source field has a leading indent aligned with the radio label. */
    fieldset[data-install-registry] input[type="text"] {
      font-size: max(16px, 1em);
      inline-size: auto;
      align-self: stretch;
    }
    fieldset[data-install-registry] {
      max-block-size: min(60dvh, 28rem);
      overflow-y: auto;
      overflow-wrap: anywhere;
    }
    @media (max-height: 520px) {
      [role="dialog"][aria-modal="true"]:is(:has([data-install-phase]),
        :has(input[data-modal-autofocus][type="text"]):has(button[aria-expanded][aria-controls][aria-haspopup="dialog"])) > div {
        flex: none;
        overflow-y: visible;
      }
    }
  `,
  connectors: `
    :is([data-connector-page], [data-connectors][data-connector-detail], [data-custom-server-page]) :is(fieldset, legend, label, [role="alert"], li) {
      box-sizing: border-box;
      min-inline-size: 0;
      max-inline-size: 100%;
      overflow-wrap: anywhere;
    }
    :is([data-connector-page], [data-connectors][data-connector-detail], [data-custom-server-page]) :is(input:not([type="checkbox"],[type="radio"]), textarea, select) {
      box-sizing: border-box;
      min-inline-size: 0;
      max-inline-size: 100%;
      min-block-size: 48px;
      font-size: max(16px, 1em);
      scroll-margin-block: 12px;
    }
    [data-custom-server-page] button:not([role]),
    [data-connectors][data-connector-detail] button:not([role]),
    [data-connector-page] button:not([role]) {
      min-block-size: 48px;
      min-inline-size: 48px;
      max-inline-size: 100%;
      white-space: normal;
      overflow-wrap: anywhere;
    }
    /* Key and value use the full line. Secret flag and remove stay in DOM order.
       One-argument rows have only one span, so their two-column grid stays intact. */
    [data-custom-server-page] fieldset > div:has(> span:nth-child(2) > input):has(> button:last-child) {
      grid-template-columns: minmax(0, 1fr) auto;
      row-gap: 8px;
    }
    [data-custom-server-page] fieldset > div:has(> span:nth-child(2) > input):has(> button:last-child)
      > span:nth-child(-n+2) {
      grid-column: 1 / -1;
      min-inline-size: 0;
    }
    [data-custom-server-page] fieldset > div > label:has(input[type="checkbox"]) {
      min-block-size: 48px;
    }
  `,
  cordis: `
    [data-cordis-panel] [data-cordis-row] > div,
    [data-cordis-panel] [data-cordis-row] div:has(> button:is([data-cordis-approve], [data-cordis-approve-plugin],
      [data-cordis-decline], [data-cordis-switch], [data-cordis-remove])) {
      min-inline-size: 0;
      max-inline-size: 100%;
      flex-wrap: wrap;
      overflow-wrap: anywhere;
    }
    [data-cordis-panel] [data-cordis-row] > div:first-child > span {
      max-inline-size: 100%;
      white-space: normal;
      overflow-wrap: anywhere;
    }
    [data-cordis-panel] [data-cordis-row] button:is([data-cordis-approve], [data-cordis-approve-plugin],
      [data-cordis-decline], [data-cordis-switch], [data-cordis-remove]) {
      min-inline-size: 48px;
      min-block-size: 48px;
    }
  `
};

// Only the C# installer can select the variant for a pinned client at DSH start.
const verifiedFreeModels = false;
if (verifiedFreeModels) {
  pluginRules.openCodeFree = `
    body > button.ozf-launcher[aria-label] {
      min-block-size: 48px;
      max-inline-size: calc(100% - 28px);
      top: min(calc(50% + 64px), calc(100% - 32px));
    }
    body > aside.ozf-drawer:not(.open) {
      visibility: hidden;
    }
    body > aside.ozf-drawer, body > .ozf-auth-overlay, body > .ozf-overlay {
      box-sizing: border-box;
      overflow-wrap: anywhere;
    }
    body > aside.ozf-drawer .ozf-drawer-body {
      min-block-size: 0;
      overscroll-behavior: contain;
    }
    body > aside.ozf-drawer :is(button, .ozf-btn, .ozf-foot a, .ozf-setup input),
    body > .ozf-auth-overlay .ozf-auth-box :is(input,button),
    body > .ozf-overlay .ozf-dialog button {
      box-sizing: border-box;
      min-block-size: 48px;
      min-inline-size: min(48px, 100%);
      max-inline-size: 100%;
      scroll-margin-block: 8px;
      white-space: normal;
      overflow-wrap: anywhere;
    }
    body > aside.ozf-drawer :is(.ozf-foot a,.ozf-btn) {
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }
    body > aside.ozf-drawer :is(.ozf-batch-bar,.ozf-code),
    body > .ozf-overlay .ozf-dialog .ozf-actions {
      flex-wrap: wrap;
    }
    body > aside.ozf-drawer :is(.ozf-name,.ozf-article-title,.ozf-code code) {
      min-inline-size: 0;
      overflow-wrap: anywhere;
      white-space: normal;
    }
    body > aside.ozf-drawer .ozf-code code {
      flex-basis: 10em;
      user-select: text;
    }
    body > .ozf-auth-overlay, body > .ozf-overlay:has(> .ozf-dialog) {
      padding: 12px;
    }
    body > .ozf-auth-overlay > .ozf-auth-box[role="dialog"],
    body > .ozf-overlay > .ozf-dialog {
      box-sizing: border-box;
      max-block-size: 100%;
      overflow-y: auto;
      overscroll-behavior: contain;
      padding: 16px;
    }
    body > .ozf-auth-overlay .ozf-auth-box h3 {
      min-block-size: 42px;
      padding-inline-end: 48px;
    }
    body > .ozf-auth-overlay .ozf-auth-box input,
    body > aside.ozf-drawer .ozf-setup input {
      font-size: 16px;
    }
    @media (prefers-reduced-motion: reduce) {
      body > aside.ozf-drawer, body > button.ozf-launcher { transition: none; }
    }
  `;
}

function mountRule(name, css) {
  const id = 'dshmobile-web-responsive-' + name;
  if (document.getElementById(id)) return () => {};
  const style = document.createElement('style');
  style.id = id;
  style.textContent = '@media (max-width: 767px) {\n' + css + '\n}';
  document.head.appendChild(style);
  return () => style.remove();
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
            [data-plugin-panel] :is([data-plugin-item-detail], [data-plugin-row-detail], [data-plugin-detail])
              > [data-window-drag] button[role="switch"][aria-checked],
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
              min-inline-size: 48px;
              min-block-size: 48px;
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
              min-block-size: 48px;
              font-size: max(16px, 1em);
            }
          }
          /* At ~100 CSS px with a landscape IME the empty welcome pane cannot
             fit both the hero and the editor. Only lift the focused draft. */
          @media (max-height: 180px) and (pointer: coarse), (max-height: 180px) and (max-width: 767px) {
            [data-conversation-content][data-content-phase="hero"] [data-composer-card]:focus-within {
              position: fixed;
              inset: auto 8px 0;
              margin-inline: auto;
              width: calc(100% - 16px);
              max-block-size: 100dvh;
              padding-block-start: 0;
              gap: 0;
              overflow-y: auto;
              overscroll-behavior-block: contain;
              z-index: 12;
            }
            [data-content-phase="hero"] [data-composer-card]:focus-within [data-input-scroll] {
              max-block-size: clamp(32px, 40dvh, 56px);
              flex-shrink: 0;
            }
            [data-content-phase="hero"] [data-composer-card]:focus-within [data-composer-input] {
              min-block-size: 32px;
              padding-block: 2px;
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
        const dispose = [() => style.remove()];
        for (const [name, css] of Object.entries(pluginRules)) {
          try { dispose.push(mountRule(name, css)); }
          catch { /* Other surfaces and the standard controls remain usable. */ }
        }
        try { dispose.push(observeComposer()); }
        catch { /* Optional timing must not prevent style cleanup. */ }
        try { dispose.push(observeViewport()); }
        catch { /* Optional visual viewport API. */ }
        return () => { for (const remove of dispose.splice(0).reverse()) remove(); };
      });
    }
  })
});
