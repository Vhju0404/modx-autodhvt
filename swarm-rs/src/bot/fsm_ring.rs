use std::sync::Arc;

use crate::bot::combat::find_nearest_opponent;
use crate::bot::fsm::BotFsm;
use crate::bot::rules::{
    WallClock, ANTI_AFK_INTERVAL_MS, FEEDER_TIEBREAK_DELAY_MS, MAP_DHVT, NPC_GHI_DANH, RING_Y,
    START_WAIT_MAX_MS,
};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::world::shared::SharedWorld;
use crate::world::xmap::teleport_to;

impl BotFsm {
    pub(super) fn tick_on_ring(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        clock: WallClock,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) {
        let t_type = self.resolve_active_type(clock.hour);
        self.active_slot_type = t_type;
        let slot = clock.slot_key(t_type);

        if st.is_die || st.hp <= 0 {
            if self.lost_slot != slot {
                self.lost_slot = slot.clone();
                self.losses += 1;
                self.emit_dhvt_event(
                    "round_loss",
                    &slot,
                    t_type,
                    &format!("Bị hạ trên đài (vòng {})", self.current_round),
                );
                if self.profile.stop_on_loss() {
                    self.lost_stop_triggered = true;
                }
            }
            self.fsm_state = "Revive".into();
            self.status_text = "Bị hạ trên đài — đang hồi sinh về nhà".into();
            if now_ms - self.last_revive_ms >= 2000 {
                self.last_revive_ms = now_ms;
                out_pkts.push(tx::return_town_from_dead());
            }
            return;
        }

        // Vừa lên đài: dịch tới cao độ sàn y = 312
        if !self.ring_y_aligned && now_ms - self.ring_entered_ms < 3000 && (st.cy - RING_Y).abs() > 28 {
            if now_ms - self.last_move_ms >= 800 {
                self.last_move_ms = now_ms;
                let _ = teleport_to(st, st.cx, RING_Y, false, out_pkts);
            }
            self.fsm_state = "OnRingWaitStart".into();
            self.status_text = format!("Vòng {} — căn vị trí sàn y=312...", self.current_round);
            return;
        }
        self.ring_y_aligned = true;

        // Acc Kẹp: đứng yên cho Acc Đánh hạ; nếu gặp Kẹp/AFK (8s chưa mất máu) thì acc char_id nhỏ tự đánh dứt điểm
        if self.profile.is_feeder() {
            if self.ring_initial_hp <= 0 && st.hp > 0 {
                self.ring_initial_hp = st.hp;
            }
            let fight_start_ms = if self.ring_started_at_ms > 0 {
                self.ring_started_at_ms
            } else {
                self.ring_entered_ms + START_WAIT_MAX_MS
            };
            let fight_elapsed_ms = now_ms - fight_start_ms;
            let untouched = self.ring_initial_hp <= 0 || st.hp >= self.ring_initial_hp;
            let should_tiebreak = untouched
                && find_nearest_opponent(st).map_or(false, |opp| {
                    (fight_elapsed_ms >= FEEDER_TIEBREAK_DELAY_MS && st.char_id < opp.char_id)
                        || fight_elapsed_ms >= 20_000
                });
            if should_tiebreak {
                self.fsm_state = "OnRingFight".into();
                let act = self.combat.step_fight(st, &self.profile, world, now_ms, out_pkts);
                self.status_text = format!("Kẹp gặp Kẹp/AFK — {}", act);
                return;
            }
            self.fsm_state = "OnRingFeeder".into();
            self.status_text = format!("Acc Kẹp (Vòng {}) — đứng yên trên đài", self.current_round);
            return;
        }

        // Chờ đúng chữ "Trận đấu bắt đầu" (tối đa 25s)
        if !self.ring_started && now_ms - self.ring_entered_ms < START_WAIT_MAX_MS {
            let wait_s = ((START_WAIT_MAX_MS - (now_ms - self.ring_entered_ms)) / 1000).max(1);
            self.fsm_state = "OnRingWaitStart".into();
            self.status_text = format!(
                "Vòng {} — chờ \"Trận đấu bắt đầu\" (tối đa {}s)",
                self.current_round, wait_s
            );
            return;
        }

        self.fsm_state = "OnRingFight".into();
        self.status_text = self.combat.step_fight(st, &self.profile, world, now_ms, out_pkts);
    }

    pub(super) fn stand_near_npc23(&mut self, st: &mut SessionState, now_ms: i64, out_pkts: &mut Vec<Packet>) {
        let max_w = st.map_grid.as_ref().map(|g| (g.pxw() - 40).max(80)).unwrap_or(1200);
        if st.map_id == MAP_DHVT {
            if let Some((nx, ny)) = find_nearest_npc23(st) {
                let floor_ny = st
                    .map_grid
                    .as_ref()
                    .map(|g| g.find_floor_y(&st.tile_types, nx, ny))
                    .unwrap_or(ny);
                if (st.cx - nx).abs() > 55 || (st.cy - floor_ny).abs() > 55 {
                    if now_ms - self.last_move_ms >= 240 {
                        self.last_move_ms = now_ms;
                        self.last_anti_afk_ms = now_ms;
                        let _ = teleport_to(st, nx, floor_ny, true, out_pkts);
                    }
                    return;
                }
                if self.last_anti_afk_ms == 0 {
                    self.last_anti_afk_ms = now_ms;
                }
                if now_ms - self.last_anti_afk_ms >= ANTI_AFK_INTERVAL_MS {
                    self.last_anti_afk_ms = now_ms;
                    self.last_move_ms = now_ms;
                    self.anti_afk_dir = -self.anti_afk_dir;
                    let tx = (nx + self.anti_afk_dir * 24).clamp(40, max_w);
                    let _ = teleport_to(st, tx, floor_ny, true, out_pkts);
                }
            }
            return;
        }
        // Anti-MKN khi đứng chờ ngoài Map 52 (WaitWindow / ChampionDone)
        if self.last_anti_afk_ms == 0 {
            self.last_anti_afk_ms = now_ms;
        }
        if now_ms - self.last_anti_afk_ms >= ANTI_AFK_INTERVAL_MS {
            self.last_anti_afk_ms = now_ms;
            self.last_move_ms = now_ms;
            self.anti_afk_dir = -self.anti_afk_dir;
            let tx = (st.cx + self.anti_afk_dir * 24).clamp(40, max_w);
            let _ = teleport_to(st, tx, st.cy, false, out_pkts);
        }
    }
}

pub(super) fn find_nearest_npc23(st: &SessionState) -> Option<(i16, i16)> {
    st.npcs
        .iter()
        .filter(|n| n.template_id as i16 == NPC_GHI_DANH)
        .min_by_key(|n| (st.cx - n.x).abs() as i32 + (st.cy - n.y).abs() as i32)
        .map(|n| (n.x, n.y))
}
