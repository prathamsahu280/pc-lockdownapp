/*
 * Google account lock (best-effort): keep Google/Drive tied to ONE account, so a file uploaded to Drive can
 * only go to the owner's account (not the designer's personal one). It hides "add another account" / account
 * switching and covers the add-account sign-in pages with a lock screen.
 *
 * LIMIT: robust Google account control on plain Firefox (no Google Workspace) is best-effort — this hides the
 * switch UI and blocks the add-account pages, but the dependable version is an owner-controlled Google
 * Workspace with DLP. Settings arrive via managed storage.
 */
(() => {
  let lock = false;

  const norm = (s) => (s || "").trim().toLowerCase();

  function loadConfig(cb) {
    try {
      chrome.storage.managed.get(["googleAccountLock"], (cfg) => {
        lock = !!(cfg && cfg.googleAccountLock);
        cb();
      });
    } catch (e) { cb(); }
  }

  function ensureStyle() {
    if (document.getElementById("dlk-style")) return;
    const st = document.createElement("style");
    st.id = "dlk-style";
    st.textContent = `.dlk-hidden{display:none !important;}`;
    (document.head || document.documentElement).appendChild(st);
  }

  function hideSwitchers() {
    const kill = ["add another account", "add account", "use another account",
                  "sign out", "sign out of all accounts", "remove an account", "remove account"];
    document.querySelectorAll('a, button, [role="button"], [role="menuitem"], [role="link"]').forEach((el) => {
      const t = norm(el.textContent);
      const al = norm(el.getAttribute && el.getAttribute("aria-label"));
      if (kill.some((k) => t === k || t.startsWith(k) || al === k || al.startsWith(k)))
        el.classList.add("dlk-hidden");
    });
  }

  // Cover the "add account" / different-account sign-in pages so a second Google account can't be linked.
  // (We deliberately do NOT block a normal re-auth of the already signed-in account.)
  function guardAuthPages() {
    const url = location.href.toLowerCase();
    const adding = /accounts\.google\.com\/(addsession|accountchooser)/.test(url)
                || (/[?&]flowname=/.test(url) && /addsession/.test(url));
    let ov = document.getElementById("dlk-google-block");
    if (adding) {
      if (!ov) {
        ov = document.createElement("div");
        ov.id = "dlk-google-block";
        ov.style.cssText = "position:fixed;inset:0;z-index:2147483647;background:#0e1726;color:#e7ecf3;" +
          "display:flex;align-items:center;justify-content:center;text-align:center;padding:40px;" +
          "font:16px 'Segoe UI',Arial,sans-serif";
        ov.innerHTML = "<div><div style='font-size:40px'>&#128274;</div>" +
          "<h2>Google is locked to one account</h2>" +
          "<p style='color:#9fb0c6'>Adding or switching Google accounts is turned off on this PC.<br>" +
          "Ask the owner if you need to change it.</p></div>";
        (document.body || document.documentElement).appendChild(ov);
      }
    } else if (ov) { ov.remove(); }
  }

  function apply() {
    ensureStyle();
    if (!lock) return;
    hideSwitchers();
    guardAuthPages();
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
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start);
    else start();
  });
})();
