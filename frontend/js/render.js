window.Render = (function () {
  const esc = API.esc;

  function fmtPower(p) {
    if (!p || p <= 0) return "—";
    if (p >= 1e9) return (p / 1e9).toFixed(2) + "B";
    if (p >= 1e6) return (p / 1e6).toFixed(1) + "M";
    if (p >= 1e3) return (p / 1e3).toFixed(0) + "K";
    return String(p);
  }

  function fmtCountdown(sec) {
    const s = Math.max(0, Math.floor(sec || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const r = s % 60;
    const pad = (n) => String(n).padStart(2, "0");
    return h > 0 ? `${pad(h)}:${pad(m)}:${pad(r)}` : `${pad(m)}:${pad(r)}`;
  }

  function formatProxyDisplay(raw, privacy) {
    const s = String(raw || "").trim();
    if (!s) return "—";
    if (s === "auto") return "Tự chia LIVE";
    if (s === "home" || s === "Mạng gốc") return "Mạng gốc";
    let clean = s.replace(/^[a-z0-9]+:\/\//i, "");
    let hostPort = clean;
    let sessTag = "";
    if (clean.includes("@")) {
      const idx = clean.lastIndexOf("@");
      const auth = clean.slice(0, idx);
      hostPort = clean.slice(idx + 1);
      const m = auth.match(/-session-([a-zA-Z0-9]+)/i);
      if (m) sessTag = " [s:" + m[1].slice(-4) + "]";
    } else {
      const parts = clean.split(":");
      if (parts.length >= 4) {
        hostPort = parts[0] + ":" + parts[1];
        const m = parts[2].match(/-session-([a-zA-Z0-9]+)/i);
        if (m) sessTag = " [s:" + m[1].slice(-4) + "]";
      }
    }
    const existingTag = hostPort.match(/\s*(\[s:[^\]]+\])$/i);
    if (existingTag) {
      if (!sessTag) sessTag = " " + existingTag[1];
      hostPort = hostPort.slice(0, existingTag.index).trim();
    }
    if (privacy) {
      const p = hostPort.split(":");
      const host = p[0] || "";
      const port = p[1] ? ":" + p[1] : "";
      const maskedHost = host.length > 6 ? host.slice(0, 3) + "***" + host.slice(-3) : "***";
      return maskedHost + port + sessTag;
    }
    return hostPort + sessTag;
  }

  function buildPrivacyContext(state) {
    const rows = state.rows || [];
    const aliasByID = {};
    const sensitivePairs = [];
    rows.forEach((row, idx) => {
      const a = row.account || {};
      const rt = row.runtime || {};
      const alias = "Acc #" + String(idx + 1).padStart(2, "0");
      const charAlias = "NV #" + String(idx + 1).padStart(2, "0");
      aliasByID[a.id] = { alias, charAlias };
      if (a.username) sensitivePairs.push([a.username, alias]);
      const cName = rt.char_name || a.char_name || "";
      if (cName) sensitivePairs.push([cName, charAlias]);
    });
    sensitivePairs.sort((x, y) => y[0].length - x[0].length);
    return { aliasByID, sensitivePairs };
  }

  function scheduleBanner(sched, cfg) {
    const el = document.getElementById("schedBanner");
    const badge = document.getElementById("schedClockBadge");
    if (!sched) return;
    if (el) {
      const autoOn = !cfg || cfg.auto_schedule_enabled !== false;
      const wb = cfg && cfg.wake_before_min != null ? cfg.wake_before_min : 2;
      const modeTag = autoOn
        ? `<span class="pill pill-sleep" style="margin-left:4px">⏰ Tự ON/OFF · bật sớm ${esc(wb)}p</span>`
        : `<span class="pill pill-muted" style="margin-left:4px">Treo 24/7</span>`;
      el.innerHTML = `Giải đang chọn: <b>${esc(sched.tournament_name)}</b> (${esc(sched.hours_text)}) · `
        + `<b>${esc(sched.phase_label)}</b> · Giờ server VN (UTC+7): <code>${esc(sched.server_clock)}</code> ${modeTag}`;
    }
    if (badge) {
      const cls = sched.phase === "register" ? "pill-ok"
        : sched.phase === "summon" ? "pill-warn"
        : sched.phase === "fighting" ? "pill-cyan" : "pill-muted";
      badge.className = "pill " + cls;
      badge.textContent = `${sched.next_event_label || "Chờ"} · ${fmtCountdown(sched.countdown_sec)}`;
    }
  }

  function formatWakeLine(nextWakeAt, nextWakeSlot, fallbackStatus) {
    if (!nextWakeAt || nextWakeAt <= 0) {
      return fallbackStatus || "Chờ khung giải hợp lệ";
    }
    const remSec = Math.max(0, Math.ceil((nextWakeAt - Date.now()) / 1000));
    const slotTxt = nextWakeSlot || "Khung kế tiếp";
    return remSec > 0 ? `${slotTxt} · còn ${fmtCountdown(remSec)}` : `${slotTxt} · đang bật lại...`;
  }

  function updateWakeCountdowns() {
    document.querySelectorAll(".wake-cd[data-wake-at]").forEach(el => {
      const at = Number(el.dataset.wakeAt || 0);
      if (!at) return;
      el.textContent = formatWakeLine(at, el.dataset.wakeSlot || "", "");
    });
  }

  function summary(state) {
    const s = state.summary || {};
    document.getElementById("appVersion").textContent = state.app_version || "v1.0.0";
    document.getElementById("stTotal").textContent = s.total_accounts || 0;
    document.getElementById("stRoles").textContent = `${s.fighter_count || 0} / ${s.feeder_count || 0}`;
    const cfg = state.settings || {};
    const maxTabs = cfg.max_tabs || 20;
    document.getElementById("stRun").textContent = `${s.running_accounts || 0} / ${maxTabs}`;
    const stSleep = document.getElementById("stSleep");
    if (stSleep) stSleep.textContent = s.sleeping_accounts || 0;
    const tbMax = document.getElementById("topbarMaxTabs");
    if (tbMax && document.activeElement !== tbMax) tbMax.value = maxTabs;
    const tbSize = document.getElementById("topbarWinSize");
    if (tbSize && document.activeElement !== tbSize && cfg.window_width && cfg.window_height) {
      const val = `${cfg.window_width}x${cfg.window_height}`;
      if (!Array.from(tbSize.options).some(o => o.value === val)) {
        const opt = document.createElement("option");
        opt.value = val;
        opt.textContent = `${cfg.window_width}×${cfg.window_height} (Tùy chỉnh)`;
        tbSize.appendChild(opt);
      }
      tbSize.value = val;
    }
    document.getElementById("stReg").textContent = s.registered_now || 0;
    document.getElementById("stRing").textContent = s.in_ring_accounts || 0;
    document.getElementById("stWL").textContent = `${s.total_wins || 0} / ${s.total_losses || 0}`;
    document.getElementById("stDone").textContent = s.done_accounts || 0;
    const sw = document.getElementById("stSwarm");
    sw.textContent = s.swarm_running ? `ON (${s.swarm_ram_mb || 0} MB)` : "Tắt";
    sw.className = s.swarm_running ? "c-green" : "";

    document.getElementById("btnBatchStop").style.display = s.batch_running ? "" : "none";
    const priv = !!(state.settings && state.settings.privacy_mode);
    const btnPriv = document.getElementById("btnPrivacy");
    btnPriv.textContent = priv ? "🔒 Đang Che TK" : "👁 Che Tên";
    btnPriv.className = priv ? "btn btn-ok-soft" : "btn btn-ghost";
    const pxInput = document.getElementById("proxyImportText");
    if (pxInput) pxInput.classList.toggle("privacy-mask-text", priv);
    for (const sid of ["setCaptchaKey", "setTgToken", "setTgChat"]) {
      const el = document.getElementById(sid);
      if (el) el.type = priv ? "password" : "text";
    }

    scheduleBanner(s.schedule, cfg);
  }

  function accounts(state, selectedIds, filters) {
    const tbody = document.getElementById("accTableBody");
    const priv = !!(state.settings && state.settings.privacy_mode);
    const { aliasByID, sensitivePairs } = buildPrivacyContext(state);
    const svMap = {};
    (state.servers || []).forEach(sv => svMap[sv.id] = sv.name);
    const pxMap = {};
    (state.proxies || []).forEach(p => pxMap[p.id] = p.raw || (p.host + ":" + p.port));

    const q = (filters.search || "").toLowerCase();
    const rows = (state.rows || []).filter(row => {
      const a = row.account, rt = row.runtime || {};
      if (filters.server && a.server !== filters.server) return false;
      if (filters.role && (a.dhvt_role || "fighter") !== filters.role) return false;
      if (filters.status === "running" && !rt.running) return false;
      if (filters.status === "sleeping" && !rt.sleeping) return false;
      if (filters.status === "ring" && !rt.in_ring) return false;
      if (filters.status === "done" && !a.dhvt_done) return false;
      if (q) {
        const hay = ((a.username || "") + " " + (a.char_name || "") + " " + (rt.char_name || "") + " " + (a.tag || "")).toLowerCase();
        if (!hay.includes(q)) return false;
      }
      return true;
    });

    if (!rows.length) {
      tbody.innerHTML = `<tr><td colspan="8" class="empty">Chưa có tài khoản nào — bấm <b>+ Thêm Acc</b> hoặc <b>Nhập Hàng Loạt</b>.</td></tr>`;
      return;
    }

    tbody.innerHTML = rows.map(row => {
      const a = row.account, rt = row.runtime || {};
      const chk = selectedIds.has(a.id) ? "checked" : "";
      const ids = aliasByID[a.id] || { alias: "Acc ***", charAlias: "NV ***" };
      const dispUser = API.maskUser(a.username, priv, ids.alias);
      const rawChar = rt.char_name || a.char_name || "";
      const dispChar = rawChar ? API.maskChar(rawChar, priv, ids.charAlias) : "—";
      const role = a.dhvt_role === "feeder" ? "feeder" : "fighter";
      const rolePill = role === "feeder"
        ? `<button class="pill pill-warn btn-toggle-role" data-id="${a.id}" data-next="fighter" title="Bấm để đổi sang Acc Đánh" style="cursor:pointer;border:none">🛡️ Kẹp</button>`
        : `<button class="pill pill-cyan btn-toggle-role" data-id="${a.id}" data-next="feeder" title="Bấm để đổi sang Acc Kẹp" style="cursor:pointer;border:none">⚔️ Đánh</button>`;

      const power = rt.power || a.power || 0;
      const tid = rt.task_id || a.task_id || 0;
      const tidx = rt.task_index || a.task_index || 0;
      const tcnt = rt.task_count || a.task_count || 0;
      const taskTxt = tid > 0 ? `NV ${tid}.${tidx}${tcnt > 0 ? " (" + tcnt + ")" : ""}` : "—";

      const statePill = rt.running
        ? `<span class="pill ${rt.in_ring ? "pill-ok" : "pill-cyan"}">${rt.headless ? "ẨN" : "HIỆN"} · ${esc(rt.fsm_state || "Run")}</span>`
        : (rt.sleeping
          ? `<span class="pill pill-sleep">💤 HẸN GIỜ (OFF)</span>`
          : (a.dhvt_done ? `<span class="pill pill-ok">XONG ĐHVT</span>` : `<span class="pill pill-muted">Chờ chạy</span>`));

      const mapTxt = rt.running
        ? `Map ${rt.map_id}${rt.map_name ? " · " + esc(rt.map_name) : ""} K${rt.zone_id}`
        : (rt.sleeping ? `Ngủ tiết kiệm time on · ${rt.headless ? "Ẩn Rust" : "Hiện C#"}` : "Ngoại tuyến");
      const statusNote = API.scrubSensitive(rt.status_text || a.last_status_note || "", priv, sensitivePairs);
      const statusLineHtml = rt.sleeping && rt.next_wake_at > 0
        ? `<div class="cell-sub ellipsis wake-cd" data-wake-at="${rt.next_wake_at}" data-wake-slot="${esc(rt.next_wake_slot || "")}" title="${esc(statusNote)}">${esc(formatWakeLine(rt.next_wake_at, rt.next_wake_slot, statusNote))}</div>`
        : `<div class="cell-sub ellipsis" title="${esc(statusNote)}">${esc(statusNote)}</div>`;

      const wins = Math.max(a.total_wins || 0, rt.wins || 0);
      const losses = Math.max(a.total_losses || 0, rt.losses || 0);
      const rounds = Math.max(a.total_rounds || 0, rt.round || 0);
      const regBadge = (rt.registered_slot || a.registered_slot) ? `<span class="pill pill-ok">Đã ghi danh</span>` : "";
      const champBadge = rt.champion_today ? `<span class="pill pill-warn">👑 Vô địch</span>` : "";

      const rawProxy = rt.active_proxy || (a.custom_proxy ? a.custom_proxy : (pxMap[a.proxy_id] || a.proxy_id || "auto"));
      const pxTxt = formatProxyDisplay(rawProxy, priv);
      const ramTxt = rt.running ? (rt.headless ? "~1 MB (Rust)" : `${rt.ram_mb || 0} MB`) : (rt.sleeping ? "0 MB (OFF)" : "—");

      const actionBtn = rt.running
        ? `<button class="btn btn-xs btn-danger" data-act="stop" data-id="${a.id}">Dừng</button>`
        : (rt.sleeping
          ? `<button class="btn btn-xs btn-cyan" data-act="force-start" data-id="${a.id}" data-hl="${rt.headless ? "1" : "0"}" title="Mở acc ngay không chờ tới giờ hẹn">Bật ngay</button>
             <button class="btn btn-xs btn-danger-soft" data-act="stop" data-id="${a.id}" title="Hủy hẹn giờ acc này">Hủy</button>`
          : `<button class="btn btn-xs btn-primary" data-act="start-hidden" data-id="${a.id}">Ẩn</button>
             <button class="btn btn-xs btn-cyan" data-act="start-visible" data-id="${a.id}">Hiện</button>`);

      return `<tr>
        <td><input type="checkbox" class="acc-chk" data-id="${a.id}" ${chk} /></td>
        <td>
          <div class="cell-main">${esc(dispUser)}</div>
          <div class="cell-sub">${esc(dispChar)}${a.tag ? " · " + esc(a.tag) : ""}</div>
        </td>
        <td>
          <div class="cell-main">${esc(svMap[a.server] || a.server)}</div>
          <div style="margin-top:3px">${rolePill}</div>
        </td>
        <td>
          <div class="cell-main">SM ${esc(fmtPower(power))}</div>
          <div class="cell-sub">${esc(taskTxt)}</div>
        </td>
        <td>
          <div>${statePill}</div>
          <div class="cell-sub">${mapTxt}</div>
          ${statusLineHtml}
        </td>
        <td>
          <div class="cell-main"><span class="c-green">${wins}W</span> · <span class="c-red">${losses}L</span> · Vòng ${rounds}</div>
          <div class="row-gap" style="margin-top:3px">${regBadge}${champBadge}</div>
        </td>
        <td>
          <div class="cell-main">${esc(pxTxt)}</div>
          <div class="cell-sub">RAM: ${ramTxt}</div>
        </td>
        <td>
          <div class="row-gap">
            ${actionBtn}
            <button class="btn btn-xs btn-ghost" data-act="edit" data-id="${a.id}">Sửa</button>
            <button class="btn btn-xs btn-ghost" data-act="reset" data-id="${a.id}" title="Reset tiến độ ĐHVT">↺</button>
          </div>
        </td>
      </tr>`;
    }).join("");
  }

  function history(state, statusFilter) {
    const tbody = document.getElementById("histTableBody");
    const priv = !!(state.settings && state.settings.privacy_mode);
    const { aliasByID, sensitivePairs } = buildPrivacyContext(state);
    const list = (state.history || []).filter(h => !statusFilter || h.kind === statusFilter);
    if (!list.length) {
      tbody.innerHTML = `<tr><td colspan="6" class="empty">Chưa có lịch sử thi đấu ĐHVT.</td></tr>`;
      return;
    }
    const kindLabels = {
      registered: ["pill-ok", "Ghi danh"],
      register_failed: ["pill-err", "Lỗi ĐK"],
      ring_enter: ["pill-cyan", "Lên đài"],
      round_win: ["pill-ok", "Thắng"],
      round_loss: ["pill-warn", "Thua"],
      champion: ["pill-warn", "Vô địch"],
      task20_done: ["pill-ok", "Xong NV20"],
      slot_closed: ["pill-muted", "Hết khung"],
      lost_stop: ["pill-muted", "Dừng thua"]
    };
    tbody.innerHTML = list.map(h => {
      const [cls, lbl] = kindLabels[h.kind] || ["pill-muted", h.kind || "—"];
      const ids = aliasByID[h.account_id] || { alias: "Acc ***" };
      const u = API.maskUser(h.username, priv, ids.alias);
      const msg = API.scrubSensitive(h.message || "", priv, sensitivePairs);
      return `<tr>
        <td>${API.formatTime(h.timestamp)}</td>
        <td>${esc(h.server)}</td>
        <td>${esc(u)}</td>
        <td>${esc(h.tournament_name || "—")}</td>
        <td><span class="pill ${cls}">${esc(lbl)}</span></td>
        <td class="cell-sub">${esc(msg)}</td>
      </tr>`;
    }).join("");
  }

  function logs(state) {
    const box = document.getElementById("logList");
    const priv = !!(state.settings && state.settings.privacy_mode);
    const { aliasByID, sensitivePairs } = buildPrivacyContext(state);
    const list = state.logs || [];
    if (!list.length) {
      box.innerHTML = `<div class="empty">Chưa có nhật ký.</div>`;
      return;
    }
    box.innerHTML = list.map(l => {
      const ids = aliasByID[l.account_id] || { alias: "Acc ***" };
      const u = l.username ? `[${esc(API.maskUser(l.username, priv, ids.alias))}] ` : "";
      const msg = API.scrubSensitive(l.message || "", priv, sensitivePairs);
      return `<div class="log-line lvl-${esc(l.level)}"><span class="log-t">${esc(l.time)}</span> ${u}${esc(msg)}</div>`;
    }).join("");
  }

  function maskProxyUser(u, priv) {
    const s = String(u || "").trim();
    if (!s) return "—";
    if (priv) return "••••••";
    return s.length > 26 ? s.slice(0, 12) + "…" + s.slice(-10) : s;
  }

  function proxiesAndServers(state) {
    const pBody = document.getElementById("proxyTableBody");
    const pStats = document.getElementById("proxyStats");
    const priv = !!(state.settings && state.settings.privacy_mode);
    const pxs = state.proxies || [];
    if (pStats) {
      const liveCnt = pxs.filter(p => p.status === "live").length;
      const dieCnt = pxs.filter(p => p.status === "die").length;
      pStats.innerHTML = `<b>Tổng: ${pxs.length}</b> <span class="c-green">● Live: ${liveCnt}</span> <span class="c-red">✕ Die: ${dieCnt}</span>`;
    }
    pBody.innerHTML = pxs.length ? pxs.map((p, i) => {
      const statusBadge = p.status === "live"
        ? `<span class="pill pill-ok">● LIVE</span>`
        : (p.status === "die" ? `<span class="pill pill-err">✕ DIE</span>` : `<span class="pill pill-muted">Chưa check</span>`);
      const hp = priv ? "•••.•••.•••:•••" : `${p.host || ""}:${p.port || ""}`;
      const pingCls = p.ping_ms > 0 && p.ping_ms < 250 ? "c-green" : "c-amber";
      return `<tr>
        <td class="cell-sub">${i + 1}</td>
        <td><span class="pill ${p.type === "socks5" ? "pill-cyan" : "pill-muted"}">${esc((p.type || "http").toUpperCase())}</span></td>
        <td class="cell-main">${esc(hp)}</td>
        <td class="cell-sub" title="${priv ? "" : esc(p.username || "")}">${esc(maskProxyUser(p.username, priv))}</td>
        <td>${statusBadge}</td>
        <td class="${pingCls}">${p.ping_ms > 0 ? p.ping_ms + " ms" : "—"}</td>
        <td><button class="btn btn-xs btn-danger-soft" data-del-proxy="${p.id}">✕</button></td>
      </tr>`;
    }).join("") : `<tr><td colspan="7" class="empty">Chưa có proxy (đang dùng Mạng gốc tối đa 4 tab).</td></tr>`;

    const sBody = document.getElementById("serverTableBody");
    const svs = state.servers || [];
    sBody.innerHTML = svs.map(sv => `<tr>
      <td><code>${esc(sv.id)}</code></td>
      <td>${esc(sv.name)}</td>
      <td class="cell-sub">${esc(sv.host)}:${sv.port}</td>
    </tr>`).join("");

    const opts = svs.map(sv => `<option value="${esc(sv.id)}">${esc(sv.name)} (${esc(sv.id)})</option>`).join("");
    for (const id of ["filterServer", "mAccServer", "mImportServer"]) {
      const el = document.getElementById(id);
      if (!el) continue;
      const cur = el.value;
      el.innerHTML = (id === "filterServer" ? `<option value="">Tất cả Server</option>` : "") + opts;
      if (cur) el.value = cur;
      else if (id === "mImportServer" && svs.some(x => x.id === "super3")) el.value = "super3";
    }

    const pOpts = `<option value="auto">Tự động (Ưu tiên Proxy LIVE, 5 acc/IP)</option><option value="home">Mạng gốc (tối đa 4 tab)</option>` +
      pxs.map(p => `<option value="${esc(p.id)}">${esc(p.type.toUpperCase())} · ${esc(formatProxyDisplay(p.raw, priv))} (${esc(p.status)})</option>`).join("");
    for (const id of ["mAccProxy", "mImportProxy"]) {
      const el = document.getElementById(id);
      if (!el) continue;
      const cur = el.value;
      el.innerHTML = pOpts;
      if (cur) el.value = cur;
    }
  }

  function syncTourChipStyles() {
    document.querySelectorAll(".tour-chk").forEach(cb => {
      const chip = cb.closest(".tour-chip");
      if (chip) chip.classList.toggle("is-on", !!cb.checked);
    });
  }

  function syncScheduleBarStyle() {
    const cb = document.getElementById("qAutoSchedule");
    const wb = document.getElementById("qWakeBefore");
    const bar = cb ? cb.closest(".sched-mode-bar") : null;
    const on = !cb || !!cb.checked;
    if (bar) bar.classList.toggle("is-off", !on);
    if (wb) wb.disabled = !on;
  }

  function settingsForm(s) {
    if (!s) return;
    const rawTours = (Array.isArray(s.tournament_types) && s.tournament_types.length > 0)
      ? s.tournament_types
      : [s.tournament_type != null ? s.tournament_type : 4];
    const tourSet = new Set(rawTours.map(Number));
    document.querySelectorAll(".tour-chk").forEach(cb => { cb.checked = tourSet.has(Number(cb.value)); });
    syncTourChipStyles();
    const elAutoSched = document.getElementById("qAutoSchedule");
    if (elAutoSched) elAutoSched.checked = s.auto_schedule_enabled !== false;
    const elWake = document.getElementById("qWakeBefore");
    if (elWake) elWake.value = s.wake_before_min != null ? s.wake_before_min : 2;
    syncScheduleBarStyle();
    document.getElementById("qAfterLoss").value = s.after_loss_mode || "next_slot";
    document.getElementById("qStopTask20").checked = s.stop_on_task20_done !== false;
    document.getElementById("qGoMap52Early").checked = s.go_map52_early !== false;
    document.getElementById("qAutoEatBean").checked = s.auto_eat_bean !== false;
    const skSet = new Set((s.support_skills || []).map(Number));
    document.querySelectorAll(".sk-chk").forEach(cb => { cb.checked = skSet.has(Number(cb.value)); });

    document.getElementById("setMaxTabs").value = s.max_tabs || 20;
    document.getElementById("setMaxAccPerProxy").value = s.max_acc_per_proxy || 5;
    document.getElementById("maxAccPerProxy").value = s.max_acc_per_proxy || 5;
    document.getElementById("setStaggerMs").value = s.stagger_ms || 1000;
    document.getElementById("setCheckLag").value = s.check_lag_sec || 45;
    document.getElementById("setGameSpeed").value = s.game_speed || 1.5;
    document.getElementById("setCharSpeed").value = s.char_speed || 8;
    document.getElementById("setEcoMode").value = s.eco_mode || "maponly";
    document.getElementById("setFps").value = s.fps_limit || 20;
    document.getElementById("setWinW").value = s.window_width || 380;
    document.getElementById("setWinH").value = s.window_height || 240;
    document.getElementById("setWinStartH").value = s.window_start_h != null ? s.window_start_h : 0;
    document.getElementById("setWinStartM").value = s.window_start_m != null ? s.window_start_m : 0;
    document.getElementById("setWinEndH").value = s.window_end_h != null ? s.window_end_h : 23;
    document.getElementById("setWinEndM").value = s.window_end_m != null ? s.window_end_m : 59;
    document.getElementById("setTimeWindow").checked = !!s.time_window_enabled;
    document.getElementById("setAutoStop").checked = s.auto_stop_when_done !== false;
    document.getElementById("setAutoArrange").checked = !!s.auto_arrange_windows;
    document.getElementById("setBlackScreen").checked = !!s.black_screen;
    document.getElementById("setHeadlessDefault").checked = !!s.headless;
    document.getElementById("setAutoRotateProxy").checked = s.auto_rotate_proxy !== false;
    document.getElementById("setCaptchaAuto").checked = s.captcha_auto_solve !== false;
    document.getElementById("setCaptchaKey").value = s.captcha_api_key || "";
    document.getElementById("setCaptchaUrl").value = s.captcha_url || "";
    document.getElementById("setTgEnabled").checked = !!s.telegram_enabled;
    document.getElementById("setTgToken").value = s.telegram_token || "";
    document.getElementById("setTgChat").value = s.telegram_chat_id || "";
  }

  return { summary, scheduleBanner, updateWakeCountdowns, accounts, history, logs, proxiesAndServers, settingsForm, syncTourChipStyles, syncScheduleBarStyle };
})();
