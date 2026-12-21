use std::collections::HashMap;

use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::graph::{route_cost, MapGraph};
use crate::world::shared::SharedWorld;

pub const CAPSULE_JUMP_COST: i32 = 15;
const REPLY_TIMEOUT_MS: i64 = 2000;
const SUCCESS_COOLDOWN_MS: i64 = 14_000;
const RETRY_COOLDOWN_MS: i64 = 6000;

pub enum CapsuleStep {
    None,
    Waiting,
    Jumped,
}

#[derive(Default)]
pub struct CapsuleNav {
    waiting: bool,
    requested_at_ms: i64,
    cooldown_until_ms: i64,
    tried_from: Option<u16>,
    tried_goal: Option<u16>,
}

impl CapsuleNav {
    pub fn is_waiting(&self) -> bool {
        self.waiting
    }

    pub fn reset(&mut self) {
        self.waiting = false;
        self.requested_at_ms = 0;
        self.tried_from = None;
        self.tried_goal = None;
    }

    pub fn on_map_changed(&mut self) {
        self.waiting = false;
        self.requested_at_ms = 0;
        self.tried_from = None;
    }

    pub fn try_step(
        &mut self,
        st: &mut SessionState,
        goal: u16,
        walk_steps: usize,
        walk_cost: i32,
        graph: &MapGraph,
        world: &SharedWorld,
        penalties: &HashMap<(u16, u16), i64>,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) -> CapsuleStep {
        if st.map_id == goal || st.is_training_map() {
            return CapsuleStep::None;
        }

        if self.waiting {
            if let Some(entries) = st.capsule_maps.take() {
                self.waiting = false;
                self.requested_at_ms = 0;
                let map_names = world
                    .meta
                    .read()
                    .map(|m| m.map_names.clone())
                    .unwrap_or_default();
                if let Some((best_idx, _land)) = select_best_capsule_index_with_cost(
                    &entries,
                    &map_names,
                    st.gender,
                    st.task.task_id,
                    st.map_id,
                    goal,
                    walk_steps,
                    walk_cost,
                    graph,
                    penalties,
                    now_ms,
                ) {
                    self.cooldown_until_ms = now_ms + SUCCESS_COOLDOWN_MS;
                    out.push(tx::request_map_select(best_idx as i8));
                    return CapsuleStep::Jumped;
                }
                self.tried_from = Some(st.map_id);
                self.tried_goal = Some(goal);
                self.cooldown_until_ms = now_ms + RETRY_COOLDOWN_MS;
                return CapsuleStep::None;
            }
            if now_ms - self.requested_at_ms >= REPLY_TIMEOUT_MS {
                self.waiting = false;
                self.requested_at_ms = 0;
                self.cooldown_until_ms = now_ms + RETRY_COOLDOWN_MS;
                return CapsuleStep::None;
            }
            return CapsuleStep::Waiting;
        }

        let expensive_walk = walk_cost >= 30;
        if walk_steps > 0 && walk_steps < 3 && !expensive_walk {
            return CapsuleStep::None;
        }
        if self.tried_from == Some(st.map_id) && self.tried_goal == Some(goal) {
            return CapsuleStep::None;
        }
        if now_ms < self.cooldown_until_ms {
            return CapsuleStep::None;
        }

        let Some(slot) = st.find_capsule_bag_slot() else {
            return CapsuleStep::None;
        };

        st.capsule_maps = None;
        self.waiting = true;
        self.requested_at_ms = now_ms;
        out.push(tx::use_item(0, 1, slot, -1));
        CapsuleStep::Waiting
    }
}

pub fn resolve_capsule_map_id(
    map_entry: &str,
    planet_entry: &str,
    tile_map_names: &[String],
    gender: i8,
) -> Option<u16> {
    let fe = fold_vi(map_entry);
    if fe.is_empty() || fe.contains("chocu") {
        return None;
    }
    let g = gender.clamp(0, 2) as u16;
    if fe == "venha" || fe.starts_with("venha") {
        return Some(21 + g);
    }

    let fp = fold_vi(planet_entry);
    if fe == "tramtauvutru" {
        if fp.contains("namec") || fp.contains("namek") {
            return Some(25);
        }
        if fp.contains("xayda") || fp.contains("saiyan") {
            return Some(26);
        }
        if fp.contains("traidat") || fp.contains("earth") {
            return Some(24);
        }
        return Some(24 + g);
    }

    let mut best_map: Option<u16> = None;
    let mut best_score = i32::MIN;
    for (i, raw_name) in tile_map_names.iter().enumerate() {
        let fm = fold_vi(raw_name);
        if fm.len() < 2 {
            continue;
        }
        let base = if fm == fe {
            1000
        } else if fm.len() >= 4 && fe.starts_with(&fm) {
            500 + fm.len() as i32
        } else {
            continue;
        };
        let score = base + score_planet_region(i as u16, &fp);
        if score > best_score {
            best_score = score;
            best_map = Some(i as u16);
        }
    }
    best_map
}

fn score_planet_region(map_id: u16, fp: &str) -> i32 {
    if fp.is_empty() {
        return 0;
    }
    let is_td = matches!(map_id, 0..=6 | 21 | 24 | 27..=30 | 39 | 42 | 45..=48 | 50 | 111 | 122..=124);
    let is_nm = matches!(map_id, 7..=13 | 22 | 25 | 31..=34 | 40 | 43);
    let is_xd = matches!(map_id, 14..=20 | 23 | 26 | 35..=38 | 41 | 44 | 52 | 113 | 126 | 127 | 129 | 181);
    let is_nappa = matches!(map_id, 63..=83 | 131..=133);
    let is_future = (92..=103).contains(&map_id);
    let is_cold = (105..=110).contains(&map_id);
    let is_mall = matches!(map_id, 84 | 104);
    let is_potau = matches!(map_id, 139 | 140);
    let is_bill = matches!(map_id, 154 | 155 | 166);
    let is_clan = matches!(map_id, 153 | 156..=159 | 165);

    if (fp.contains("traidat") || fp.contains("earth")) && is_td {
        return 100;
    }
    if (fp.contains("namec") || fp.contains("namek")) && is_nm {
        return 100;
    }
    if (fp.contains("xayda") || fp.contains("saiyan")) && is_xd {
        return 100;
    }
    if (fp.contains("nappa") || fp.contains("fide") || fp.contains("yardart")) && is_nappa {
        return 100;
    }
    if fp.contains("tuonglai") && is_future {
        return 100;
    }
    if fp.contains("cold") && is_cold {
        return 100;
    }
    if fp.contains("sieuthi") && is_mall {
        return 100;
    }
    if fp.contains("potaufeu") && is_potau {
        return 100;
    }
    if (fp.contains("bill") || fp.contains("nguctu") || fp.contains("beerus")) && is_bill {
        return 100;
    }
    if (fp.contains("bang") || fp.contains("clan")) && is_clan {
        return 100;
    }
    0
}

pub fn select_best_capsule_index(
    entries: &[(String, String)],
    tile_map_names: &[String],
    gender: i8,
    task_id: i16,
    cur_map: u16,
    goal_map: u16,
    walk_steps: usize,
    graph: &MapGraph,
    penalties: &HashMap<(u16, u16), i64>,
    now_ms: i64,
) -> Option<(usize, u16)> {
    select_best_capsule_index_with_cost(
        entries,
        tile_map_names,
        gender,
        task_id,
        cur_map,
        goal_map,
        walk_steps,
        -1,
        graph,
        penalties,
        now_ms,
    )
}

pub fn select_best_capsule_index_with_cost(
    entries: &[(String, String)],
    tile_map_names: &[String],
    gender: i8,
    task_id: i16,
    cur_map: u16,
    goal_map: u16,
    walk_steps: usize,
    walk_cost: i32,
    graph: &MapGraph,
    penalties: &HashMap<(u16, u16), i64>,
    now_ms: i64,
) -> Option<(usize, u16)> {
    let mut best: Option<(usize, u16)> = None;
    let mut best_cost = if walk_cost > 0 {
        walk_cost
    } else if walk_steps > 0 {
        (walk_steps as i32) * 10
    } else {
        i32::MAX
    };

    let cur_in_future = (92..=103).contains(&cur_map);
    let goal_in_cold = (105..=110).contains(&goal_map);
    let goal_in_future = (92..=103).contains(&goal_map);
    let goal_in_nrd = (85..=91).contains(&goal_map);
    let goal_in_clan = matches!(goal_map, 153 | 156..=159 | 165);
    let goal_in_nhs = (122..=124).contains(&goal_map);
    for (idx, (m_name, p_name)) in entries.iter().enumerate() {
        let Some(land) = resolve_capsule_map_id(m_name, p_name, tile_map_names, gender) else {
            continue;
        };
        if land == cur_map {
            continue;
        }
        if cur_in_future && goal_in_future && !(92..=103).contains(&land) {
            continue;
        }
        if !goal_in_cold && (105..=110).contains(&land) {
            continue;
        }
        if !goal_in_future && (92..=103).contains(&land) {
            continue;
        }
        if !goal_in_nrd && (85..=91).contains(&land) {
            continue;
        }
        if !goal_in_clan && matches!(land, 153 | 156..=159 | 165) {
            continue;
        }
        if !goal_in_nhs && (122..=124).contains(&land) {
            continue;
        }
        let total_cost = if land == goal_map {
            CAPSULE_JUMP_COST
        } else {
            let Some(tail) = graph.find_path_with_task(land, goal_map, gender, task_id, penalties, now_ms) else {
                continue;
            };
            if tail.iter().any(|e| e.cost >= 200) {
                continue;
            }
            CAPSULE_JUMP_COST + route_cost(&tail)
        };
        if total_cost < best_cost {
            best_cost = total_cost;
            best = Some((idx, land));
            if total_cost <= CAPSULE_JUMP_COST {
                break;
            }
        }
    }
    best
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn capsule_resolves_and_picks_shortcut() {
        let mut maps = vec![String::new(); 112];
        maps[21] = "Nhà Gôhan".into();
        maps[23] = "Nhà Broly".into();
        maps[24] = "Trạm tàu vũ trụ".into();
        maps[25] = "Trạm tàu vũ trụ".into();
        maps[26] = "Trạm tàu vũ trụ".into();
        maps[47] = "Rừng Karin".into();

        assert_eq!(resolve_capsule_map_id("Về chỗ cũ", "", &maps, 2), None);
        assert_eq!(resolve_capsule_map_id("Về nhà", "", &maps, 2), Some(23));
        assert_eq!(resolve_capsule_map_id("Trạm tàu vũ trụ", "Trái đất", &maps, 2), Some(24));
        assert_eq!(resolve_capsule_map_id("Trạm tàu vũ trụ", "Namếc", &maps, 2), Some(25));
        assert_eq!(resolve_capsule_map_id("Trạm tàu vũ trụ", "Xayda", &maps, 2), Some(26));
        assert_eq!(resolve_capsule_map_id("Rừng Karin", "Trái đất", &maps, 2), Some(47));

        let graph = MapGraph::nro_default();
        let pen = HashMap::new();
        let entries = vec![
            ("Về chỗ cũ".into(), "".into()),
            ("Về nhà".into(), "".into()),
            ("Trạm tàu vũ trụ".into(), "Trái đất".into()),
            ("Rừng Karin".into(), "Trái đất".into()),
        ];
        let direct = select_best_capsule_index(&entries, &maps, 2, 31, 99, 47, 12, &graph, &pen, 1000);
        assert_eq!(direct, Some((3, 47)));

        let entries_no_direct = vec![
            ("Về chỗ cũ".into(), "".into()),
            ("Trạm tàu vũ trụ".into(), "Trái đất".into()),
        ];
        let via_station = select_best_capsule_index(&entries_no_direct, &maps, 2, 31, 99, 47, 12, &graph, &pen, 1000);
        assert_eq!(via_station, Some((1, 24)));

        // Never jump into Cold (109) when traveling to Nappa (74)
        maps[109] = "Rừng băng".into();
        let entries_cold = vec![
            ("Về chỗ cũ".into(), "".into()),
            ("Rừng băng".into(), "Hành tinh Cold".into()),
        ];
        assert_eq!(select_best_capsule_index(&entries_cold, &maps, 2, 31, 64, 74, 15, &graph, &pen, 1000), None);
    }
}
