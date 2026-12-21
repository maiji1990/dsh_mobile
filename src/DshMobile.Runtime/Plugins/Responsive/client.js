// DSH Web client module. No event interception or access to session data.
window.__ModuleLoader__.load({
  id: 'dshmobile-web-responsive',
  factory: () => ({
    apply(ctx) {
      ctx.effect(() => {
        const id = 'dshmobile-web-responsive-plugin-switch-v1';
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
          }`;
        document.head.appendChild(style);
        return () => style.remove();
      });
    }
  })
});
