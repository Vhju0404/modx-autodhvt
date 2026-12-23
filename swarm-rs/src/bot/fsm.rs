use std::sync::Arc;

use crate::bot::captcha::CaptchaGuard;
use crate::bot::combat::RingCombat;
use crate::bot::profile::DhvtProfile;
pub use crate::bot::rules::{
    is_fatal_captcha_error, should_retry_captcha, CAPTCHA_MAX_STUCK_MS,
};
use crate::bot::rules::{
    active_tournament_for_hour, classify_server_text_for_type, find_dhvt_menu_index,
    in_time_window, is_on_task20_dhvt, is_task20_dhvt_finished, local_wall_clock,
    next_slot_label_for_types, tournament_name, DhvtTextSignal, WallClock, BACK_MIN, MAP_DHVT,
    MAP_RING, NPC_GHI_DANH, REG_END_MIN, WAIT_RING_GIVEUP_MIN,
};

#[path = "fsm_ring.rs"]
mod fsm_ring;
use fsm_ring::find_nearest_npc23;
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::is_system_maintenance_notice;
use crate::world::graph::MapGraph;
use crate::world::shared::{is_offline_map, SharedWorld};
use crate::world::xmap::{teleport_to, Navigator};

#[derive(Debug, Clone)]
pub enum OutboundMsg {
    Event { kind: String, message: String },
    Captcha { request_id: String, png_bytes: Vec<u8>, hint: String },
    DhvtEvent {
        kind: String,
        slot: String,
        tournament_type: u8,
        round: i32,
        wins: i32,
        losses: i32,
        message: String,
    },
    AccountDone {
        reason: String,
        wins: i32,
        losses: i32,
        rounds: i32,
        message: String,
    },
}

pub struct BotFsm {
    pub profile: DhvtProfile,
    pub fsm_state: String,
    pub status_text: String,
    pub paused: bool,
    pub target_reached: bool,
    pub force_reconnect_reason: Option<String>,
    pub outbound: Vec<OutboundMsg>,

    // DHVT state
    pub registered_slot: String,
    pub attempted_slot: String,
    pub lost_slot: String,
    pub champion_day: String,
    pub champion_days: [String; 5],
    pub active_slot_type: usize,
    pub current_round: i32,
    pub wins: i32,
    pub losses: i32,
    pub in_ring: bool,

    started_on_task20: bool,
    task20_checked: bool,
    ring_entered_ms: i64,
    ring_started_at_ms: i64,
    ring_initial_hp: i64,
    ring_started: bool,
    ring_y_aligned: bool,
    slot_entered_ring: String,
    lost_stop_triggered: bool,

    // NPC 23 registration pacing & Anti-MKN keep-alive
    nav: Navigator,
    combat: RingCombat,
    travel_map_id: u16,
    travel_map_since_ms: i64,
    xmap_reset_attempts: u8,
    last_open_npc_ms: i64,
    last_menu_pick_ms: i64,
    last_move_ms: i64,
    last_anti_afk_ms: i64,
    anti_afk_dir: i16,
    last_revive_ms: i64,
    npc_open_attempts: u8,
    menu_steps: u8,
    reg_slot_key: String,
    reg_slot_picks: u8,
    last_npc_msg: String,
    done_emitted: bool,

    // Captcha lock + retry + 35s watchdog
    captcha: CaptchaGuard,
}

impl BotFsm {
    pub fn new(profile: DhvtProfile) -> Self {
        let initial_type = profile.normalized_type();
        Self {
            profile,
            fsm_state: "WaitWorld".into(),
            status_text: "Đang kết nối vào game...".into(),
            paused: false,
            target_reached: false,
            force_reconnect_reason: None,
            outbound: Vec::new(),
            registered_slot: String::new(),
            attempted_slot: String::new(),
            lost_slot: String::new(),
            champion_day: String::new(),
            champion_days: Default::default(),
            active_slot_type: initial_type,
            current_round: 0,
            wins: 0,
            losses: 0,
            in_ring: false,
            started_on_task20: false,
            task20_checked: false,
            ring_entered_ms: 0,
            ring_started_at_ms: 0,
            ring_initial_hp: 0,
            ring_started: false,
            ring_y_aligned: false,
            slot_entered_ring: String::new(),
            lost_stop_triggered: false,
            nav: Navigator::default(),
            combat: RingCombat::default(),
            travel_map_id: u16::MAX,
            travel_map_since_ms: 0,
            xmap_reset_attempts: 0,
            last_open_npc_ms: -10_000,
            last_menu_pick_ms: -10_000,
            last_move_ms: -10_000,
            last_anti_afk_ms: 0,
            anti_afk_dir: 1,
            last_revive_ms: -10_000,
            npc_open_attempts: 0,
            menu_steps: 0,
            reg_slot_key: String::new(),
            reg_slot_picks: 0,
            last_npc_msg: String::new(),
            done_emitted: false,
            captcha: CaptchaGuard::default(),
        }
    }

    pub fn apply_profile(&mut self, profile: DhvtProfile, _now_ms: i64) {
        let prev_types = self.profile.selected_types();
        let next_types = profile.selected_types();
        self.profile = profile;
        if prev_types != next_types {
            let keep_reg = self
                .registered_slot
                .rsplit('#')
                .next()
                .and_then(|s| s.parse::<usize>().ok())
                .map_or(false, |t| next_types.contains(&t));
            if !keep_reg {
                self.registered_slot.clear();
            }
            self.attempted_slot.clear();
            self.reg_slot_key.clear();
            self.reg_slot_picks = 0;
            self.last_npc_msg.clear();
            self.lost_stop_triggered = false;
            if !next_types.contains(&self.active_slot_type) {
                self.active_slot_type = next_types[0];
            }
        }
    }

    pub fn resolve_active_type(&self, hour: u8) -> usize {
        let selected = self.profile.selected_types();
        active_tournament_for_hour(&selected, hour).unwrap_or_else(|| {
            if selected.contains(&self.active_slot_type) {
                self.active_slot_type
            } else {
                selected[0]
            }
        })
    }

    pub fn champion_mask_for_day(&self, day: &str) -> [bool; 5] {
        let mut mask = [false; 5];
        if day.is_empty() {
            return mask;
        }
        for i in 0..5 {
            mask[i] = self.champion_days[i] == day;
        }
        mask
    }

    pub fn is_all_selected_champion(&self, day: &str) -> bool {
        if day.is_empty() {
            return false;
        }
        let selected = self.profile.selected_types();
        selected.iter().all(|&t| self.champion_days[t.min(4)] == day)
    }

    pub fn reset_progress(&mut self) {
        self.registered_slot.clear();
        self.attempted_slot.clear();
        self.reg_slot_key.clear();
        self.reg_slot_picks = 0;
        self.last_npc_msg.clear();
        self.lost_slot.clear();
        self.champion_day.clear();
        self.champion_days = Default::default();
        self.current_round = 0;
        self.wins = 0;
        self.losses = 0;
        self.lost_stop_triggered = false;
        self.target_reached = false;
        self.done_emitted = false;
    }

    pub fn on_captcha_answer(&mut self, ans: &str, now_ms: i64) {
        self.captcha.on_answer(ans, now_ms);
    }

    pub fn on_captcha_error(&mut self, err: &str, now_ms: i64) {
        self.captcha.on_error(err, now_ms);
    }

    pub fn enqueue_captcha_answer(&mut self, ans: &str) {
        self.captcha.enqueue_answer_compat(ans);
    }

    pub fn report_maintenance_if_detected(&mut self, text: &str) {
        if is_system_maintenance_notice(text) {
            self.outbound.push(OutboundMsg::Event {
                kind: "server_maintenance".into(),
                message: text.trim().to_string(),
            });
        }
    }

    pub fn on_map_loaded(&mut self, map_id: u16, _zone_id: i8, now_ms: i64) {
        self.nav.on_map_loaded(map_id, now_ms);
        self.combat.clear_pending_heal();
        self.travel_map_id = map_id;
        self.travel_map_since_ms = now_ms;
        self.xmap_reset_attempts = 0;
        self.last_anti_afk_ms = now_ms;
        let clock = local_wall_clock();
        self.handle_map_transition(map_id, clock, now_ms);
    }

    pub fn handle_map_transition(&mut self, map_id: u16, clock: WallClock, now_ms: i64) {
        let t_type = self.resolve_active_type(clock.hour);
        self.active_slot_type = t_type;
        if map_id == MAP_RING {
            if !self.in_ring {
                self.in_ring = true;
                self.current_round += 1;
                self.ring_entered_ms = now_ms;
                self.ring_started_at_ms = 0;
                self.ring_initial_hp = 0;
                self.ring_started = false;
                self.ring_y_aligned = false;
                self.slot_entered_ring = clock.slot_key(t_type);
                self.combat.reset_round();
                self.nav.cancel();
                self.emit_dhvt_event(
                    "ring_enter",
                    &clock.slot_key(t_type),
                    t_type,
                    &format!("Lên đài Vòng {} ({})", self.current_round, tournament_name(t_type)),
                );
            }
        } else if self.in_ring {
            self.in_ring = false;
            self.ring_started = false;
            self.ring_started_at_ms = 0;
            self.ring_initial_hp = 0;
            self.combat.reset_round();
        }
    }

    pub fn on_server_text(&mut self, raw: &str, st: &SessionState, now_ms: i64) {
        let clock = local_wall_clock();
        self.on_server_text_with_clock(raw, st, clock, now_ms);
    }

    pub fn on_server_text_with_clock(
        &mut self,
        raw: &str,
        st: &SessionState,
        clock: WallClock,
        now_ms: i64,
    ) {
        let on_ring = st.map_id == MAP_RING || self.in_ring;
        let t_type = self.resolve_active_type(clock.hour);
        self.active_slot_type = t_type;
        let sig = classify_server_text_for_type(raw, on_ring, &st.char_name, Some(t_type));
        let slot = clock.slot_key(t_type);
        let short_msg: String = raw.trim().chars().take(120).collect();
        if !short_msg.is_empty() && self.fsm_state == "RegisterNpc23" {
            self.last_npc_msg = short_msg.clone();
        }

        match sig {
            DhvtTextSignal::MatchStarted => {
                self.ring_started = true;
                self.ring_started_at_ms = now_ms;
            }
            DhvtTextSignal::RoundWin => {
                self.wins += 1;
                self.emit_dhvt_event("round_win", &slot, t_type, &format!("Thắng vòng {}: {}", self.current_round, short_msg));
            }
            DhvtTextSignal::RoundLoss => {
                if self.lost_slot != slot {
                    self.lost_slot = slot.clone();
                    self.losses += 1;
                    self.emit_dhvt_event("round_loss", &slot, t_type, &format!("Thua vòng {}: {}", self.current_round, short_msg));
                    if self.profile.stop_on_loss() {
                        self.lost_stop_triggered = true;
                    }
                }
            }
            DhvtTextSignal::RegisteredOk => {
                self.attempted_slot = slot.clone();
                self.registered_slot = slot.clone();
                self.npc_open_attempts = 0;
                self.menu_steps = 0;
                self.reg_slot_picks = 0;
                self.emit_dhvt_event("registered", &slot, t_type, &format!("Đã ghi danh {} ({})", tournament_name(t_type), short_msg));
            }
            DhvtTextSignal::RegisterFailed => {
                self.attempted_slot = slot.clone();
                self.npc_open_attempts = 0;
                self.menu_steps = 0;
                self.reg_slot_picks = 0;
                self.emit_dhvt_event("register_failed", &slot, t_type, &format!("Bỏ khung giờ này: {}", short_msg));
            }
            DhvtTextSignal::ChampionToday => {
                let day = clock.day_key();
                self.champion_days[t_type.min(4)] = day.clone();
                if self.is_all_selected_champion(&day) {
                    self.champion_day = day;
                }
                self.attempted_slot = slot.clone();
                self.emit_dhvt_event("champion", &slot, t_type, &format!("Đã vô địch {} hôm nay: {}", tournament_name(t_type), short_msg));
            }
            DhvtTextSignal::None => {}
        }
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        graph: &MapGraph,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) {
        let clock = local_wall_clock();
        self.tick_with_clock(st, world, graph, clock, now_ms, out_pkts);
    }

    pub fn tick_with_clock(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        graph: &MapGraph,
        clock: WallClock,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) {
        if self.paused {
            self.fsm_state = "Paused".into();
            self.status_text = "Đang tạm dừng".into();
            return;
        }
        if !st.in_world() {
            self.fsm_state = "WaitWorld".into();
            self.status_text = "Đang vào game / tải bản đồ...".into();
            return;
        }

        // Ghi nhận ban đầu acc có đang ở NV 20.1 ĐHVT hay không
        if !self.task20_checked && st.task.task_id > 0 {
            self.task20_checked = true;
            let sub = st.task.current_sub_name();
            self.started_on_task20 = is_on_task20_dhvt(st.task.task_id, st.task.index, sub);
        }

        // 1. Kiểm tra hoàn thành NV 20 ĐHVT
        if self.profile.settings.stop_on_task20_done
            && is_task20_dhvt_finished(self.started_on_task20, st.task.task_id, st.task.index)
        {
            self.finish_done(
                "task20_done",
                &format!("Đã hoàn thành NV 20 ĐHVT (NV {}.{})!", st.task.task_id, st.task.index),
            );
            return;
        }

        // 2. Khóa cứng FSM khi đang có Captcha + 450ms settle + 35s stuck reconnect
        if self.handle_captcha(st, now_ms, out_pkts) {
            return;
        }

        // 2b. Đang bay tàu vũ trụ liên hành tinh (cmd = -105, Trạm tàu 24/25 -> 26):
        // bắt buộc bắn transport_now() khi tới hạn, tránh kẹt vĩnh viễn ở st.transport_pending = true.
        if st.transport_pending {
            if !st.transport_sent && now_ms >= st.transport_ready_at_ms {
                st.transport_sent = true;
                out_pkts.push(tx::transport_now());
            } else if now_ms >= st.transport_expire_at_ms {
                st.transport_pending = false;
            }
            self.fsm_state = "Transport".into();
            self.status_text = "Đang đi tàu vũ trụ tới Đại hội võ thuật...".into();
            return;
        }

        // 3. Đồng bộ chuyển cảnh đài nếu map_id thay đổi trực tiếp trong test/runtime
        if st.map_id == MAP_RING && !self.in_ring {
            self.handle_map_transition(MAP_RING, clock, now_ms);
        } else if st.map_id != MAP_RING && self.in_ring {
            self.handle_map_transition(st.map_id, clock, now_ms);
        }

        // 4. Đang trên đài Map 51 -> ưu tiên tuyệt đối xử lý trận đấu
        if st.map_id == MAP_RING {
            self.tick_on_ring(st, world, clock, now_ms, out_pkts);
            return;
        }

        // 5. Hồi sinh nếu chết ngoài đài
        if st.is_die || st.hp <= 0 {
            self.fsm_state = "Revive".into();
            self.status_text = "Nhân vật chết — đang hồi sinh về nhà...".into();
            if now_ms - self.last_revive_ms >= 2000 {
                self.last_revive_ms = now_ms;
                out_pkts.push(tx::return_town_from_dead());
            }
            return;
        }

        // Tự ăn đậu nếu tụt máu ở Map 52 trước khi lên đài
        if self.profile.settings.auto_eat_bean {
            let _ = self.combat.maybe_eat_bean(st, world, now_ms, out_pkts);
        }
        // Namek tự Trị thương (skill 7) giữ đầy HP/MP khi đứng chờ ở Map 52
        if self.combat.tick_namek_self_heal(st, world, now_ms, 85, out_pkts) {
            self.status_text = format!("Namek tự Trị thương (HP {}% · KI {}%)", st.hp_percent(), st.mp_percent());
            return;
        }

        // 6. Kiểm tra điều kiện dừng sau khi thua
        if self.lost_stop_triggered {
            self.finish_done(
                "lost_stop",
                &format!("Đã thua trên đài ({} thắng · {} thua) — dừng theo cấu hình", self.wins, self.losses),
            );
            return;
        }

        let selected = self.profile.selected_types();
        let today = clock.day_key();
        let champ_mask = self.champion_mask_for_day(&today);

        // 7. Vô địch toàn bộ giải đã chọn hôm nay
        if self.is_all_selected_champion(&today) {
            self.fsm_state = "ChampionDone".into();
            self.status_text = if selected.len() == 1 {
                format!("Đã vô địch {} hôm nay — ngày mai tự đăng ký lại", tournament_name(selected[0]))
            } else {
                "Đã vô địch toàn bộ giải đã chọn hôm nay — ngày mai tự đăng ký lại".into()
            };
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }

        // 8. Giới hạn khung giờ hoạt động
        if !in_time_window(
            clock,
            self.profile.settings.time_window_enabled,
            self.profile.settings.window_start_h,
            self.profile.settings.window_start_m,
            self.profile.settings.window_end_h,
            self.profile.settings.window_end_m,
        ) {
            self.fsm_state = "WaitWindow".into();
            self.status_text = format!(
                "Ngoài khung giờ chạy ({:02}:{:02}–{:02}:{:02})",
                self.profile.settings.window_start_h,
                self.profile.settings.window_start_m,
                self.profile.settings.window_end_h,
                self.profile.settings.window_end_m
            );
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }

        // 9. Di chuyển về Map 52 nếu cần (luôn đi sớm nếu go_map52_early, hoặc đang trong giờ của 1 giải đã chọn)
        let active_opt = active_tournament_for_hour(&selected, clock.hour);
        let t_type = active_opt.unwrap_or(selected[0]);
        if active_opt.is_some() {
            self.active_slot_type = t_type;
        }
        let t_name = tournament_name(t_type);
        let slot = clock.slot_key(t_type);
        let in_slot_hour = active_opt.is_some();
        let champ_this_type = in_slot_hour && champ_mask[t_type.min(4)];
        let reg_ok = in_slot_hour && self.registered_slot == slot;
        let reg_tried = in_slot_hour && self.attempted_slot == slot;
        let lost_this_slot = in_slot_hour && self.lost_slot == slot;
        let need_map52 = self.profile.settings.go_map52_early
            || (in_slot_hour && !champ_this_type && !lost_this_slot && (clock.minute < REG_END_MIN || reg_ok));

        if need_map52 && st.map_id != MAP_DHVT {
            self.fsm_state = "TravelMap52".into();
            self.status_text = format!("Đang Xmap tới Đại hội võ thuật [52] (hiện Map {})", st.map_id);
            if self.travel_map_id != st.map_id || self.travel_map_since_ms == 0 {
                self.travel_map_id = st.map_id;
                self.travel_map_since_ms = now_ms;
                self.xmap_reset_attempts = 0;
            }
            let stuck_ms = (self.profile.settings.stuck_timeout_sec.clamp(25, 180) as i64) * 1000;
            let nav_failed = self.nav.last_fail_goal == Some(MAP_DHVT);
            let nav_timed_out = now_ms - self.travel_map_since_ms >= stuck_ms;
            if nav_failed || nav_timed_out {
                self.xmap_reset_attempts = self.xmap_reset_attempts.saturating_add(1);
                self.travel_map_since_ms = now_ms;
                st.menu = None;
                self.nav.reset_stuck(now_ms);
                if self.xmap_reset_attempts >= 2 {
                    let msg = format!("Xmap kẹt tại Map {} quá lâu — tự reset & kết nối lại", st.map_id);
                    self.status_text = msg.clone();
                    self.force_reconnect_reason = Some(msg);
                    return;
                }
                self.outbound.push(OutboundMsg::Event {
                    kind: "stuck".into(),
                    message: format!("Xmap kẹt tại Map {} — tự reset Xmap & thử lại", st.map_id),
                });
                if !is_offline_map(st.map_id) {
                    let alt = if st.zone_id == 0 { 1 } else { 0 };
                    out_pkts.push(tx::request_change_zone(alt));
                }
            }
            self.nav.goto(MAP_DHVT, st.map_id);
            out_pkts.extend(self.nav.tick(st, graph, world, now_ms));
            for log_line in self.nav.drain_logs(4) {
                self.outbound.push(OutboundMsg::Event { kind: "log".into(), message: log_line });
            }
            return;
        }

        // 10. Trạng thái ngoài giờ giải hoặc đã vô địch giải này / đã thua / bỏ khung hiện tại
        if !in_slot_hour {
            self.fsm_state = "WaitSchedule".into();
            self.status_text = format!(
                "Chờ giải {}",
                next_slot_label_for_types(&selected, clock, false, &champ_mask)
            );
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }
        if champ_this_type {
            self.fsm_state = "WaitNextSlot".into();
            self.status_text = format!(
                "Đã vô địch {} hôm nay — chờ giải {}",
                t_name,
                next_slot_label_for_types(&selected, clock, true, &champ_mask)
            );
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }
        if lost_this_slot {
            self.fsm_state = "WaitNextSlot".into();
            self.status_text = format!(
                "Đã thua {} {:02}h — chờ giải {}",
                t_name,
                clock.hour,
                next_slot_label_for_types(&selected, clock, true, &champ_mask)
            );
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }
        if reg_tried && !reg_ok {
            self.fsm_state = "WaitNextSlot".into();
            self.status_text = format!(
                "Khung {} {:02}h không ghi danh được — chờ giải {}",
                t_name,
                clock.hour,
                next_slot_label_for_types(&selected, clock, true, &champ_mask)
            );
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }

        // 11. Đã ghi danh thành công khung giờ này
        if reg_ok {
            if clock.minute >= WAIT_RING_GIVEUP_MIN && self.slot_entered_ring != slot {
                self.fsm_state = "WaitNextSlot".into();
                self.status_text = format!(
                    "Quá {:02}:45 chưa lên đài — chờ giải {}",
                    clock.hour,
                    next_slot_label_for_types(&selected, clock, true, &champ_mask)
                );
                self.stand_near_npc23(st, now_ms, out_pkts);
                return;
            }
            if clock.minute >= BACK_MIN {
                self.fsm_state = "WaitSummon".into();
                self.status_text = format!(
                    "Đã ghi danh {} {:02}h — đứng cạnh NPC 23 chờ lên đài ({:02}:30)",
                    t_name, clock.hour, clock.hour
                );
            } else {
                self.fsm_state = "Registered".into();
                self.status_text = format!(
                    "Đã ghi danh {} {:02}h — chờ tới {:02}:25 tập kết lên đài",
                    t_name, clock.hour, clock.hour
                );
            }
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }

        // 12. Chưa ghi danh: chỉ ghi danh trong HH:00..HH:24
        if clock.minute >= REG_END_MIN {
            self.fsm_state = "WaitNextSlot".into();
            self.status_text = format!(
                "Quá giờ ghi danh {:02}:24 — chờ giải {}",
                clock.hour,
                next_slot_label_for_types(&selected, clock, true, &champ_mask)
            );
            self.stand_near_npc23(st, now_ms, out_pkts);
            return;
        }

        // 13. Ghi danh tại NPC 23 (chọn NPC 23 gần nhất trên Map 52)
        self.tick_register_npc23(st, t_type, &slot, now_ms, out_pkts);
    }

    fn tick_register_npc23(
        &mut self,
        st: &mut SessionState,
        t_type: usize,
        slot: &str,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) {
        self.fsm_state = "RegisterNpc23".into();
        if self.reg_slot_key != slot {
            self.reg_slot_key = slot.to_string();
            self.reg_slot_picks = 0;
            self.last_npc_msg.clear();
        }
        let Some((nx, ny)) = find_nearest_npc23(st) else {
            self.status_text = "Map 52 — chưa thấy NPC Ghi danh [23]".into();
            return;
        };
        let floor_ny = st
            .map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, nx, ny))
            .unwrap_or(ny);
        if (st.cx - nx).abs() > 55 || (st.cy - floor_ny).abs() > 55 {
            if now_ms - self.last_move_ms >= 220 {
                self.last_move_ms = now_ms;
                let _ = teleport_to(st, nx, floor_ny, true, out_pkts);
            }
            self.status_text = format!("Đang áp sát NPC Ghi danh ({},{})", nx, floor_ny);
            return;
        }

        if let Some(menu) = st.menu.clone() {
            // Bỏ qua menu lạ còn sót (vd Ôsin [OK / Từ chối]) trước khi mình mở NPC 23
            if self.npc_open_attempts == 0 && self.menu_steps == 0 {
                st.menu = None;
                return;
            }
            if now_ms - self.last_menu_pick_ms < 850 {
                return;
            }
            if let Some(idx) = find_dhvt_menu_index(&menu.options, t_type) {
                self.menu_steps += 1;
                self.reg_slot_picks = self.reg_slot_picks.saturating_add(1);
                if self.menu_steps > 6 || self.reg_slot_picks > 6 {
                    self.attempted_slot = slot.to_string();
                    st.menu = None;
                    self.menu_steps = 0;
                    let note = if self.last_npc_msg.is_empty() {
                        format!("Không thể ghi danh {} sau {} bước", tournament_name(t_type), self.reg_slot_picks)
                    } else {
                        format!("Không thể ghi danh {}: {}", tournament_name(t_type), self.last_npc_msg)
                    };
                    self.emit_dhvt_event("register_failed", slot, t_type, &note);
                    return;
                }
                self.last_menu_pick_ms = now_ms;
                self.last_open_npc_ms = now_ms;
                self.npc_open_attempts = 0;
                st.menu = None;
                out_pkts.push(tx::confirm_menu(menu.npc_id, idx as i8));
                self.status_text = format!("Đang chọn \"{}\" tại NPC 23", menu.options[idx]);
                return;
            }
            // Không tìm thấy dòng phù hợp
            let opts = menu.options.join(" | ");
            st.menu = None;
            self.attempted_slot = slot.to_string();
            self.menu_steps = 0;
            self.emit_dhvt_event(
                "register_failed",
                slot,
                t_type,
                &format!("Menu NPC 23 không có {}: {}", tournament_name(t_type), opts),
            );
            return;
        }

        if now_ms - self.last_menu_pick_ms < 2200 {
            return;
        }
        if now_ms - self.last_open_npc_ms >= 3200 {
            if self.npc_open_attempts >= 5 {
                self.npc_open_attempts = 0;
                self.attempted_slot = slot.to_string();
                self.emit_dhvt_event("register_failed", slot, t_type, "NPC 23 không phản hồi sau 5 lần mở -> bỏ khung");
                return;
            }
            self.npc_open_attempts += 1;
            self.last_open_npc_ms = now_ms;
            self.menu_steps = 0;
            out_pkts.push(tx::open_menu(NPC_GHI_DANH));
            self.status_text = format!("Đang mở NPC Ghi danh (lần {})...", self.npc_open_attempts);
        }
    }

    fn handle_captcha(&mut self, st: &mut SessionState, now_ms: i64, out_pkts: &mut Vec<Packet>) -> bool {
        self.captcha.tick(
            st,
            self.profile.settings.auto_captcha,
            now_ms,
            out_pkts,
            &mut self.outbound,
            &mut self.fsm_state,
            &mut self.status_text,
            &mut self.force_reconnect_reason,
        )
    }

    pub(super) fn emit_dhvt_event(&mut self, kind: &str, slot: &str, t_type: usize, msg: &str) {
        self.outbound.push(OutboundMsg::DhvtEvent {
            kind: kind.into(),
            slot: slot.into(),
            tournament_type: t_type.min(4) as u8,
            round: self.current_round,
            wins: self.wins,
            losses: self.losses,
            message: msg.into(),
        });
    }

    fn finish_done(&mut self, reason: &str, msg: &str) {
        self.fsm_state = "Done".into();
        self.status_text = msg.into();
        self.target_reached = true;
        if !self.done_emitted {
            self.done_emitted = true;
            self.outbound.push(OutboundMsg::AccountDone {
                reason: reason.into(),
                wins: self.wins,
                losses: self.losses,
                rounds: self.current_round,
                message: msg.into(),
            });
        }
    }
}
