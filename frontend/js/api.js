window.API = {
  async get(path) {
    const r = await fetch(path, { cache: "no-store" });
    const data = await r.json();
    if (!r.ok || data.ok === false) throw new Error(data.error || ("HTTP " + r.status));
    return data;
  },
  async post(path, body) {
    const r = await fetch(path, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body || {})
    });
    const data = await r.json();
    if (!r.ok || data.ok === false) throw new Error(data.error || ("HTTP " + r.status));
    return data;
  },
  toast(msg, isErr) {
    const el = document.getElementById("toast");
    if (!el) return;
    el.textContent = msg;
    el.className = "toast" + (isErr ? " err" : "");
    clearTimeout(window._toastTm);
    window._toastTm = setTimeout(() => el.classList.add("hidden"), 3200);
  },
  esc(s) {
    return String(s == null ? "" : s)
      .replace(/&/g, "&amp;").replace(/</g, "&lt;")
      .replace(/>/g, "&gt;").replace(/"/g, "&quot;");
  },
  maskUser(u, privacy, alias) {
    if (!privacy) return u || "";
    if (alias) return alias;
    return "Acc ***";
  },
  maskChar(c, privacy, alias) {
    if (!c || c === "—") return "—";
    if (!privacy) return c;
    return alias || "***";
  },
  scrubSensitive(text, privacy, pairs) {
    let out = String(text == null ? "" : text);
    if (!privacy || !out || !pairs || !pairs.length) return out;
    for (const [needle, repl] of pairs) {
      if (needle && needle.length >= 3 && out.includes(needle)) {
        out = out.split(needle).join(repl);
      }
    }
    return out;
  },
  formatTime(ms) {
    if (!ms) return "";
    const d = new Date(ms);
    return d.toTimeString().slice(0, 8);
  }
};
