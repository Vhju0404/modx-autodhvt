use super::*;
use crate::state::MenuState;
use crate::world::nav_move::teleport_to_capped;
use crate::world::shared::{compute_bounded_step_y, MapGrid};
use std::path::Path;
use std::sync::Arc;

#[test]
fn out_of_bounds_spawn_steps_smoothly_no_200px_leap() {
    let mut st = SessionState::default();
    st.map_id = 66;
    st.map_grid = Some(Arc::new(MapGrid {
        tmw: 70,
        tmh: 22,
        maps: vec![0; 70 * 22],
    }));
    st.tile_types = vec![0; 70 * 22];
    st.cx = 1180;
    st.cy = 672; // Map 66 real spawn > pxh(528)
    let mut out = Vec::new();
    assert!(!teleport_to_capped(&mut st, 1660, 360, false, 48, &mut out));
    assert_eq!((st.cx, st.cy), (1180, 624));
    assert_eq!(out.len(), 1);
}

#[test]
fn teleport_to_steps_at_96px_single_packet_no_burst() {
    let mut st = SessionState::default();
    st.cx = 100;
    st.cy = 300;
    let mut out = Vec::new();
    assert!(!teleport_to(&mut st, 280, 300, false, &mut out));
    assert_eq!(out.len(), 1);
    assert_eq!((st.cx, st.cy), (196, 300));

    out.clear();
    assert!(teleport_to(&mut st, 280, 300, false, &mut out));
    assert_eq!(out.len(), 1);
    assert_eq!((st.cx, st.cy), (280, 300));

    st.reset_point_count = 2;
    out.clear();
    assert!(!teleport_to(&mut st, 450, 300, false, &mut out));
    assert_eq!(out.len(), 1);
    assert_eq!((st.cx, st.cy), (328, 300));
}

#[test]
fn portal_target_and_bounded_step_y_match_csharp() {
    assert_eq!(compute_portal_target(0, 260, 24, 336, false, false, 1200, 336, 0), (20, 298));
    assert_eq!(compute_portal_target(0, 260, 24, 336, false, false, 1200, 336, 1), (20, 336));
    assert_eq!(compute_portal_target(0, 260, 24, 336, false, false, 1200, 336, 2), (12, 262));
    assert_eq!(compute_portal_target(1176, 260, 1200, 336, false, false, 1200, 336, 0), (1180, 298));
    assert_eq!(compute_portal_target(0, 336, 24, 360, false, false, 1200, 336, 0).1, 336);
    assert_eq!(compute_portal_target(1060, 0, 1108, 24, false, false, 1200, 360, 0).1, 12);
    assert_eq!(compute_portal_target(1060, 0, 1108, 24, false, false, 1200, 360, 1).1, 22);
    assert_eq!(compute_portal_target(1060, 0, 1108, 24, false, false, 1200, 360, 2).1, 2);

    assert_eq!(compute_bounded_step_y(1080, 860, 240, 220, false, false), 860);
    assert_eq!(compute_bounded_step_y(420, 360, 300, 220, false, false), 300);
    assert_eq!(compute_bounded_step_y(420, 100, 50, 220, false, false), 200);
}

#[test]
fn karin_drop_threshold_blocks_pillar_and_tdlt_blinks_instantly() {
    // Under Karin tower pillar (cx=300 far from tx=100) must NOT trigger drop even when cy >= pxh-48
    assert!(!is_at_drop_threshold(300, 696, 100, 696, 720, true));
    assert!(is_at_drop_threshold(120, 696, 100, 696, 720, true));

    // TĐLT active -> 1-packet instant blink across whole map
    let mut st = SessionState::default();
    st.cx = 80;
    st.cy = 336;
    st.item_times.insert(4387, 50_000);
    let mut out = Vec::new();
    assert!(fast_nav_move_to(&mut st, 1180, 336, false, 96, 10_000, &mut out));
    assert_eq!((st.cx, st.cy), (1180, 336));
    assert_eq!(out.len(), 1);
}

#[test]
fn missing_dynamic_npc_penalizes_fast_and_multistep_menu_advances() {
    let graph = MapGraph::nro_default();
    let world = SharedWorld::load(Path::new("."));
    let mut st = SessionState::default();
    st.map_id = 27;
    st.gender = 0;
    st.task.task_id = 32;
    st.map_entered_ms = 1000;
    st.npcs.clear(); // Calick 38 absent on map 27

    let mut nav = Navigator::default();
    nav.goto(102, 27);
    let _ = nav.tick(&mut st, &graph, &world, 2000); // >950ms since map_entered_ms -> penalize (27,102) immediately!
    assert!(nav.penalties.contains_key(&(27, 102)));

    // Multi-step menu 48 -> 50 (NPC 20): step 0 picks "Di chuyển", step 1 picks "Thánh địa Kaio"
    let mut st2 = SessionState::default();
    st2.map_id = 48;
    st2.map_entered_ms = 1000;
    st2.menu = Some(MenuState {
        npc_id: 20,
        chat: String::new(),
        options: vec!["Nói chuyện".into(), "Học võ".into(), "Nhiệm vụ".into(), "Di chuyển".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    let mut nav2 = Navigator::default();
    nav2.goto(50, 48);
    let pkts1 = nav2.tick(&mut st2, &graph, &world, 2000);
    assert_eq!(pkts1.len(), 1);
    assert_eq!(nav2.npc_menu_step, 1);

    st2.menu = Some(MenuState {
        npc_id: 20,
        chat: String::new(),
        options: vec!["Về thần điện".into(), "Thánh địa Kaio".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    let pkts2 = nav2.tick(&mut st2, &graph, &world, 2400);
    assert_eq!(pkts2.len(), 1);
    assert_eq!(nav2.npc_menu_step, 2);
}

#[test]
fn all_catalog_maps_reachable_from_earth_home_and_capsule_beats_spaceship() {
    let graph = MapGraph::nro_default();
    let pen = HashMap::new();
    let reachable_targets: &[u16] = &[
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
        24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 42, 43, 44,
        45, 46, 47, 48, 50, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62,
        63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 79, 80, 81, 82, 83,
        84, 92, 93, 94, 96, 97, 98, 99, 100, 102, 103, 104, 105, 106, 107, 108, 109, 110,
        111, 113, 122, 123, 124, 126, 127, 129, 131, 132, 133, 139, 140, 141, 142, 143,
        147, 148, 149, 151, 152, 153, 154, 155, 156, 157, 158, 159, 165, 166, 173, 174, 175, 181,
    ];
    for &m in reachable_targets {
        let p = graph.find_path_with_task(21, m, 0, 35, &pen, 1000);
        assert!(p.is_some(), "map {} must be reachable from Earth Home 21", m);
    }
    assert!(graph.find_path_with_task(39, 21, 0, 35, &pen, 1000).is_some());
    assert!(graph.find_path_with_task(21, 39, 0, 35, &pen, 1000).is_none());
    assert_eq!(graph.find_path_with_task(113, 52, 0, 35, &pen, 1000).unwrap()[0].npc_id, 22);
    // NRD escape 85..91 -> Home 21+planet
    for m in 85..=91 {
        let p = graph.find_path_with_task(m, 22, 1, 35, &pen, 1000).unwrap();
        assert_eq!(p.len(), 1);
        assert_eq!(p[0].to_map, 22);
    }
    // Capsule jumping from 24 -> 26 (cost 15) must beat spaceship 24 -> 26 (cost 35)!
    let mut maps = vec![String::new(); 182];
    maps[26] = "Trạm tàu vũ trụ".into();
    let entries = vec![("Trạm tàu vũ trụ".into(), "Xayda".into())];
    let walk = graph.find_path_with_task(24, 19, 0, 35, &pen, 1000).unwrap();
    let wcost = route_cost(&walk);
    let pick = crate::world::capsule::select_best_capsule_index_with_cost(
        &entries, &maps, 0, 35, 24, 19, walk.len(), wcost, &graph, &pen, 1000,
    );
    assert_eq!(pick, Some((0, 26)));
    // 100 -> 102 inside Future must NEVER capsule out to Earth 27 (60s Calick flight)
    maps[27] = "Rừng Bamboo".into();
    let f_entries = vec![("Rừng Bamboo".into(), "Trái đất".into())];
    let f_walk = graph.find_path_with_task(100, 102, 0, 35, &pen, 1000).unwrap();
    let f_pick = crate::world::capsule::select_best_capsule_index_with_cost(
        &f_entries, &maps, 0, 35, 100, 102, f_walk.len(), route_cost(&f_walk), &graph, &pen, 1000,
    );
    assert_eq!(f_pick, None);
    // 153 -> 156 must NOT blindly fallback to index 0 (Boss NPC 47 collision)
    let e156 = graph.find_path_with_task(153, 156, 0, 35, &pen, 1000).unwrap();
    assert_eq!(e156[0].fallback_for_step(0), -1);
}

#[test]
fn buried_under_floor_climbs_purely_vertically_first() {
    let mut st = SessionState::default();
    st.map_id = 47;
    let w = 20usize;
    let h = 20usize;
    let mut tiles = vec![0i32; w * h];
    // Real solid ground from row 10 downwards (T_TOP | T_SOLIDGROUND on surface, T_SOLIDGROUND below)
    for x in 0..w {
        tiles[10 * w + x] = 2 | 4096;
        for y in 11..h {
            tiles[y * w + x] = 4096;
        }
    }
    st.map_grid = Some(Arc::new(MapGrid { tmw: w as u16, tmh: h as u16, maps: vec![0; w * h] }));
    st.tile_types = tiles;
    st.cx = 120;
    st.cy = 384; // Buried well below floor y=240
    let mut out = Vec::new();
    assert!(!teleport_to_capped(&mut st, 400, 240, false, 84, &mut out));
    assert_eq!(st.cx, 120, "must climb purely vertically before moving horizontally");
    assert_eq!(st.cy, 300);
    assert_eq!(out.len(), 1);
}

#[test]
fn in_world_map_template_load_does_not_drop_has_entered_world() {
    let mut st = SessionState::default();
    st.phase = crate::state::ScreenPhase::InWorld;
    st.char_name = "TestChar".into();
    st.is_loading_map = true;
    assert!(st.has_entered_world(), "map-load must not look like initial login screen");
    assert!(!st.in_world(), "tick/combat still waits for map template finish");
    st.is_loading_map = false;
    assert!(st.in_world());
}

#[test]
fn goto_same_goal_preserves_probe_mode_and_replan_count_when_route_cleared() {
    let mut nav = Navigator::default();
    nav.goto(52, 15);
    nav.portal_probe_mode = 2;
    nav.replan_count = 2;
    nav.route.clear(); // cleared by replan after stall
    nav.goto(52, 15);
    assert_eq!(nav.portal_probe_mode, 2, "re-calling goto(52) must not wipe portal_probe_mode");
    assert_eq!(nav.replan_count, 2, "re-calling goto(52) must not wipe replan_count");

    nav.reset_stuck(5000);
    assert_eq!(nav.portal_probe_mode, 0);
    assert_eq!(nav.replan_count, 0);
    assert!(nav.penalties.is_empty());
}

#[test]
fn portal_walk_paces_safely_against_super3_speedkick_and_tdlt_waits_one_tick_before_change_map() {
    let graph = MapGraph::nro_default();
    let world = SharedWorld::load(Path::new("."));
    let mut st = SessionState::default();
    st.map_id = 7;
    st.gender = 1;
    st.map_entered_ms = 0;
    st.cx = 468;
    st.cy = 432;
    st.map_grid = Some(Arc::new(MapGrid { tmw: 52, tmh: 24, maps: vec![0; 52 * 24] }));
    st.tile_types = vec![0; 52 * 24];
    st.waypoints.push(crate::state::Waypoint {
        min_x: 1224,
        min_y: 408,
        max_x: 1248,
        max_y: 432,
        is_enter: false,
        is_offline: false,
        name: "Đồi nấm tím".into(),
    });

    // Without TĐLT: hop must stay <= 72px and cadence >= 165ms (anti-speedkick)
    let mut nav = Navigator::default();
    nav.goto(8, 7);
    let p1 = nav.tick(&mut st, &graph, &world, 1000);
    assert_eq!(p1.len(), 1);
    assert_eq!(p1[0].cmd, -7);
    assert!((st.cx - 468).abs() <= 72, "non-TDLT hop must be <= 72px, got {}", (st.cx - 468).abs());
    let cx_after_p1 = st.cx;
    // At +110ms (< 165ms) must NOT send second move yet
    let p_early = nav.tick(&mut st, &graph, &world, 1110);
    assert!(p_early.is_empty(), "must wait >= 165ms before next non-TDLT hop");
    assert_eq!(st.cx, cx_after_p1);
    // At +170ms sends next bounded hop
    let p2 = nav.tick(&mut st, &graph, &world, 1170);
    assert_eq!(p2.len(), 1);
    assert_eq!(p2[0].cmd, -7);

    // With TĐLT wide blink (>120px): tick 1 sends ONLY charMove (-7), tick 2 sends requestChangeMap (-23)
    st.cx = 468;
    st.cy = 432;
    st.item_times.insert(4387, 50_000);
    let mut nav_fast = Navigator::default();
    nav_fast.goto(8, 7);
    let pf1 = nav_fast.tick(&mut st, &graph, &world, 2000);
    assert!(pf1.iter().any(|p| p.cmd == -7), "TDLT blink must send charMove");
    assert!(pf1.iter().all(|p| p.cmd != -23), "wide TDLT blink must NOT send -23 in same tick");
    let pf2 = nav_fast.tick(&mut st, &graph, &world, 2200);
    assert!(pf2.iter().any(|p| p.cmd == -23), "next tick inside portal must send -23");
}
