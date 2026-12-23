use std::collections::HashMap;

use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::capsule::{CapsuleNav, CapsuleStep};
use crate::world::graph::{route_cost, EdgeKind, MapGraph, PortalSide, RouteEdge};
pub use crate::world::nav_move::{
    can_fast_tdlt_blink, compute_portal_target, fast_nav_move_to, is_at_drop_threshold, is_inside_wp,
    teleport_to, teleport_to_capped,
};
use crate::world::shared::{is_air_map, is_offline_map, SharedWorld};

const MAP_LOAD_SETTLE_MS: i64 = 300;
const MISSING_NPC_FAST_FAIL_MS: i64 = 950;

/// Per-session navigation controller mirroring `MapRouter.cs`.
#[derive(Default)]
pub struct Navigator {
    pub target_map: Option<u16>,
    pub route: Vec<RouteEdge>,
    pub step_idx: usize,
    pub step_started_ms: i64,
    pub last_move_ms: i64,
    pub last_change_req_ms: i64,
    pub last_npc_ms: i64,
    pub last_home_chicken_ms: i64,
    pub step_stalls: u8,
    pub replan_count: u8,
    pub portal_probe_mode: u8,
    pub zone_resync_count: u8,
    pub last_zone_resync_ms: i64,
    pub npc_menu_step: usize,
    pub menu_opened_ms: i64,
    pub drop_nudge_dir: i16,
    pub last_fail_ms: i64,
    pub last_fail_goal: Option<u16>,
    pub last_logged_stall_step: u8,
    pub rp_probed: bool,
    pub last_progress_ms: i64,
    pub last_progress_x: i16,
    pub last_progress_y: i16,
    pub last_sent_x: i16,
    pub last_sent_y: i16,
    pub last_dst_x: i16,
    pub last_dst_y: i16,
    pub pending_logs: Vec<String>,
    pub capsule: CapsuleNav,
    pub penalties: HashMap<(u16, u16), i64>,
}

impl Navigator {
    pub fn is_busy(&self) -> bool {
        self.target_map.is_some()
    }

    pub fn current_step_to_map(&self) -> Option<u16> {
        self.route.get(self.step_idx).map(|e| e.to_map)
    }

    pub fn goto(&mut self, goal: u16, cur_map: u16) {
        if cur_map == goal {
            self.cancel();
            return;
        }
        // Giữ nguyên mục tiêu/replan/probe/capsule kể cả khi route tạm rỗng trong lúc replan hoặc chờ Capsule.
        if self.target_map == Some(goal) {
            return;
        }
        self.target_map = Some(goal);
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = 0;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.npc_menu_step = 0;
        self.menu_opened_ms = 0;
        self.drop_nudge_dir = 0;
        self.last_logged_stall_step = 0;
        self.rp_probed = false;
        self.last_progress_ms = 0;
        self.last_change_req_ms = 0;
        self.last_fail_goal = None;
        self.capsule.reset();
    }

    pub fn reset_stuck(&mut self, now_ms: i64) {
        self.target_map = None;
        self.route.clear();
        self.penalties.clear();
        self.step_idx = 0;
        self.step_started_ms = now_ms;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.npc_menu_step = 0;
        self.menu_opened_ms = 0;
        self.drop_nudge_dir = 0;
        self.last_logged_stall_step = 0;
        self.rp_probed = false;
        self.last_progress_ms = now_ms;
        self.last_change_req_ms = 0;
        self.last_fail_goal = None;
        self.capsule.reset();
    }

    pub fn drain_logs(&mut self, max_items: usize) -> Vec<String> {
        let take = self.pending_logs.len().min(max_items);
        self.pending_logs.drain(..take).collect()
    }

    pub fn cancel(&mut self) {
        self.target_map = None;
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = 0;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.npc_menu_step = 0;
        self.menu_opened_ms = 0;
        self.drop_nudge_dir = 0;
        self.last_logged_stall_step = 0;
        self.rp_probed = false;
        self.last_progress_ms = 0;
        self.capsule.reset();
    }

    pub fn on_map_loaded(&mut self, map_id: u16, now_ms: i64) {
        self.last_change_req_ms = 0;
        self.step_stalls = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.npc_menu_step = 0;
        self.menu_opened_ms = 0;
        self.drop_nudge_dir = 0;
        self.last_logged_stall_step = 0;
        self.rp_probed = false;
        self.last_progress_ms = now_ms;
        self.capsule.on_map_changed();
        if self.target_map == Some(map_id) {
            self.cancel();
            return;
        }
        if let Some(edge) = self.route.get(self.step_idx) {
            if edge.to_map == map_id {
                self.step_idx += 1;
                self.step_started_ms = now_ms;
                return;
            }
        }
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = now_ms;
    }

    pub fn penalize_current_edge(&mut self, cur_map: u16, now_ms: i64, dur_ms: i64) {
        if let Some(edge) = self.route.get(self.step_idx) {
            if edge.from_map == cur_map {
                self.penalties.insert((edge.from_map, edge.to_map), now_ms + dur_ms);
            }
        }
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = now_ms;
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        graph: &MapGraph,
        world: &SharedWorld,
        now_ms: i64,
    ) -> Vec<Packet> {
        let mut out = Vec::new();
        let goal = match self.target_map {
            Some(g) => g,
            None => return out,
        };
        if st.map_id == goal {
            self.cancel();
            return out;
        }
        if st.transport_pending {
            self.step_started_ms = now_ms;
            return out;
        }
        if st.is_loading_map || st.is_die || now_ms - st.map_entered_ms < MAP_LOAD_SETTLE_MS {
            return out;
        }
        if st.last_reset_point_ms > 0 && now_ms - st.last_reset_point_ms < 350 {
            return out;
        }

        if matches!(st.map_id, 21..=23)
            && (st.hp_percent() < 70 || st.mp_percent() < 70)
            && now_ms - self.last_home_chicken_ms >= 1200
        {
            self.last_home_chicken_ms = now_ms;
            out.push(tx::pick_item(-1));
        }

        let need_plan = self.route.is_empty()
            || self.step_idx >= self.route.len()
            || self.route[self.step_idx].from_map != st.map_id;
        if need_plan {
            if let Some(p) = graph.find_path_with_task(st.map_id, goal, st.gender, st.task.task_id, &self.penalties, now_ms) {
                self.route = p;
                self.step_idx = 0;
                self.step_started_ms = now_ms;
                self.step_stalls = 0;
            } else {
                self.route.clear();
                self.step_idx = 0;
            }
        }

        let walk_remain = self.route.len().saturating_sub(self.step_idx);
        let walk_cost = if self.step_idx < self.route.len() {
            route_cost(&self.route[self.step_idx..])
        } else {
            0
        };
        let npc_menu_active = self.menu_opened_ms > 0 || st.menu.is_some();
        if self.capsule.is_waiting() || !npc_menu_active {
            match self.capsule.try_step(st, goal, walk_remain, walk_cost, graph, world, &self.penalties, now_ms, &mut out) {
                CapsuleStep::Waiting => return out,
                CapsuleStep::Jumped => {
                    self.last_change_req_ms = now_ms;
                    self.step_started_ms = now_ms;
                    return out;
                }
                CapsuleStep::None => {}
            }
        }

        if self.route.is_empty() || self.step_idx >= self.route.len() {
            self.last_fail_ms = now_ms;
            self.last_fail_goal = Some(goal);
            self.cancel();
            return out;
        }

        let edge = match self.route.get(self.step_idx).cloned() {
            Some(e) => e,
            None => return out,
        };

        if self.last_progress_ms == 0 {
            self.last_progress_ms = now_ms;
            self.last_progress_x = st.cx;
            self.last_progress_y = st.cy;
        } else if (st.cx - self.last_progress_x).abs() + (st.cy - self.last_progress_y).abs() >= 24 {
            self.last_progress_x = st.cx;
            self.last_progress_y = st.cy;
            self.last_progress_ms = now_ms;
        }

        if st.reset_point_count >= 10 && edge.kind == EdgeKind::Portal {
            let (mw, mh) = st.map_grid.as_ref().map(|g| (g.pxw(), g.pxh())).unwrap_or((0, 0));
            let t_me = st.map_grid.as_ref().map(|g| g.tile_type_at_pixel(&st.tile_types, st.cx, st.cy)).unwrap_or(0);
            let t_to = st.map_grid.as_ref().map(|g| g.tile_type_at_pixel(&st.tile_types, self.last_sent_x, self.last_sent_y)).unwrap_or(0);
            self.pending_logs.push(format!(
                "NAV_RP_LIMIT map={}->{} rp={} me=({},{}) sent=({},{}) dst=({},{}) dim={}x{} t={:x}/{:x} m={} -> phat canh 30s",
                st.map_id, edge.to_map, st.reset_point_count, st.cx, st.cy,
                self.last_sent_x, self.last_sent_y, self.last_dst_x, self.last_dst_y,
                mw, mh, t_me, t_to, self.portal_probe_mode
            ));
            st.reset_point_count = 0;
            self.rp_probed = false;
            self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
            self.penalties.insert((edge.from_map, edge.to_map), now_ms + 30_000);
            self.route.clear();
            self.step_idx = 0;
            self.replan_count = self.replan_count.saturating_add(1);
            if self.replan_count > 3 {
                self.last_fail_ms = now_ms;
                self.last_fail_goal = Some(goal);
                self.cancel();
            }
            return out;
        }
        if st.reset_point_count >= 4 && edge.kind == EdgeKind::Portal && !self.rp_probed {
            self.rp_probed = true;
            self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
        }

        let no_progress = self.last_progress_ms > 0 && now_ms - self.last_progress_ms >= 5500;
        let hard_timeout = self.step_started_ms > 0 && now_ms - self.step_started_ms >= 22_000;
        if no_progress || hard_timeout {
            self.step_stalls = self.step_stalls.saturating_add(1);
            self.step_started_ms = now_ms;
            self.last_progress_ms = now_ms;
            self.last_change_req_ms = 0;
            self.npc_menu_step = 0;
            self.menu_opened_ms = 0;
            if edge.kind == EdgeKind::DropCoord {
                self.drop_nudge_dir = if self.drop_nudge_dir == 0 {
                    1
                } else if self.drop_nudge_dir > 0 {
                    -self.drop_nudge_dir
                } else {
                    -self.drop_nudge_dir + 1
                };
                if self.drop_nudge_dir.abs() > 3 {
                    self.drop_nudge_dir = 0;
                }
            }
            if self.step_stalls == 1 && edge.kind == EdgeKind::Portal {
                self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
                let away_x = if st.cx > 140 { st.cx - 90 } else { st.cx + 90 };
                teleport_to(st, away_x, st.cy, true, &mut out);
                return out;
            }
            if self.step_stalls >= 2 {
                self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
                if edge.kind == EdgeKind::Portal
                    && !is_offline_map(st.map_id)
                    && self.zone_resync_count < 1
                    && now_ms - self.last_zone_resync_ms >= 15_000
                {
                    self.last_zone_resync_ms = now_ms;
                    self.zone_resync_count += 1;
                    self.step_stalls = 0;
                    let alt = if st.zone_id == 0 { 1 } else { 0 };
                    out.push(tx::request_change_zone(alt));
                    return out;
                }
                self.penalties.insert((edge.from_map, edge.to_map), now_ms + 30_000);
                self.route.clear();
                self.step_idx = 0;
                self.replan_count = self.replan_count.saturating_add(1);
                if self.replan_count > 3 {
                    self.last_fail_ms = now_ms;
                    self.last_fail_goal = Some(goal);
                    self.cancel();
                }
                return out;
            }
        }

        match edge.kind {
            EdgeKind::Portal => self.step_portal(st, &edge, world, now_ms, &mut out),
            EdgeKind::DropCoord => self.step_drop(st, &edge, now_ms, &mut out),
            EdgeKind::NpcMenu => self.step_npc(st, &edge, now_ms, &mut out),
        }
        out
    }

    fn step_portal(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        world: &SharedWorld,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        let dst_name_fold = fold_vi(&world.map_name(edge.to_map));
        let map_w = st.map_grid.as_ref().map(|g| g.pxw()).unwrap_or(1200);

        let mut chosen = None;
        for wp in &st.waypoints {
            if !dst_name_fold.is_empty() && fold_vi(&wp.name).contains(&dst_name_fold) {
                chosen = Some(wp.clone());
                break;
            }
        }
        if chosen.is_none() {
            chosen = match edge.side {
                PortalSide::Left => st.waypoints.iter().min_by_key(|w| w.min_x).cloned(),
                PortalSide::Right => st.waypoints.iter().max_by_key(|w| w.max_x).cloned(),
                PortalSide::Center | PortalSide::Auto => {
                    st.waypoints.iter().find(|w| w.is_enter).or_else(|| st.waypoints.first()).cloned()
                }
            };
        }

        let Some(wp) = chosen else { return };
        let prelim_x = compute_portal_target(
            wp.min_x,
            wp.min_y,
            wp.max_x,
            wp.max_y,
            wp.is_enter,
            wp.is_offline,
            map_w,
            wp.max_y,
            self.portal_probe_mode,
        )
        .0;
        let floor_y = st
            .map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, prelim_x, wp.max_y))
            .unwrap_or(wp.max_y);
        let (tx, ty) = compute_portal_target(
            wp.min_x,
            wp.min_y,
            wp.max_x,
            wp.max_y,
            wp.is_enter,
            wp.is_offline,
            map_w,
            floor_y,
            self.portal_probe_mode,
        );

        if self.step_stalls >= 1 && self.last_logged_stall_step != self.step_stalls {
            self.last_logged_stall_step = self.step_stalls;
            self.pending_logs.push(format!(
                "NAV_STALL map={}->{} wp=({}..{},{}..{},e={},o={},{}) me=({},{}) dst=({},{}) floor={} m={} rp={}",
                st.map_id,
                edge.to_map,
                wp.min_x,
                wp.max_x,
                wp.min_y,
                wp.max_y,
                wp.is_enter as u8,
                wp.is_offline as u8,
                wp.name,
                st.cx,
                st.cy,
                tx,
                ty,
                floor_y,
                self.portal_probe_mode,
                st.reset_point_count
            ));
        }

        if st.cy <= 24 && ty > 48 && !is_air_map(st.map_id) && !can_fast_tdlt_blink(st, now_ms) {
            if now_ms - self.last_move_ms >= 165 {
                self.last_move_ms = now_ms;
                let fy_here = st
                    .map_grid
                    .as_ref()
                    .map(|g| g.find_floor_y(&st.tile_types, st.cx, ty))
                    .unwrap_or(ty);
                teleport_to_capped(st, st.cx, fy_here, false, 72, out);
            }
            return;
        }

        if now_ms - self.last_change_req_ms < 850 {
            return;
        }
        self.last_dst_x = tx;
        self.last_dst_y = ty;
        let inside_before = is_inside_wp(st.cx, st.cy, &wp, st.map_id);
        if !inside_before {
            let fast = can_fast_tdlt_blink(st, now_ms);
            let move_gap = if fast { 145 } else { 165 };
            if now_ms - self.last_move_ms < move_gap {
                return;
            }
            self.last_move_ms = now_ms;
            let dist_before = (st.cx - tx).abs() + (st.cy - ty).abs();
            let near_portal = (st.cx - tx).abs() <= 96 && (st.cy - ty).abs() <= 96;
            let climbing_air_portal = ty < st.cy && (st.cx - tx).abs() <= 48 && !is_air_map(st.map_id);
            let hop_cap = if climbing_air_portal {
                24
            } else if st.reset_point_count >= 1 || near_portal {
                48
            } else {
                72
            };
            let moved_done = fast_nav_move_to(st, tx, ty, false, hop_cap, now_ms, out);
            self.last_sent_x = st.cx_send;
            self.last_sent_y = st.cy_send;
            if !moved_done || (fast && dist_before > 120) {
                return;
            }
        } else {
            let on_air = st
                .map_grid
                .as_ref()
                .map(|g| g.tile_type_at_pixel(&st.tile_types, st.cx, st.cy) == 0)
                .unwrap_or(false);
            out.push(tx::char_move(on_air, st.cx, Some(st.cy)));
            st.cx_send = st.cx;
            st.cy_send = st.cy;
        }
        if is_inside_wp(st.cx, st.cy, &wp, st.map_id) {
            self.last_change_req_ms = now_ms;
            let use_offline = wp.is_offline
                || is_offline_map(edge.to_map)
                || st.is_training_map();
            if use_offline {
                out.push(tx::get_map_offline());
            } else {
                out.push(tx::request_change_map());
            }
        }
    }

    fn step_drop(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        if now_ms - self.last_change_req_ms < 850 {
            return;
        }
        let map_w = st.map_grid.as_ref().map(|g| g.pxw()).unwrap_or(600);
        let map_h = st.map_grid.as_ref().map(|g| g.pxh()).unwrap_or(600);
        let base_tx = if edge.target_x > 0 { edge.target_x.clamp(24, (map_w - 24).max(24)) } else { map_w / 2 };
        let tx = (base_tx + self.drop_nudge_dir * 28).clamp(24, (map_w - 24).max(24));
        let air = is_air_map(st.map_id);
        let ty = if air && map_h > 48 { map_h - 24 } else { edge.target_y.max(24) };
        let move_ty = if air && (st.cx - tx).abs() > 64 && st.cy < 360 { st.cy.min(240) } else { ty };

        if !is_at_drop_threshold(st.cx, st.cy, tx, ty, map_h, air) {
            let move_gap = if can_fast_tdlt_blink(st, now_ms) { 145 } else { 165 };
            if now_ms - self.last_move_ms < move_gap {
                return;
            }
            self.last_move_ms = now_ms;
            let drop_hop = if st.reset_point_count >= 1 { 48 } else { 72 };
            let arrived = fast_nav_move_to(st, tx, move_ty, false, drop_hop, now_ms, out);
            if !arrived && !is_at_drop_threshold(st.cx, st.cy, tx, ty, map_h, air) {
                return;
            }
        }
        if is_at_drop_threshold(st.cx, st.cy, tx, ty, map_h, air) {
            let bump_y = (st.cy + 1).min((map_h - 1).max(24));
            out.push(tx::char_move(true, st.cx, Some(st.cy)));
            if bump_y != st.cy {
                out.push(tx::char_move(true, st.cx, Some(bump_y)));
                out.push(tx::char_move(true, st.cx, Some(st.cy)));
            }
            self.last_change_req_ms = now_ms;
            out.push(tx::request_change_map());
        }
    }

    fn step_npc(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        if let Some(menu) = st.menu.clone() {
            if now_ms - self.last_npc_ms < 260 {
                return;
            }
            self.last_npc_ms = now_ms;
            let mut pick: Option<i8> = None;
            for hint in edge.menu_hints {
                if let Some((idx, _)) = menu.options.iter().enumerate().find(|(_, opt)| fold_vi(opt).contains(hint)) {
                    pick = Some(idx as i8);
                    break;
                }
            }
            if pick.is_none() && menu.options.len() == 1 && fold_vi(&menu.options[0]) == "ok" {
                pick = Some(0);
            }
            if pick.is_none() {
                let fb = edge.fallback_for_step(self.npc_menu_step);
                if fb >= 0 && (fb as usize) < menu.options.len() {
                    pick = Some(fb);
                }
            }
            if let Some(sel) = pick {
                st.menu = None;
                self.npc_menu_step = self.npc_menu_step.saturating_add(1);
                self.menu_opened_ms = now_ms;
                out.push(if menu.use_cmd22 {
                    tx::menu(menu.npc_id as i8, sel, 0)
                } else {
                    tx::confirm_menu(menu.npc_id, sel)
                });
            } else {
                st.menu = None;
                self.menu_opened_ms = 0;
                self.npc_menu_step = 0;
            }
            return;
        }

        if self.menu_opened_ms > 0 && now_ms - self.menu_opened_ms >= 1600 {
            self.menu_opened_ms = 0;
            self.npc_menu_step = 0;
        }

        if let Some(npc) = st.npcs.iter().find(|n| n.template_id as i16 == edge.npc_id).cloned() {
            if (st.cx - npc.x).abs() > 60 || (st.cy - npc.y).abs() > 60 {
                let move_gap = if can_fast_tdlt_blink(st, now_ms) { 145 } else { 165 };
                if now_ms - self.last_move_ms >= move_gap {
                    self.last_move_ms = now_ms;
                    let hop = if st.reset_point_count >= 1 { 48 } else { 72 };
                    fast_nav_move_to(st, npc.x, npc.y, true, hop, now_ms, out);
                }
                return;
            }
            if self.menu_opened_ms == 0 && now_ms - self.last_npc_ms >= 650 {
                self.last_npc_ms = now_ms;
                self.menu_opened_ms = now_ms;
                self.npc_menu_step = 0;
                st.last_opened_npc_id = edge.npc_id;
                out.push(tx::open_menu(edge.npc_id));
            }
        } else if self.menu_opened_ms == 0 && now_ms - st.map_entered_ms >= MISSING_NPC_FAST_FAIL_MS {
            self.pending_logs.push(format!(
                "NAV_NPC_MISSING map={}->{} npc={} -> phat canh 45s",
                st.map_id, edge.to_map, edge.npc_id
            ));
            self.penalties.insert((edge.from_map, edge.to_map), now_ms + 45_000);
            self.route.clear();
            self.step_idx = 0;
            self.step_stalls = 0;
            self.replan_count = self.replan_count.saturating_add(1);
            if self.replan_count > 4 {
                self.last_fail_ms = now_ms;
                self.last_fail_goal = self.target_map;
                self.cancel();
            }
        }
    }
}

#[cfg(test)]
#[path = "xmap_tests.rs"]
mod tests;
