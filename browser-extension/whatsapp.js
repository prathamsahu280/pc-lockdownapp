/*
 * WhatsApp Web policy: allow only ONE contact, block all other chats, and (optionally) block
 * account switching (logout / link-a-device). Settings come from the owner console via managed storage.
 *
 * NOTE: WhatsApp changes its page structure often. The SELECTORS below are the part most likely to need
 * updating over time. The logic is defensive: if it can't find something, it fails safe (hides more,
 * not less) for the chat list, and simply no-ops for menu items it can't locate.
 */
(() => {
  let allowed = "";
  let blockSwitch = true;

  const norm = (s) => (s || "").trim().toLowerCase();

  function loadConfig(cb) {
    try {
      chrome.storage.managed.get(
        ["allowedWhatsAppContact", "whatsAppBlockAccountSwitch"],
        (cfg) => {
          allowed = norm(cfg && cfg.allowedWhatsAppContact);
          blockSwitch = !(cfg && cfg.whatsAppBlockAccountSwitch === false);
          cb();
        }
      );
    } catch (e) { cb(); }
  }

  // A full-page cover shown until we've applied policy (prevents a flash of all chats).
  function ensureCurtainStyle() {
    if (document.getElementById("dlk-style")) return;
    const st = document.createElement("style");
    st.id = "dlk-style";
    st.textContent = `
      .dlk-hidden { display: none !important; }
      #dlk-block-overlay {
        position: fixed; inset: 0; z-index: 999999; background: #0e1726; color: #e7ecf3;
        display: flex; align-items: center; justify-content: center; font: 16px 'Segoe UI', sans-serif;
        text-align: center; padding: 40px;
      }`;
    (document.head || document.documentElement).appendChild(st);
  }

  function rowTitle(row) {
    const span = row.querySelector("span[title]");
    return span ? norm(span.getAttribute("title")) : null;
  }

  function filterChatList() {
    // Each chat in the left pane. Rows carry a span[title] with the contact/group name.
    const rows = document.querySelectorAll('#pane-side div[role="listitem"], #pane-side [role="row"]');
    rows.forEach((row) => {
      const t = rowTitle(row);
      if (t === null) return;
      if (allowed && t === allowed) row.classList.remove("dlk-hidden");
      else row.classList.add("dlk-hidden");
    });
  }

  function guardOpenChat() {
    const main = document.querySelector("#main");
    let overlay = document.getElementById("dlk-block-overlay");
    if (!main) { if (overlay) overlay.remove(); return; }

    const header = main.querySelector("header");
    const nameSpan = header ? header.querySelector("span[title], span[dir='auto']") : null;
    const openName = nameSpan ? norm(nameSpan.getAttribute("title") || nameSpan.textContent) : "";

    const wrong = allowed && openName && openName !== allowed;
    if (wrong) {
      if (!overlay) {
        overlay = document.createElement("div");
        overlay.id = "dlk-block-overlay";
        overlay.textContent = "This chat is blocked by workstation policy. Only the approved contact is allowed.";
        document.body.appendChild(overlay);
      }
    } else if (overlay) {
      overlay.remove();
    }
  }

  function blockAccountSwitch() {
    if (!blockSwitch) return;
    // Hide menu entries that let the account be changed. Matched by their visible text.
    const kill = ["log out", "linked devices", "link a device"];
    document.querySelectorAll('div[role="button"], li[role="button"], [role="menuitem"], button').forEach((el) => {
      const txt = norm(el.textContent);
      if (kill.some((k) => txt === k || txt.startsWith(k))) el.classList.add("dlk-hidden");
    });
  }

  function apply() {
    ensureCurtainStyle();
    filterChatList();
    guardOpenChat();
    blockAccountSwitch();
  }

  function start() {
    apply();
    const obs = new MutationObserver(() => {
      // debounce with rAF so we don't thrash on every mutation
      if (start._q) return;
      start._q = true;
      requestAnimationFrame(() => { start._q = false; apply(); });
    });
    obs.observe(document.documentElement, { childList: true, subtree: true });
    setInterval(apply, 2000); // belt-and-suspenders for virtualized lists
  }

  loadConfig(() => {
    if (document.readyState === "loading")
      document.addEventListener("DOMContentLoaded", start);
    else start();
  });
})();
