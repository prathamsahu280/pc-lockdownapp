/*
 * WhatsApp Web policy:
 *   - block FILE UPLOAD / sending (hide the attach button; block drag-drop and paste of files) while
 *     leaving downloads working,
 *   - lock the account to one number (hide logout / "link a device" so it can't be switched).
 * Settings come from the owner console via managed storage (browser.storage.managed).
 *
 * NOTE: WhatsApp changes its page structure often. The SELECTORS below are the part most likely to need
 * updating over time. Uploading is also blocked at the event level (drop/paste), which is harder to bypass
 * than just hiding a button.
 */
(() => {
  let blockUpload = true;
  let blockSwitch = true;

  const norm = (s) => (s || "").trim().toLowerCase();

  function loadConfig(cb) {
    try {
      chrome.storage.managed.get(
        ["whatsAppBlockFileUpload", "whatsAppBlockAccountSwitch"],
        (cfg) => {
          blockUpload = !(cfg && cfg.whatsAppBlockFileUpload === false);
          blockSwitch = !(cfg && cfg.whatsAppBlockAccountSwitch === false);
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

  // --- block file uploads at the event level (covers drag-drop and paste, not just the button) ---
  function installUploadEventBlockers() {
    if (installUploadEventBlockers._done) return;
    installUploadEventBlockers._done = true;
    const hasFiles = (dt) =>
      (dt && dt.files && dt.files.length > 0) ||
      (dt && dt.items && Array.from(dt.items).some((i) => i.kind === "file"));
    const stop = (e, dt) => { if (blockUpload && hasFiles(dt)) { e.preventDefault(); e.stopImmediatePropagation(); } };
    document.addEventListener("dragover", (e) => stop(e, e.dataTransfer), true);
    document.addEventListener("drop",     (e) => stop(e, e.dataTransfer), true);
    document.addEventListener("paste",    (e) => stop(e, e.clipboardData), true);
  }

  function hideUploadButtons() {
    if (!blockUpload) return;
    // The attach / "+" button that opens the file picker (WhatsApp has moved this around a lot).
    const sel = [
      '[title="Attach"]', '[aria-label="Attach"]',
      '[data-icon="plus"]', '[data-icon="clip"]', '[data-icon="attach-menu-plus"]',
      '[data-icon="plus-rounded"]',
    ];
    document.querySelectorAll(sel.join(",")).forEach((el) => {
      const btn = el.closest('div[role="button"], button, span[role="button"]') || el;
      btn.classList.add("dlk-hidden");
    });
    // Also neutralise any hidden <input type=file> WhatsApp keeps in the DOM.
    document.querySelectorAll('input[type="file"]').forEach((inp) => { inp.disabled = true; });
  }

  function blockAccountSwitch() {
    if (!blockSwitch) return;
    const kill = ["log out", "log out of all devices", "linked devices", "link a device"];
    document.querySelectorAll('div[role="button"], li[role="button"], [role="menuitem"], button').forEach((el) => {
      const txt = norm(el.textContent);
      if (kill.some((k) => txt === k || txt.startsWith(k))) el.classList.add("dlk-hidden");
    });
  }

  // If the account is locked and WhatsApp shows the login/QR screen (i.e. it got logged out), cover it so
  // a DIFFERENT number can't be linked. The owner re-links by temporarily turning the lock off.
  function blockLoginScreen() {
    if (!blockSwitch) return;
    const txt = document.body ? document.body.innerText : "";
    const onLogin = /log in to whatsapp|steps to log in|link with phone number|to use whatsapp on your computer/i.test(txt);
    let ov = document.getElementById("dlk-login-block");
    if (onLogin) {
      if (!ov) {
        ov = document.createElement("div");
        ov.id = "dlk-login-block";
        ov.style.cssText = "position:fixed;inset:0;z-index:2147483647;background:#0e1726;color:#e7ecf3;" +
          "display:flex;align-items:center;justify-content:center;text-align:center;padding:40px;" +
          "font:16px 'Segoe UI',Arial,sans-serif";
        ov.innerHTML = "<div><div style='font-size:40px'>&#128274;</div>" +
          "<h2>WhatsApp is locked to one account</h2>" +
          "<p style='color:#9fb0c6'>Ask the owner to re-link this device.</p></div>";
        (document.body || document.documentElement).appendChild(ov);
      }
    } else if (ov) {
      ov.remove();
    }
  }

  function apply() {
    ensureStyle();
    hideUploadButtons();
    blockAccountSwitch();
    blockLoginScreen();
  }

  function start() {
    installUploadEventBlockers();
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
