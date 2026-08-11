/*
 * Global share guard (runs on every site + every frame):
 *   Stop the designer SENDING a design file out through the browser — block attaching/uploading files via
 *   file pickers, drag-drop, and paste-of-file. Downloads and normal browsing are untouched, and desktop
 *   design tools (Photoshop, CorelDRAW, Affinity) are completely unaffected because they open local files,
 *   not the browser.
 *
 *   Exceptions: hosts in uploadAllowedHosts (default: Google Drive, locked to one account by google.js) —
 *   and any web design/import site the owner adds — keep working normally.
 *
 * Settings arrive from the owner console via managed storage (browser.storage.managed).
 */
(() => {
  let blockShare = true;
  let allowedHosts = [];

  const host = (location.hostname || "").toLowerCase();

  function loadConfig(cb) {
    try {
      chrome.storage.managed.get(["blockAllUploads", "uploadAllowedHosts"], (cfg) => {
        blockShare = !(cfg && cfg.blockAllUploads === false);
        allowedHosts = (cfg && Array.isArray(cfg.uploadAllowedHosts)) ? cfg.uploadAllowedHosts : [];
        cb();
      });
    } catch (e) { cb(); }
  }

  const hostAllowed = () => allowedHosts.some((h) => {
    h = (h || "").trim().toLowerCase();
    return h && (host === h || host.endsWith("." + h));
  });

  // "active" = we should block sending on THIS page.
  const active = () => blockShare && !hostAllowed();

  function ensureStyle() {
    if (document.getElementById("dlk-guard-style")) return;
    const st = document.createElement("style");
    st.id = "dlk-guard-style";
    st.textContent = `.dlk-noupload{opacity:.45 !important;cursor:not-allowed !important;pointer-events:none !important;}`;
    (document.head || document.documentElement).appendChild(st);
  }

  function disableFileInputs() {
    if (!active()) return;
    document.querySelectorAll('input[type="file"]').forEach((inp) => {
      if (!inp.disabled) inp.disabled = true;
      inp.classList.add("dlk-noupload");
      inp.title = "Sending files is turned off on this PC.";
    });
  }

  const hasFiles = (dt) =>
    (dt && dt.files && dt.files.length > 0) ||
    (dt && dt.items && Array.from(dt.items).some((i) => i.kind === "file"));

  function installEventBlockers() {
    if (installEventBlockers._done) return;
    installEventBlockers._done = true;

    // Block clicking any file input (covers inputs created after our sweep runs).
    document.addEventListener("click", (e) => {
      if (!active()) return;
      const path = e.composedPath ? e.composedPath() : [e.target];
      for (const el of path) {
        if (el && el.tagName === "INPUT" && (el.type || "").toLowerCase() === "file") {
          e.preventDefault(); e.stopImmediatePropagation();
          toast("Sending / attaching files is turned off on this PC.");
          return;
        }
      }
    }, true);

    // Block drag-drop and paste of actual FILES (typing / pasting text is unaffected).
    const stop = (e, dt) => { if (active() && hasFiles(dt)) { e.preventDefault(); e.stopImmediatePropagation(); toast("Sending files is turned off on this PC."); } };
    document.addEventListener("dragover", (e) => stop(e, e.dataTransfer), true);
    document.addEventListener("drop",     (e) => stop(e, e.dataTransfer), true);
    document.addEventListener("paste",    (e) => stop(e, e.clipboardData), true);

    // Some pages open the picker programmatically via input.showPicker(); neutralise it for file inputs.
    try {
      const proto = HTMLInputElement.prototype;
      if (proto.showPicker) {
        const orig = proto.showPicker;
        proto.showPicker = function () {
          if (active() && (this.type || "").toLowerCase() === "file") { toast("Sending files is turned off on this PC."); return; }
          return orig.apply(this, arguments);
        };
      }
    } catch (e) {}
  }

  let toastAt = 0;
  function toast(msg) {
    const now = Date.now ? Date.now() : +new Date();
    if (now - toastAt < 1500) return;
    toastAt = now;
    let t = document.getElementById("dlk-toast");
    if (!t) {
      t = document.createElement("div");
      t.id = "dlk-toast";
      t.style.cssText = "position:fixed;bottom:24px;left:50%;transform:translateX(-50%);z-index:2147483647;" +
        "background:#0e1726;color:#e7ecf3;border:1px solid #2a3a56;border-radius:10px;padding:12px 18px;" +
        "font:14px 'Segoe UI',Arial,sans-serif;box-shadow:0 6px 24px rgba(0,0,0,.4);max-width:80vw";
      (document.body || document.documentElement).appendChild(t);
    }
    t.textContent = "🔒 " + msg;
    t.style.display = "block";
    clearTimeout(toast._h);
    toast._h = setTimeout(() => { if (t) t.style.display = "none"; }, 2600);
  }

  function apply() { ensureStyle(); disableFileInputs(); }

  function start() {
    installEventBlockers();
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
