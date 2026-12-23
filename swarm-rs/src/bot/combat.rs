use std::collections::HashSet;
use std::sync::Arc;

use crate::bot::profile::DhvtProfile;
use crate::bot::rules::TARGET_SUPPORT_SKILLS;
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::{OtherCharState, SessionState};
use crate::world::shared::{SharedWorld, SkillMeta};
use crate::world::xmap::teleport_to;

/// Các skill tấn công chủ lực ưu tiên đánh đối thủ trên đài (loại trừ skill tự sát 14 và skill hỗ trợ).
const ATTACK_PRIORITY_TPLS: [i8; 12] = [17, 5, 11, 10, 4, 2, 1, 3, 0, 9, 18, 24];
const NON_ATTACK_TPLS: [i8; 11] = [6, 7, 8, 12, 13, 14, 19, 20, 21, 22, 23];

#[derive(Default)]
pub struct RingCombat {
    used_once_round: HashSet<i8>,
    charging_ttnl: bool,
    charge_started_ms: i64,
    last_charge_tick_ms: i64,
    last_cast_ms: i64,
    last_hit_ms: i64,
    last_move_ms: i64,
    last_bean_ms: i64,
    pending_namek_heal_sid: Option<i16>,
    pending_namek_heal_at_ms: i64,
}

impl RingCombat {
    pub fn reset_round(&mut self) {
        self.used_once_round.clear();
        self.charging_ttnl = false;
        self.charge_started_ms = 0;
        self.last_charge_tick_ms = 0;
        self.last_cast_ms = 0;
        self.last_hit_ms = 0;
        self.last_move_ms = 0;
        self.pending_namek_heal_sid = None;
        self.pending_namek_heal_at_ms = 0;
    }

    pub fn clear_pending_heal(&mut self) {
        self.pending_namek_heal_sid = None;
        self.pending_namek_heal_at_ms = 0;
    }

    pub fn maybe_eat_bean(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) -> bool {
        if st.is_die || st.hp <= 0 {
            return false;
        }
        let low_hp = st.hp_max > 0 && st.hp.saturating_mul(100) < st.hp_max.saturating_mul(45);
        let low_mp = st.mp_max > 0 && st.mp.saturating_mul(100) < st.mp_max.saturating_mul(30);
        if !low_hp && !low_mp {
            return false;
        }
        if now_ms - self.last_bean_ms < 2200 {
            return false;
        }
        for (idx, slot) in st.bag.iter().enumerate() {
            if let Some(item) = slot {
                if world.item_type(item.template_id) == 6 && item.quantity > 0 {
                    self.last_bean_ms = now_ms;
                    out_pkts.push(tx::use_item(0, 1, idx as i8, -1));
                    return true;
                }
            }
        }
        false
    }

    pub fn step_fight(
        &mut self,
        st: &mut SessionState,
        profile: &DhvtProfile,
        world: &Arc<SharedWorld>,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) -> String {
        if profile.settings.auto_eat_bean {
            let _ = self.maybe_eat_bean(st, world, now_ms, out_pkts);
        }

        // Hoàn tất pha 2 hoặc khởi phát Namek Trị thương (7) khi HP/MP <= 70%
        if self.tick_namek_self_heal(st, world, now_ms, 70, out_pkts) {
            return format!("ĐHVT: Namek tự Trị thương (HP {}% · KI {}%)", st.hp_percent(), st.mp_percent());
        }

        // Đang gồng Tái Tạo Năng Lượng (skill 8)
        if self.charging_ttnl {
            let full = st.hp_percent() >= 88 && st.mp_percent() >= 88;
            if full || now_ms - self.charge_started_ms >= 4500 {
                out_pkts.push(tx::skill_not_focus(3));
                self.charging_ttnl = false;
                return "ĐHVT: xong Tái Tạo Năng Lượng".into();
            }
            if now_ms - self.last_charge_tick_ms >= 900 {
                self.last_charge_tick_ms = now_ms;
                out_pkts.push(tx::skill_not_focus(2));
            }
            return "ĐHVT: đang gồng TTNL...".into();
        }

        let Some(opp) = find_nearest_opponent(st) else {
            return "Trên đài — chờ đối thủ xuất hiện...".into();
        };

        if now_ms - self.last_hit_ms < 420 {
            return format!("Đang đánh {} ({}% HP)", opp.name, hp_pct(opp.hp, opp.max_hp));
        }

        // 1. Thử kích chiêu hỗ trợ đã tích chọn
        if now_ms - self.last_cast_ms >= 680
            && self.try_support_skill(st, &opp, profile, world, now_ms, out_pkts)
        {
            self.last_cast_ms = now_ms;
            self.last_hit_ms = now_ms;
            return format!("Dùng chiêu hỗ trợ vào {}", opp.name);
        }

        // 2. Chọn chiêu tấn công sẵn sàng tốt nhất
        let Some(atk) = pick_attack_skill(st, world, now_ms) else {
            return format!("Đánh {} — chờ hồi chiêu / KI", opp.name);
        };

        let dx = (st.cx - opp.x).abs();
        let dy = (st.cy - opp.y).abs();
        let range_x = (atk.dx as i16).max(48);
        let range_y = (atk.dy as i16).max(48);
        if dx > range_x || dy > range_y {
            if now_ms - self.last_move_ms >= 420 {
                self.last_move_ms = now_ms;
                let _ = teleport_to(st, opp.x, opp.y, false, out_pkts);
            }
            return format!("Áp sát {} ({},{})", opp.name, opp.x, opp.y);
        }

        select_skill_if_needed(st, atk.template_id as i16, out_pkts);
        st.cdir = if opp.x >= st.cx { 1 } else { -1 };
        out_pkts.push(tx::attack_char(opp.char_id, st.cdir));
        st.skill_last_use_ms.insert(atk.skill_id, now_ms);
        self.last_hit_ms = now_ms;
        format!("Đánh {} ({}% HP)", opp.name, hp_pct(opp.hp, opp.max_hp))
    }

    /// Namek (gender=1) tự buff Trị thương (7) 2 pha chuẩn TeaMobi v250 (cả Map 52 lẫn võ đài Map 51).
    pub fn tick_namek_self_heal(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        now_ms: i64,
        threshold_pct: i32,
        out_pkts: &mut Vec<Packet>,
    ) -> bool {
        if st.gender != 1 || st.is_die || st.hp <= 0 || st.is_loading_map {
            self.pending_namek_heal_sid = None;
            return false;
        }
        if let Some(sk_id) = self.pending_namek_heal_sid {
            if now_ms >= self.pending_namek_heal_at_ms {
                self.pending_namek_heal_sid = None;
                out_pkts.push(tx::self_heal_char(st.char_id));
                st.skill_last_use_ms.insert(sk_id, now_ms);
                self.last_cast_ms = now_ms;
                self.last_hit_ms = now_ms;
            }
            return true;
        }
        if st.hp_percent() > threshold_pct && st.mp_percent() > threshold_pct {
            return false;
        }
        self.try_namek_heal(st, world, now_ms, out_pkts)
    }

    fn try_namek_heal(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) -> bool {
        let Ok(meta) = world.meta.read() else { return false };
        for &sid in &st.skill_ids {
            let Some(sk) = meta.skills.get(&sid) else { continue };
            if sk.template_id != 7 || !is_skill_ready(st, sk, now_ms) {
                continue;
            }
            if st.selected_skill_tpl != 7 {
                st.selected_skill_tpl = 7;
                out_pkts.push(tx::select_skill(7));
                self.pending_namek_heal_sid = Some(sk.skill_id);
                self.pending_namek_heal_at_ms = now_ms + 450;
            } else {
                out_pkts.push(tx::self_heal_char(st.char_id));
                st.skill_last_use_ms.insert(sk.skill_id, now_ms);
                self.last_cast_ms = now_ms;
                self.last_hit_ms = now_ms;
            }
            return true;
        }
        false
    }

    fn try_support_skill(
        &mut self,
        st: &mut SessionState,
        opp: &OtherCharState,
        profile: &DhvtProfile,
        world: &Arc<SharedWorld>,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) -> bool {
        let Ok(meta) = world.meta.read() else { return false };
        for &tpl_id in &profile.settings.support_skills {
            // Khiên (19), Biến khỉ (13), Huýt sáo (21) dùng lại theo hồi chiêu; các chiêu còn lại 1 lần/vòng
            let repeatable = matches!(tpl_id, 13 | 19 | 21);
            if !repeatable && self.used_once_round.contains(&tpl_id) {
                continue;
            }
            let Some(sk) = find_learned_skill(st, &meta.skills, tpl_id) else { continue };
            if !is_skill_ready(st, sk, now_ms) {
                continue;
            }
            if TARGET_SUPPORT_SKILLS.contains(&tpl_id) {
                let dx = (st.cx - opp.x).abs();
                let dy = (st.cy - opp.y).abs();
                if dx > (sk.dx as i16).max(60) || dy > (sk.dy as i16).max(60) {
                    if now_ms - self.last_move_ms >= 420 {
                        self.last_move_ms = now_ms;
                        let _ = teleport_to(st, opp.x, opp.y, false, out_pkts);
                    }
                    return true;
                }
                select_skill_if_needed(st, tpl_id as i16, out_pkts);
                st.cdir = if opp.x >= st.cx { 1 } else { -1 };
                out_pkts.push(tx::attack_char(opp.char_id, st.cdir));
                st.skill_last_use_ms.insert(sk.skill_id, now_ms);
                self.used_once_round.insert(tpl_id);
                return true;
            }
            if tpl_id == 8 {
                if st.hp_percent() >= 40 && st.mp_percent() >= 40 {
                    continue;
                }
                select_skill_if_needed(st, 8, out_pkts);
                out_pkts.push(tx::skill_not_focus(1));
                st.skill_last_use_ms.insert(sk.skill_id, now_ms);
                self.used_once_round.insert(8);
                self.charging_ttnl = true;
                self.charge_started_ms = now_ms;
                self.last_charge_tick_ms = now_ms;
                return true;
            }
            let status_code = match tpl_id {
                6 => Some(0i8),   // TDHS
                12 => Some(8i8),  // Đẻ trứng
                13 => Some(6i8),  // Biến khỉ
                19 => Some(9i8),  // Khiên
                21 => Some(10i8), // Huýt sáo
                _ => None,
            };
            if let Some(code) = status_code {
                select_skill_if_needed(st, tpl_id as i16, out_pkts);
                out_pkts.push(tx::skill_not_focus(code));
                st.skill_last_use_ms.insert(sk.skill_id, now_ms);
                if !repeatable {
                    self.used_once_round.insert(tpl_id);
                }
                return true;
            }
        }
        false
    }
}

pub fn find_nearest_opponent(st: &SessionState) -> Option<OtherCharState> {
    st.others
        .iter()
        .filter(|c| c.char_id != st.char_id && !c.is_die && c.hp > 0 && c.char_id > 0)
        .min_by_key(|c| (st.cx - c.x).abs() as i32 + (st.cy - c.y).abs() as i32)
        .cloned()
}

fn find_learned_skill<'a>(
    st: &SessionState,
    skills: &'a std::collections::HashMap<i16, SkillMeta>,
    tpl_id: i8,
) -> Option<&'a SkillMeta> {
    st.skill_ids
        .iter()
        .filter_map(|sid| skills.get(sid))
        .find(|sk| sk.template_id == tpl_id)
}

fn pick_attack_skill(st: &SessionState, world: &Arc<SharedWorld>, now_ms: i64) -> Option<SkillMeta> {
    let Ok(meta) = world.meta.read() else { return None };
    for &tpl in &ATTACK_PRIORITY_TPLS {
        if let Some(sk) = find_learned_skill(st, &meta.skills, tpl) {
            if is_skill_ready(st, sk, now_ms) {
                return Some(sk.clone());
            }
        }
    }
    for &sid in &st.skill_ids {
        let Some(sk) = meta.skills.get(&sid) else { continue };
        if NON_ATTACK_TPLS.contains(&sk.template_id) {
            continue;
        }
        if is_skill_ready(st, sk, now_ms) {
            return Some(sk.clone());
        }
    }
    None
}

fn is_skill_ready(st: &SessionState, sk: &SkillMeta, now_ms: i64) -> bool {
    let mana_need = if sk.mana_use_type == 1 {
        (st.mp_max.saturating_mul(sk.mana_use as i64)) / 100
    } else {
        sk.mana_use as i64
    };
    if st.mp < mana_need {
        return false;
    }
    let last = st.skill_last_use_ms.get(&sk.skill_id).copied().unwrap_or(-1_000_000);
    let cd = (sk.cooldown_ms as i64).max(380);
    now_ms - last >= cd
}

fn select_skill_if_needed(st: &mut SessionState, tpl_id: i16, out_pkts: &mut Vec<Packet>) {
    if st.selected_skill_tpl != tpl_id {
        st.selected_skill_tpl = tpl_id;
        out_pkts.push(tx::select_skill(tpl_id));
    }
}

fn hp_pct(hp: i64, max_hp: i64) -> i64 {
    if max_hp <= 0 {
        return 0;
    }
    (hp.saturating_mul(100) / max_hp).clamp(0, 100)
}
