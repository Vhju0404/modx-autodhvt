(function () {
  let state = { summary: {}, rows: [], settings: {}, servers: [], proxies: [], history: [], logs: [] };
  const selectedIds = new Set();
  const filters = { server: "", role: "", status: "", search: "", histStatus: "" };
  let settingsLoaded = false;
  let lastScheduleSyncMs = 0;

  function renderAll() {
    Render.summary(state);
    Render.accounts(state, selectedIds, filters);
    Render.history(state, filters.histStatus);
    Render.logs(state);
    Render.proxiesAndServers(state);
    if (!settingsLoaded && state.settings) {
      Render.settingsForm(state.settings);
      settingsLoaded = true;
    }
  }

  function applyState(next) {
    state = next;
    lastScheduleSyncMs = Date.now();
    renderAll();
  }

  // Đếm ngược đồng hồ lên đài & đồng hồ hẹn giờ từng acc mượt từng giây giữa các nhịp SSE
  setInterval(() => {
    const sched = state.summary && state.summary.schedule;
    if (sched && lastScheduleSyncMs) {
      const elapsed = Math.floor((Date.now() - lastScheduleSyncMs) / 1000);
      if (elapsed > 0 && sched.countdown_sec > 0) {
        Render.scheduleBanner({ ...sched, countdown_sec: Math.max(0, sched.countdown_sec - elapsed) }, state.settings);
      }
    }
    Render.updateWakeCountdowns();
  }, 1000);

  async function refresh() {
    try {
      const data = await API.get("/api/bootstrap");
      applyState(data);
    } catch (e) {
      API.toast("Lỗi tải dữ liệu: " + e.message, true);
    }
  }

  function connectSSE() {
    const es = new EventSource("/api/events");
    es.addEventListener("state", (ev) => {
      try { applyState(JSON.parse(ev.data)); } catch (_) {}
    });
    es.onerror = () => {
      es.close();
      setTimeout(connectSSE, 2500);
    };
  }

  function collectSettingsFromUI() {
    const skills = [];
    document.querySelectorAll(".sk-chk:checked").forEach(cb => skills.push(parseInt(cb.value, 10)));
    const tours = [];
    document.querySelectorAll(".tour-chk:checked").forEach(cb => {
      const v = parseInt(cb.value, 10);
      if (Number.isFinite(v) && v >= 0 && v <= 4) tours.push(v);
    });
    tours.sort((a, b) => a - b);
    const rawWake = parseInt(document.getElementById("qWakeBefore").value, 10);
    const wakeBefore = Number.isFinite(rawWake) ? Math.max(0, Math.min(15, rawWake)) : 2;
    return {
      ...state.settings,
      tournament_type: tours.length ? tours[0] : 4,
      tournament_types: tours,
      auto_schedule_enabled: document.getElementById("qAutoSchedule").checked,
      wake_before_min: wakeBefore,
      after_loss_mode: document.getElementById("qAfterLoss").value || "next_slot",
      stop_on_task20_done: document.getElementById("qStopTask20").checked,
      go_map52_early: document.getElementById("qGoMap52Early").checked,
      auto_eat_bean: document.getElementById("qAutoEatBean").checked,
      support_skills: skills,
      max_tabs: parseInt(document.getElementById("setMaxTabs").value, 10) || 20,
      max_acc_per_proxy: parseInt(document.getElementById("setMaxAccPerProxy").value, 10) || 5,
      stagger_ms: parseInt(document.getElementById("setStaggerMs").value, 10) || 1000,
      check_lag_sec: parseInt(document.getElementById("setCheckLag").value, 10) || 45,
      game_speed: parseFloat(document.getElementById("setGameSpeed").value) || 1.5,
      char_speed: parseInt(document.getElementById("setCharSpeed").value, 10) || 8,
      eco_mode: document.getElementById("setEcoMode").value || "maponly",
      fps_limit: parseInt(document.getElementById("setFps").value, 10) || 20,
      window_width: parseInt(document.getElementById("setWinW").value, 10) || 380,
      window_height: parseInt(document.getElementById("setWinH").value, 10) || 240,
      window_start_h: Number.isFinite(parseInt(document.getElementById("setWinStartH").value, 10)) ? parseInt(document.getElementById("setWinStartH").value, 10) : 0,
      window_start_m: Number.isFinite(parseInt(document.getElementById("setWinStartM").value, 10)) ? parseInt(document.getElementById("setWinStartM").value, 10) : 0,
      window_end_h: Number.isFinite(parseInt(document.getElementById("setWinEndH").value, 10)) ? parseInt(document.getElementById("setWinEndH").value, 10) : 23,
      window_end_m: Number.isFinite(parseInt(document.getElementById("setWinEndM").value, 10)) ? parseInt(document.getElementById("setWinEndM").value, 10) : 59,
      time_window_enabled: document.getElementById("setTimeWindow").checked,
      auto_stop_when_done: document.getElementById("setAutoStop").checked,
      auto_arrange_windows: document.getElementById("setAutoArrange").checked,
      black_screen: document.getElementById("setBlackScreen").checked,
      headless: document.getElementById("setHeadlessDefault").checked,
      auto_rotate_proxy: document.getElementById("setAutoRotateProxy").checked,
      captcha_auto_solve: document.getElementById("setCaptchaAuto").checked,
      captcha_api_key: document.getElementById("setCaptchaKey").value.trim(),
      captcha_url: document.getElementById("setCaptchaUrl").value.trim(),
      telegram_enabled: document.getElementById("setTgEnabled").checked,
      telegram_token: document.getElementById("setTgToken").value.trim(),
      telegram_chat_id: document.getElementById("setTgChat").value.trim()
    };
  }

  async function saveSettings(toastMsg) {
    try {
      const cfg = collectSettingsFromUI();
      if (!cfg.tournament_types || cfg.tournament_types.length === 0) {
        API.toast("Vui lòng tích chọn ít nhất 1 giải ĐHVT!", true);
        return;
      }
      const res = await API.post("/api/settings/save", cfg);
      state.settings = res.settings;
      settingsLoaded = false;
      await refresh();
      API.toast(toastMsg || "Đã lưu & đồng bộ cấu hình ĐHVT");
    } catch (e) { API.toast(e.message, true); }
  }

  // Tabs
  document.querySelectorAll(".tab-btn").forEach(btn => {
    btn.addEventListener("click", () => {
      document.querySelectorAll(".tab-btn").forEach(b => b.classList.remove("active"));
      document.querySelectorAll(".tab-pane").forEach(p => p.classList.remove("active"));
      btn.classList.add("active");
      document.getElementById("tab-" + btn.dataset.tab).classList.add("active");
    });
  });

  // Topbar actions (Luồng + Size áp dụng nóng 1-1 reg-up-vao-pt)
  async function applyTopbarMaxTabs() {
    const el = document.getElementById("topbarMaxTabs");
    if (!el) return;
    let v = parseInt(el.value, 10);
    if (!Number.isFinite(v) || v < 1) v = 1;
    if (v > 2000) v = 2000;
    el.value = v;
    try {
      const r = await API.post("/api/settings/max_tabs", { max_tabs: v });
      if (r.settings) state.settings = r.settings;
      const setEl = document.getElementById("setMaxTabs");
      if (setEl) setEl.value = r.max_tabs || v;
      renderAll();
      API.toast(`Đã đặt số luồng tối đa: ${r.max_tabs || v} tab`);
    } catch (e) { API.toast(e.message, true); }
  }
  const tbMaxEl = document.getElementById("topbarMaxTabs");
  if (tbMaxEl) {
    tbMaxEl.onchange = applyTopbarMaxTabs;
    tbMaxEl.onkeydown = (e) => { if (e.key === "Enter") { e.preventDefault(); tbMaxEl.blur(); } };
  }
  const tbSizeEl = document.getElementById("topbarWinSize");
  if (tbSizeEl) {
    tbSizeEl.onchange = async () => {
      const parts = String(tbSizeEl.value || "").split("x");
      const w = parseInt(parts[0], 10) || 380;
      const h = parseInt(parts[1], 10) || 240;
      try {
        const r = await API.post("/api/settings/window_size", { width: w, height: h });
        if (r.settings) state.settings = r.settings;
        const wEl = document.getElementById("setWinW");
        const hEl = document.getElementById("setWinH");
        if (wEl) wEl.value = r.width || w;
        if (hEl) hEl.value = r.height || h;
        renderAll();
        API.toast(`Đã đổi size ${r.width || w}×${r.height || h} (cập nhật ${r.resized || 0} cửa sổ)`);
      } catch (e) { API.toast(e.message, true); }
    };
  }

  document.getElementById("btnBatchHidden").onclick = async () => {
    try { await API.post("/api/batch/start", { headless: true }); API.toast("Đã chạy ĐHVT chế độ Ẩn (Rust)"); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnBatchVisible").onclick = async () => {
    try { await API.post("/api/batch/start", { headless: false }); API.toast("Đã chạy ĐHVT chế độ Hiện (C#)"); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnBatchStop").onclick = async () => {
    await API.post("/api/batch/stop"); API.toast("Đã tắt xoay vòng Batch");
  };
  document.getElementById("btnStopAll").onclick = async () => {
    await API.post("/api/stop_all"); API.toast("Đã dừng toàn bộ tab");
  };
  document.getElementById("btnArrange").onclick = async () => {
    const r = await API.post("/api/windows/arrange"); API.toast(`Đã xếp ${r.arranged || 0} cửa sổ game`);
  };
  document.getElementById("btnPrivacy").onclick = async () => {
    const next = { ...state.settings, privacy_mode: !(state.settings && state.settings.privacy_mode) };
    const r = await API.post("/api/settings/save", next);
    state.settings = r.settings;
    renderAll();
  };

  document.getElementById("btnSaveDhvtQuick").onclick = () => saveSettings("Đã lưu & đồng bộ giải ĐHVT xuống mọi tab");
  document.getElementById("btnSaveSettings").onclick = () => saveSettings("Đã lưu toàn bộ cài đặt");
  const elAutoSched = document.getElementById("qAutoSchedule");
  if (elAutoSched) {
    elAutoSched.addEventListener("change", () => {
      Render.syncScheduleBarStyle();
      saveSettings(elAutoSched.checked ? "Đã BẬT hẹn giờ ON/OFF theo khung" : "Đã TẮT hẹn giờ (chế độ treo 24/7)");
    });
  }
  const elWakeBefore = document.getElementById("qWakeBefore");
  if (elWakeBefore) {
    elWakeBefore.addEventListener("change", () => saveSettings("Đã cập nhật phút bật sớm trước giờ ĐK"));
  }
  document.querySelectorAll(".tour-chk").forEach(cb => {
    cb.addEventListener("change", () => Render.syncTourChipStyles());
  });
  const btnAllTours = document.getElementById("btnSelectAllTours");
  if (btnAllTours) {
    btnAllTours.onclick = () => {
      document.querySelectorAll(".tour-chk").forEach(cb => { cb.checked = true; });
      Render.syncTourChipStyles();
      saveSettings("Đã chọn & đồng bộ tất cả 5 giải ĐHVT");
    };
  }
  const btnOnlyNH = document.getElementById("btnSelectOnlyNH");
  if (btnOnlyNH) {
    btnOnlyNH.onclick = () => {
      document.querySelectorAll(".tour-chk").forEach(cb => { cb.checked = cb.value === "4"; });
      Render.syncTourChipStyles();
      saveSettings("Đã đặt chỉ đăng ký giải Ngoại hạng");
    };
  }

  // Selection & Filters
  document.getElementById("chkAll").onchange = (e) => {
    selectedIds.clear();
    if (e.target.checked) (state.rows || []).forEach(r => selectedIds.add(r.account.id));
    Render.accounts(state, selectedIds, filters);
  };
  document.getElementById("filterServer").onchange = (e) => { filters.server = e.target.value; Render.accounts(state, selectedIds, filters); };
  document.getElementById("filterRole").onchange = (e) => { filters.role = e.target.value; Render.accounts(state, selectedIds, filters); };
  document.getElementById("filterStatus").onchange = (e) => { filters.status = e.target.value; Render.accounts(state, selectedIds, filters); };
  document.getElementById("filterSearch").oninput = (e) => { filters.search = e.target.value; Render.accounts(state, selectedIds, filters); };
  document.getElementById("histStatusFilter").onchange = (e) => { filters.histStatus = e.target.value; Render.history(state, filters.histStatus); };

  function getSelected() {
    const ids = Array.from(selectedIds);
    if (!ids.length) API.toast("Chưa tick chọn tài khoản nào", true);
    return ids;
  }

  document.getElementById("btnSetFighter").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    try { await API.post("/api/accounts/set_role", { ids, role: "fighter" }); API.toast(`Đã đặt ${ids.length} acc làm ⚔️ Acc Đánh`); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnSetFeeder").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    try { await API.post("/api/accounts/set_role", { ids, role: "feeder" }); API.toast(`Đã đặt ${ids.length} acc làm 🛡️ Acc Kẹp`); }
    catch (e) { API.toast(e.message, true); }
  };
  function toastStartResult(r, modeLabel) {
    const st = r.started || 0;
    const sl = r.sleeping || 0;
    if (sl > 0 && st === 0) {
      API.toast(`Đã hẹn giờ ${sl} acc (OFF) — bật lại: ${r.next_wake_label || "đúng khung kế tiếp"}`);
    } else if (sl > 0 && st > 0) {
      API.toast(`Đã mở ${st} acc (${modeLabel}) · hẹn giờ ${sl} acc`);
    } else {
      API.toast(`Đã mở ${st} acc (${modeLabel})`);
    }
  }

  document.getElementById("btnStartSelHidden").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    try { const r = await API.post("/api/accounts/start", { ids, headless: true }); toastStartResult(r, "Ẩn Rust"); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnStartSelVisible").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    try { const r = await API.post("/api/accounts/start", { ids, headless: false }); toastStartResult(r, "Hiện C#"); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnStopSel").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    await API.post("/api/accounts/stop", { ids }); API.toast(`Đã dừng ${ids.length} acc`);
  };
  document.getElementById("btnResetSel").onclick = async () => {
    const ids = Array.from(selectedIds);
    const all = ids.length === 0;
    if (all && !confirm("Reset tiến độ ĐHVT của TOÀN BỘ tài khoản?")) return;
    const r = await API.post("/api/accounts/reset_progress", { ids, all });
    API.toast(`Đã reset tiến độ cho ${r.reset} acc`);
  };
  document.getElementById("btnDeleteSel").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    if (!confirm(`Xóa ${ids.length} tài khoản đã chọn?`)) return;
    await API.post("/api/accounts/delete", { ids });
    ids.forEach(id => selectedIds.delete(id));
    API.toast(`Đã xóa ${ids.length} tài khoản`);
  };

  // Table delegated events
  document.getElementById("accTableBody").addEventListener("change", (e) => {
    if (e.target.classList.contains("acc-chk")) {
      const id = e.target.dataset.id;
      if (e.target.checked) selectedIds.add(id); else selectedIds.delete(id);
    }
  });
  document.getElementById("accTableBody").addEventListener("click", async (e) => {
    const roleBtn = e.target.closest(".btn-toggle-role");
    if (roleBtn) {
      try {
        await API.post("/api/accounts/set_role", { ids: [roleBtn.dataset.id], role: roleBtn.dataset.next });
        API.toast(roleBtn.dataset.next === "feeder" ? "Đã đổi sang 🛡️ Acc Kẹp" : "Đã đổi sang ⚔️ Acc Đánh");
      } catch (err) { API.toast(err.message, true); }
      return;
    }
    const btn = e.target.closest("button[data-act]");
    if (!btn) return;
    const act = btn.dataset.act, id = btn.dataset.id;
    try {
      if (act === "start-hidden") { const r = await API.post("/api/accounts/start", { ids: [id], headless: true }); toastStartResult(r, "Ẩn Rust"); }
      else if (act === "start-visible") { const r = await API.post("/api/accounts/start", { ids: [id], headless: false }); toastStartResult(r, "Hiện C#"); }
      else if (act === "force-start") { await API.post("/api/accounts/start", { ids: [id], headless: btn.dataset.hl === "1", force_now: true }); API.toast("Đã bật ngay tài khoản (bỏ qua giờ hẹn ngủ)"); }
      else if (act === "stop") { await API.post("/api/accounts/stop", { ids: [id] }); }
      else if (act === "reset") { await API.post("/api/accounts/reset_progress", { ids: [id] }); API.toast("Đã reset tiến độ acc"); }
      else if (act === "edit") { const found = (state.rows || []).find(r => r.account.id === id); openAccModal(found ? found.account : null); }
    } catch (err) { API.toast(err.message, true); }
  });

  // Account Modal
  function openAccModal(acc) {
    document.getElementById("modalAccTitle").textContent = acc ? "Sửa Tài Khoản" : "Thêm Tài Khoản";
    document.getElementById("mAccId").value = acc ? acc.id : "";
    document.getElementById("mAccUser").value = acc ? acc.username : "";
    document.getElementById("mAccPass").value = "";
    document.getElementById("mAccServer").value = acc ? acc.server : "super3";
    document.getElementById("mAccRole").value = acc ? (acc.dhvt_role || "fighter") : "fighter";
    document.getElementById("mAccProxy").value = acc ? (acc.proxy_id || "auto") : "auto";
    document.getElementById("mAccCustomProxy").value = acc ? (acc.custom_proxy || "") : "";
    document.getElementById("mAccTag").value = acc ? (acc.tag || "") : "";
    document.getElementById("mAccEnabled").checked = acc ? !!acc.enabled : true;
    document.getElementById("modalAcc").classList.remove("hidden");
  }
  document.getElementById("btnAddAcc").onclick = () => openAccModal(null);
  document.getElementById("btnCloseAccModal").onclick = () => document.getElementById("modalAcc").classList.add("hidden");
  document.getElementById("btnSaveAccModal").onclick = async () => {
    try {
      await API.post("/api/accounts/upsert", {
        id: document.getElementById("mAccId").value,
        username: document.getElementById("mAccUser").value.trim(),
        password: document.getElementById("mAccPass").value,
        server: document.getElementById("mAccServer").value,
        dhvt_role: document.getElementById("mAccRole").value,
        proxy_id: document.getElementById("mAccProxy").value,
        custom_proxy: document.getElementById("mAccCustomProxy").value.trim(),
        tag: document.getElementById("mAccTag").value.trim(),
        enabled: document.getElementById("mAccEnabled").checked
      });
      document.getElementById("modalAcc").classList.add("hidden");
      API.toast("Đã lưu tài khoản");
    } catch (e) { API.toast(e.message, true); }
  };

  // Import Modal
  document.getElementById("btnImportAcc").onclick = () => document.getElementById("modalImport").classList.remove("hidden");
  document.getElementById("btnCloseImportModal").onclick = () => document.getElementById("modalImport").classList.add("hidden");
  document.getElementById("btnDoImport").onclick = async () => {
    try {
      const r = await API.post("/api/accounts/import", {
        raw_text: document.getElementById("mImportText").value,
        default_server: document.getElementById("mImportServer").value,
        default_role: document.getElementById("mImportRole").value,
        default_proxy: document.getElementById("mImportProxy").value
      });
      document.getElementById("mImportText").value = "";
      document.getElementById("modalImport").classList.add("hidden");
      API.toast(`Đã nhập ${r.added} tài khoản`);
    } catch (e) { API.toast(e.message, true); }
  };

  // Proxies & Servers (1-1 với reg-up-vao-pt: tự nhập dòng đang dán trong ô trước khi Check / Chia)
  let checkingProxies = false;
  async function maybeImportPendingProxies() {
    const el = document.getElementById("proxyImportText");
    const raw = (el && el.value ? el.value : "").trim();
    if (!raw) return 0;
    const r = await API.post("/api/proxies/import", {
      raw_text: raw,
      default_type: document.getElementById("proxyDefaultType").value
    });
    el.value = "";
    return r.added || 0;
  }

  async function runProxyCheck(importedCount) {
    if (checkingProxies) return;
    const btn = document.getElementById("btnCheckProxies");
    checkingProxies = true;
    if (btn) { btn.disabled = true; btn.textContent = "⏳ Đang kiểm tra..."; }
    try {
      API.toast(importedCount ? `Đã nhập ${importedCount} proxy — đang kiểm tra LIVE...` : "Đang kiểm tra proxy thật (16 luồng)...");
      const r = await API.post("/api/proxies/check");
      const total = r.total || 0;
      const live = r.live || 0;
      const tgt = r.target ? ` · ${r.target}` : "";
      if (total === 0) {
        API.toast("Chưa có proxy nào để kiểm tra — hãy dán proxy vào ô phía trên", true);
      } else {
        API.toast(`Kiểm tra xong: ${live}/${total} proxy LIVE${tgt}`, live === 0);
      }
      await refresh();
    } catch (e) {
      API.toast(e.message, true);
    } finally {
      checkingProxies = false;
      if (btn) { btn.disabled = false; btn.textContent = "⚡ Check Live (16 luồng)"; }
    }
  }

  document.getElementById("btnImportProxies").onclick = async () => {
    try {
      const added = await maybeImportPendingProxies();
      if (!added) return API.toast("Chưa có dòng proxy mới nào để thêm", true);
      await runProxyCheck(added);
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnCheckProxies").onclick = async () => {
    try {
      const added = await maybeImportPendingProxies();
      await runProxyCheck(added);
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnAssignProxies").onclick = async () => {
    try {
      const added = await maybeImportPendingProxies();
      if (added > 0) await refresh();
      const n = parseInt(document.getElementById("maxAccPerProxy").value, 10) || 5;
      const r = await API.post("/api/proxies/assign", { max_per_proxy: n });
      API.toast(`Đã phân bổ proxy khả dụng cho ${r.updated} acc`);
      await refresh();
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnDelDieProxies").onclick = async () => {
    const ids = (state.proxies || []).filter(p => p.status === "die").map(p => p.id);
    if (!ids.length) return API.toast("Không có proxy DIE");
    await API.post("/api/proxies/delete", { ids });
    API.toast(`Đã xóa ${ids.length} proxy DIE`);
  };
  document.getElementById("proxyTableBody").addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-del-proxy]");
    if (!btn) return;
    await API.post("/api/proxies/delete", { ids: [btn.dataset.delProxy] });
  });
  document.getElementById("btnSaveServer").onclick = async () => {
    try {
      await API.post("/api/servers/upsert", {
        id: document.getElementById("svId").value.trim(),
        name: document.getElementById("svName").value.trim(),
        host: document.getElementById("svHost").value.trim(),
        port: parseInt(document.getElementById("svPort").value, 10) || 14445
      });
      API.toast("Đã lưu máy chủ");
    } catch (e) { API.toast(e.message, true); }
  };

  // History, Logs, Captcha, Telegram
  document.getElementById("btnClearHistory").onclick = async () => {
    if (!confirm("Xóa toàn bộ lịch sử ĐHVT?")) return;
    await API.post("/api/history/clear"); API.toast("Đã xóa lịch sử");
  };
  document.getElementById("btnClearLogs").onclick = async () => {
    await API.post("/api/logs/clear"); API.toast("Đã xóa log");
  };
  document.getElementById("btnCheckCaptcha").onclick = async () => {
    const btn = document.getElementById("btnCheckCaptcha");
    const stEl = document.getElementById("setCaptchaStatus");
    const rawUrl = document.getElementById("setCaptchaUrl").value.trim();
    const rawKey = document.getElementById("setCaptchaKey").value.trim();
    if (btn) btn.disabled = true;
    if (stEl) { stEl.style.color = "var(--amber)"; stEl.textContent = "Đang kiểm tra..."; }
    try {
      const r = await API.post("/api/captcha/check", { url: rawUrl, api_key: rawKey });
      const txt = r.detail ? `${r.message} · ${r.detail}` : (r.message || "Không rõ");
      if (r.alive) {
        if (stEl) { stEl.style.color = "var(--green)"; stEl.textContent = `✓ ${txt}`; }
        API.toast(`Captcha: ${txt}`);
      } else {
        if (stEl) { stEl.style.color = "var(--red)"; stEl.textContent = `✕ ${txt}`; }
        API.toast(`Captcha: ${txt}`, true);
      }
    } catch (e) {
      if (stEl) { stEl.style.color = "var(--red)"; stEl.textContent = `✕ ${e.message}`; }
      API.toast(e.message, true);
    } finally {
      if (btn) btn.disabled = false;
    }
  };
  document.getElementById("btnTestTg").onclick = async () => {
    try {
      await API.post("/api/telegram/test", {
        token: document.getElementById("setTgToken").value.trim(),
        chat_id: document.getElementById("setTgChat").value.trim()
      });
      API.toast("Đã gửi tin nhắn test Telegram!");
    } catch (e) { API.toast(e.message, true); }
  };

  refresh();
  connectSSE();
})();
