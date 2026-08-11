/*
 * Canva policy: hide the Share button (downloads still work) and optionally block account switching
 * (logout / switch account). Settings come from the owner console via managed storage.
 *
 * IMPORTANT: this only affects THIS machine's browser. A Canva design lives in the user's Canva cloud
 * account and can be shared from any other device. The real fix is an owner-owned Canva Teams account.
 *
 * NOTE: Canva's markup is heavily obfuscated (hashed class names), so we match by visible text /
 * aria-label. Expect to tune these strings when Canva changes its UI.
 */
(() => {
  let hideShare = true;
  let blockSwitch = true;

  const norm = (s) => (s || "").trim().toLowerCase();

  function loadConfig(cb) {
    try {
      chrome.storage.managed.get(
        ["canvaHideShare", "canvaBlockAccountSwitch"],
        (cfg) => {
          hideShare = !(cfg && cfg.canvaHideShare === false);
          blockSwitch = !(cfg && cfg.canvaBlockAccountSwitch === false);
          cb();
        }
      );
    } catch (e) { cb(); }
  }

  function ensureStyle() {
    if (document.getElementById("dlk-style")) return;
    const st = document.createElement("style");
    st.id = "dlk-style";
    st.textContent = `.dlk-hidden { display: none !important; }`;
    (document.head || document.documentElement).appendChild(st);
  }

  function matches(el, words) {
    const label = norm(el.getAttribute && el.getAttribute("aria-label"));
    const txt = norm(el.textContent);
    return words.some((w) => label === w || txt === w);
  }

  function apply() {
    ensureStyle();

    if (hideShare) {
      // The Share button in the top bar. Match a button whose label/text is exactly "share".
      document.querySelectorAll('button, [role="button"], a').forEach((el) => {
        if (matches(el, ["share"])) {
          // hide the button (and its immediate wrapper so no empty gap/click target remains)
          const target = el.closest('[data-testid], div') || el;
          target.classList.add("dlk-hidden");
        }
      });
    }

    if (blockSwitch) {
      const kill = ["log out", "logout", "sign out", "switch account", "switch teams"];
      document.querySelectorAll('button, [role="button"], [role="menuitem"], a').forEach((el) => {
        if (matches(el, kill)) el.classList.add("dlk-hidden");
      });
    }
  }

  function start() {
    apply();
    const obs = new MutationObserver(() => {
      if (start._q) return;
      start._q = true;
      requestAnimationFrame(() => { start._q = false; apply(); });
    });
    obs.observe(document.documentElement, { childList: true, subtree: true });
    setInterval(apply, 2000);
  }

  loadConfig(() => {
    if (document.readyState === "loading")
      document.addEventListener("DOMContentLoaded", start);
    else start();
  });
})();
