use std::sync::Arc;

use crate::bot::fsm::{
    is_fatal_captcha_error, should_retry_captcha, BotFsm, OutboundMsg, CAPTCHA_MAX_STUCK_MS,
};
use crate::bot::profile::DhvtProfile;
use crate::bot::rules::{
    classify_server_text, find_dhvt_menu_index, in_time_window, is_exhausted_win_for_me,
    is_slot_hour, is_task20_dhvt_finished, wall_clock_from_unix_vn, DhvtTextSignal, WallClock,
    ANTI_AFK_INTERVAL_MS, FEEDER_TIEBREAK_DELAY_MS, MAP_DHVT, MAP_RING, NPC_GHI_DANH, RING_Y,
};
use crate::ipc::compute_session_sig;
use crate::state::{MenuState, NpcState, OtherCharState, ScreenPhase, SessionState};
use crate::world::graph::MapGraph;
use crate::world::shared::{SharedWorld, SkillMeta};

fn dummy_world() -> Arc<SharedWorld> {
    let w = SharedWorld::load(std::path::Path::new("."));
    {
        let mut m = w.meta.write().unwrap();
        m.skills.insert(
            100,
            SkillMeta {
                skill_id: 100,
                template_id: 0,
                name: "Đấm Dragon".into(),
                skill_type: 1,
                mana_use_type: 0,
                mana_use: 5,
                cooldown_ms: 400,
                dx: 80,
                dy: 80,
                max_fight: 1,
                damage: 100,
            },
        );
        m.skills.insert(
            119,
            SkillMeta {
                skill_id: 119,
                template_id: 19,
                name: "Khiên năng lượng".into(),
                skill_type: 2,
                mana_use_type: 0,
                mana_use: 20,
                cooldown_ms: 20_000,
                dx: 0,
                dy: 0,
                max_fight: 1,
                damage: 0,
            },
        );
    }
    w
}

fn make_inworld_state(map_id: u16) -> SessionState {
    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 1001;
    st.char_name = "HeroTest".into();
    st.map_id = map_id;
    st.hp = 50_000;
    st.hp_max = 50_000;
    st.mp = 50_000;
    st.mp_max = 50_000;
    st.cx = 260;
    st.cy = 336;
    st.skill_ids = vec![100, 119];
    st.npcs = vec![
        NpcState { template_id: NPC_GHI_DANH as i8, x: 252, y: 339, status: 14 },
        NpcState { template_id: NPC_GHI_DANH as i8, x: 492, y: 339, status: 14 },
    ];
    st
}

#[test]
fn schedule_menu_and_server_text_rules_match_spec() {
    assert!(is_slot_hour(0, 8) && is_slot_hour(0, 14) && !is_slot_hour(0, 12));
    assert!(is_slot_hour(4, 12) && is_slot_hour(4, 17) && is_slot_hour(4, 22) && is_slot_hour(4, 23));

    let clk = WallClock { year: 2026, month: 12, day: 21, hour: 22, minute: 10, second: 0 };
    assert!(in_time_window(clk, true, 21, 0, 23, 30));
    assert!(!in_time_window(clk, true, 8, 0, 18, 0));
    assert!(in_time_window(clk, true, 21, 0, 6, 0)); // cross-midnight

    let opts = vec!["Thông tin".into(), "Đăng kí".into(), "Giải Siêu hạng".into()];
    assert_eq!(find_dhvt_menu_index(&opts, 4), Some(1));
    let opts2 = vec!["Giải Nhi đồng".into(), "Giải Ngoại hạng (2000 vàng)".into()];
    assert_eq!(find_dhvt_menu_index(&opts2, 4), Some(1));

    assert_eq!(
        classify_server_text("Trận đấu bắt đầu!", true, "HeroTest"),
        DhvtTextSignal::MatchStarted
    );
    assert_eq!(
        classify_server_text("Trận đấu sẽ bắt đầu sau 3 giây nữa", true, "HeroTest"),
        DhvtTextSignal::None
    );
    assert!(is_exhausted_win_for_me("doithukietsuc,herotestdathang", "HeroTest"));
    assert!(!is_exhausted_win_for_me("doithukietsuc,otherplayerdathang", "HeroTest"));
    assert_eq!(
        classify_server_text("Đối thủ kiệt sức, HeroTest đã thắng", true, "HeroTest"),
        DhvtTextSignal::RoundWin
    );
    assert_eq!(
        classify_server_text("Đối thủ kiệt sức, Enemy đã thắng", true, "HeroTest"),
        DhvtTextSignal::None
    );
    assert_eq!(
        classify_server_text("Đăng ký thành công giải Ngoại hạng", false, "HeroTest"),
        DhvtTextSignal::RegisteredOk
    );
    assert_eq!(
        classify_server_text("Bạn đã vô địch giải gần đây, vui lòng đợi ngày mai", false, "HeroTest"),
        DhvtTextSignal::ChampionToday
    );
    assert!(is_task20_dhvt_finished(true, 20, 2));
    assert!(is_task20_dhvt_finished(true, 21, 0));
    assert!(!is_task20_dhvt_finished(true, 20, 1));
}

#[test]
fn ipc_dhvt_sig_is_deterministic_16_hex() {
    let s1 = compute_session_sig("acc_001");
    let s2 = compute_session_sig("acc_001");
    assert_eq!(s1.len(), 16);
    assert_eq!(s1, s2);
    assert_ne!(s1, compute_session_sig("acc_002"));
}

#[test]
fn dst_register_wait_fight_and_win_round_as_fighter() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_DHVT);
    let mut profile = DhvtProfile::default();
    profile.settings.tournament_type = 4; // Ngoại hạng
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    // 1. 22:05 -> mở NPC 23 đăng ký
    let clk_reg = WallClock { year: 2026, month: 12, day: 21, hour: 22, minute: 5, second: 0 };
    fsm.tick_with_clock(&mut st, &world, &graph, clk_reg, 1000, &mut pkts);
    assert_eq!(fsm.fsm_state, "RegisterNpc23");
    assert!(pkts.iter().any(|p| p.cmd == 33), "must send open_menu(23)");

    // Server trả menu NPC 23 -> chọn Đăng kí
    st.menu = Some(MenuState {
        npc_id: NPC_GHI_DANH,
        chat: String::new(),
        options: vec!["Thông tin".into(), "Đăng kí giải Ngoại hạng".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_reg, 2000, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == 32), "must send confirm_menu");

    // Server xác nhận đăng ký thành công
    fsm.on_server_text_with_clock("Đăng ký thành công giải Ngoại hạng", &st, clk_reg, 2500);
    assert_eq!(fsm.registered_slot, clk_reg.slot_key(4));

    // 2. 22:26 -> tập kết chờ lên đài
    let clk_wait = WallClock { year: 2026, month: 12, day: 21, hour: 22, minute: 26, second: 0 };
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_wait, 10_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "WaitSummon");

    // 3. 22:30 -> lên đài Map 51 ở y=380 -> phải dịch y=312 và chờ "Trận đấu bắt đầu"
    let clk_ring = WallClock { year: 2026, month: 12, day: 21, hour: 22, minute: 30, second: 5 };
    st.map_id = MAP_RING;
    st.cy = 380;
    st.others.push(OtherCharState {
        char_id: 2002,
        clan_id: -1,
        name: "EnemyOne".into(),
        gender: 0,
        type_pk: 3,
        hp: 20_000,
        max_hp: 20_000,
        x: 280,
        y: RING_Y,
        is_die: false,
    });
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_ring, 20_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "OnRingWaitStart");
    assert!(pkts.iter().all(|p| p.cmd != -60), "must not attack before MatchStarted");

    // Server báo "Trận đấu bắt đầu" -> bật Khiên (19) rồi đánh attack_char (-60)
    st.cy = RING_Y;
    fsm.tick_with_clock(&mut st, &world, &graph, clk_ring, 21_500, &mut pkts);
    fsm.on_server_text_with_clock("Trận đấu bắt đầu", &st, clk_ring, 22_000);
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_ring, 22_500, &mut pkts);
    assert_eq!(fsm.fsm_state, "OnRingFight");
    assert!(pkts.iter().any(|p| p.cmd == -45), "fighter should cast Khiên (-45)");

    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_ring, 23_200, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == -60), "fighter must send attack_char (-60)");

    // Server báo thắng
    fsm.on_server_text_with_clock("Đối thủ kiệt sức, HeroTest đã thắng", &st, clk_ring, 24_000);
    assert_eq!(fsm.wins, 1);
}

#[test]
fn dst_feeder_stands_still_on_ring_and_task20_done_stops_cleanly() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_RING);
    st.cy = RING_Y;
    st.task.task_id = 20;
    st.task.index = 1;
    st.others.push(OtherCharState {
        char_id: 2002,
        clan_id: -1,
        name: "FighterMate".into(),
        gender: 1,
        type_pk: 3,
        hp: 40_000,
        max_hp: 40_000,
        x: 270,
        y: RING_Y,
        is_die: false,
    });

    let mut profile = DhvtProfile::default();
    profile.dhvt_role = "feeder".into();
    profile.settings.stop_on_task20_done = true;
    let mut fsm = BotFsm::new(profile);
    let clk = WallClock { year: 2026, month: 12, day: 21, hour: 22, minute: 31, second: 0 };
    let mut pkts = Vec::new();

    fsm.tick_with_clock(&mut st, &world, &graph, clk, 1000, &mut pkts);
    fsm.on_server_text_with_clock("Trận đấu bắt đầu", &st, clk, 2000);
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 5000, &mut pkts);
    assert_eq!(fsm.fsm_state, "OnRingFeeder");
    assert!(pkts.is_empty(), "feeder must never cast skills or attack on ring");

    // Hoàn tất NV 20 -> task index chuyển sang 2
    st.map_id = MAP_DHVT;
    st.task.index = 2;
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 6000, &mut pkts);
    assert!(fsm.target_reached);
    assert!(fsm.outbound.iter().any(|m| matches!(m, OutboundMsg::AccountDone { reason, .. } if reason == "task20_done")));
}

#[test]
fn dst_captcha_pauses_dhvt_and_35s_stuck_triggers_reconnect() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_DHVT);
    st.captcha_seq = 1;
    st.captcha = Some(crate::state::CaptchaState {
        seq: 1,
        png_bytes: vec![0x89, b'P', b'N', b'G'],
        challenge: "13579".into(),
    });
    let mut fsm = BotFsm::new(DhvtProfile::default());
    let clk = WallClock { year: 2026, month: 12, day: 21, hour: 22, minute: 5, second: 0 };
    let mut pkts = Vec::new();

    fsm.tick_with_clock(&mut st, &world, &graph, clk, 1000, &mut pkts);
    assert_eq!(fsm.fsm_state, "Captcha");
    assert!(fsm.force_reconnect_reason.is_none());

    fsm.tick_with_clock(&mut st, &world, &graph, clk, 1000 + CAPTCHA_MAX_STUCK_MS, &mut pkts);
    assert!(fsm.force_reconnect_reason.is_some());
}

#[test]
fn captcha_contract_json_and_retry_gate_match_csharp_1_to_1() {
    let prof: DhvtProfile = serde_json::from_str(r#"{"dhvt_role":"fighter","settings":{"captcha_auto_solve":false}}"#).unwrap();
    assert!(!prof.settings.auto_captcha, "must deserialize Go captcha_auto_solve field");
    let prof_alias: DhvtProfile = serde_json::from_str(r#"{"settings":{"auto_captcha":false}}"#).unwrap();
    assert!(!prof_alias.settings.auto_captcha, "must preserve auto_captcha alias");

    // Sau khi nhận đáp án: không retry sớm trước 4.5s, retry sau 4.5s
    assert!(!should_retry_captcha(true, 0, 0, 5_000, 1_000, 4_000, 0));
    assert!(should_retry_captcha(true, 0, 0, 8_600, 1_000, 4_000, 0));
    // Không có đáp án: chờ 7s mới retry
    assert!(!should_retry_captcha(true, 0, 0, 7_500, 1_000, 0, 0));
    assert!(should_retry_captcha(true, 0, 0, 8_100, 1_000, 0, 0));
    // Fatal backoff 15s + trần 4 lần
    assert!(!should_retry_captcha(true, 0, 0, 10_000, 1_000, 0, 15_000));
    assert!(!should_retry_captcha(true, 0, 4, 20_000, 1_000, 0, 0));
    assert!(is_fatal_captcha_error("HTTP 403: Key hết lượt"));
}

#[test]
fn utc7_vietnam_clock_conversion_matches_server_time() {
    // 2026-12-21T16:11:00Z = 00:11:00 UTC+8 (máy bố) = 23:11:00 UTC+7 (server NRO VN)
    let clk = wall_clock_from_unix_vn(1_797_869_460);
    assert_eq!((clk.year, clk.month, clk.day, clk.hour, clk.minute, clk.second), (2026, 12, 21, 23, 11, 0));
    assert!(is_slot_hour(4, clk.hour), "23h VN must be active Ngoại hạng slot");
}

#[test]
fn dst_anti_mkn_keepalive_and_namek_self_heal_on_map52() {
    let world = dummy_world();
    {
        let mut m = world.meta.write().unwrap();
        m.skills.insert(
            107,
            SkillMeta {
                skill_id: 107,
                template_id: 7,
                name: "Trị thương".into(),
                skill_type: 2,
                mana_use_type: 0,
                mana_use: 10,
                cooldown_ms: 4_000,
                dx: 100,
                dy: 100,
                max_fight: 1,
                damage: 0,
            },
        );
    }
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_DHVT);
    st.gender = 1; // Namek
    st.skill_ids.push(107);
    st.hp = 30_000; // 60% HP <= 85%
    let mut fsm = BotFsm::new(DhvtProfile::default());
    let clk_wait = WallClock { year: 2026, month: 12, day: 21, hour: 13, minute: 0, second: 0 };
    let mut pkts = Vec::new();

    // Pha 1: chọn skill 7 (cmd 34), chưa bắn -60 cùng frame
    fsm.tick_with_clock(&mut st, &world, &graph, clk_wait, 1_000, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == 34), "Namek must select skill 7 first");
    assert!(pkts.iter().all(|p| p.cmd != -60), "must wait 450ms before sending -60");

    // Pha 2 (+500ms): bắn đúng 4 byte char_id trên cmd -60 (không kèm byte cdir)
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_wait, 1_500, &mut pkts);
    let heal_pkt = pkts.iter().find(|p| p.cmd == -60).expect("Namek must emit cmd -60 self-heal");
    assert_eq!(heal_pkt.data.len(), 4, "TeaMobi v250 Namek self-heal payload must be exact 4 bytes");

    // Sau khi đầy máu, đứng im Map 52 đủ 25s phải nhích Anti-MKN (cmd -7)
    st.hp = st.hp_max;
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_wait, 10_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "WaitSchedule");
    assert!(pkts.iter().all(|p| p.cmd != -7), "must not jitter before 25s");

    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_wait, 10_000 + ANTI_AFK_INTERVAL_MS, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == -7), "must emit char_move (-7) anti-MKN after 25s idle");
}

#[test]
fn dst_feeder_tiebreak_and_stray_menu_guard() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_DHVT);
    // Giả lập menu Ôsin [OK / Từ chối] còn sót trước khi mở NPC 23 -> phải bỏ qua, không bấm OK
    st.menu = Some(MenuState {
        npc_id: 44,
        chat: "Vào lúc 12h...".into(),
        options: vec!["OK".into(), "Từ chối".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    let mut prof = DhvtProfile::default();
    prof.dhvt_role = "feeder".into();
    let mut fsm = BotFsm::new(prof);
    let clk_reg = WallClock { year: 2026, month: 12, day: 21, hour: 23, minute: 10, second: 0 };
    let mut pkts = Vec::new();

    fsm.tick_with_clock(&mut st, &world, &graph, clk_reg, 1_000, &mut pkts);
    assert!(st.menu.is_none(), "stray Ôsin menu must be cleared");
    assert!(pkts.iter().all(|p| p.cmd != 32), "must NOT confirm stray Ôsin OK menu");

    // Kẹp (char_id=1001) gặp Kẹp (char_id=2002) trên đài Map 51:
    // Sau 8s không mất máu -> char_id nhỏ tự đánh dứt điểm
    st.map_id = MAP_RING;
    st.cy = RING_Y;
    st.others.push(OtherCharState {
        char_id: 2002,
        clan_id: -1,
        name: "OtherFeeder".into(),
        gender: 0,
        type_pk: 3,
        hp: 30_000,
        max_hp: 30_000,
        x: 270,
        y: RING_Y,
        is_die: false,
    });
    let clk_ring = WallClock { year: 2026, month: 12, day: 21, hour: 23, minute: 31, second: 0 };
    fsm.tick_with_clock(&mut st, &world, &graph, clk_ring, 2_000, &mut pkts);
    fsm.on_server_text_with_clock("Trận đấu bắt đầu", &st, clk_ring, 3_000);
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_ring, 3_000 + FEEDER_TIEBREAK_DELAY_MS + 500, &mut pkts);
    assert_eq!(fsm.fsm_state, "OnRingFight", "smaller char_id feeder must break 8s stalemate");

    // Nếu đối thủ là Acc Đánh đã đánh tụt máu mình -> Kẹp không bao giờ phản công
    let mut prof2 = DhvtProfile::default();
    prof2.dhvt_role = "feeder".into();
    let mut fsm2 = BotFsm::new(prof2);
    let mut st2 = make_inworld_state(MAP_RING);
    st2.cy = RING_Y;
    st2.others = st.others.clone();
    fsm2.tick_with_clock(&mut st2, &world, &graph, clk_ring, 2_000, &mut pkts);
    fsm2.on_server_text_with_clock("Trận đấu bắt đầu", &st2, clk_ring, 3_000);
    st2.hp = 40_000; // đã trúng đòn từ Acc Đánh
    pkts.clear();
    fsm2.tick_with_clock(&mut st2, &world, &graph, clk_ring, 30_000, &mut pkts);
    assert_eq!(fsm2.fsm_state, "OnRingFeeder", "damaged feeder must stay passive for fighter");
    assert!(pkts.is_empty());
}
