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

#[test]
fn parse_tile_set_keeps_36_valid_sets_when_header_claims_37() {
    use crate::proto::codec::{Packet, Writer};
    use crate::proto::rx::handle_packet;

    let mut w = Writer::with_capacity(512);
    w.write_u8(37); // TeaMobi v250 header claims 37 sets
    for _ in 0..36 {
        w.write_u8(1); // 1 rule per set
        w.write_i32(2); // T_TOP = 2
        w.write_u8(2); // 2 tile indices
        w.write_u8(1);
        w.write_u8(2);
    }
    // Byte stream ends cleanly after set 35 (0 bytes for set 36), identical to live Super 3 capture (1670B)
    let pkt = Packet { cmd: -82, data: w.into_bytes() };
    let world = SharedWorld::load(std::path::Path::new("."));
    let mut st = SessionState::default();
    let _ = handle_packet(&pkt, &mut st, &world, 100);
    assert!(world.has_tile_sets(), "must retain all 36 parsed tile sets instead of discarding on EOF at set 36");
    assert_eq!(world.tile_sets.read().unwrap().sets.len(), 36);
}

#[test]
fn rx_cmd122_sets_login_delay_and_cmd32_chat_feeds_info_queue() {
    use crate::proto::codec::{Packet, Writer};
    use crate::proto::rx::handle_packet;

    let world = dummy_world();
    let mut st = SessionState::default();

    // cmd = 122 (LOGIN_DE = 5s)
    let mut w122 = Writer::with_capacity(4);
    w122.write_i16(5);
    let _ = handle_packet(&Packet { cmd: 122, data: w122.into_bytes() }, &mut st, &world, 100);
    assert_eq!(st.login_delay_secs, Some(5));

    // cmd = 32 (NPC menu with chat notice)
    let mut w32 = Writer::with_capacity(64);
    w32.write_i16(NPC_GHI_DANH);
    w32.write_utf("Đã hết hạn đăng ký thi đấu");
    w32.write_u8(1);
    w32.write_utf("Đóng");
    let _ = handle_packet(&Packet { cmd: 32, data: w32.into_bytes() }, &mut st, &world, 200);
    assert!(st.pending_info_queue.iter().any(|s| s.contains("hết hạn đăng ký")));
}

#[test]
fn dst_transport_pending_sends_transport_now_and_never_deadlocks() {
    use crate::proto::codec::{Packet, Writer};
    use crate::proto::rx::handle_packet;

    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(24); // Trạm tàu Trái Đất -> bay sang Xayda (26)
    let mut fsm = BotFsm::new(DhvtProfile::default());
    let clk = WallClock { year: 2026, month: 12, day: 23, hour: 10, minute: 5, second: 0 };

    // Server gửi cmd=-105 (type=1 tàu vũ trụ nhanh, 600ms)
    let mut w105 = Writer::with_capacity(4);
    w105.write_i16(5);
    w105.write_i8(1);
    let _ = handle_packet(&Packet { cmd: -105, data: w105.into_bytes() }, &mut st, &world, 1000);
    assert!(st.transport_pending);

    let mut pkts = Vec::new();
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 1200, &mut pkts);
    assert_eq!(fsm.fsm_state, "Transport");
    assert!(pkts.is_empty(), "must wait until transport_ready_at_ms");

    fsm.tick_with_clock(&mut st, &world, &graph, clk, 1700, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == -105), "must emit tx::transport_now() (-105) to complete spaceship trip");
    assert!(st.transport_sent);

    // Fallback timeout clears transport_pending if server drops -24
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 20_000, &mut pkts);
    assert!(!st.transport_pending, "transport_pending must auto-expire to prevent infinite deadlock");
}

#[test]
fn dst_xmap_goto_preserves_probe_mode_and_resets_when_stuck() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(15); // Đồi hoang -> Map 52
    st.map_entered_ms = 0;
    let mut prof: DhvtProfile = serde_json::from_str(r#"{"settings":{"check_lag_sec":30}}"#).unwrap();
    assert_eq!(prof.settings.stuck_timeout_sec, 30, "must honor Go check_lag_sec alias");
    prof.settings.go_map52_early = true;

    let mut fsm = BotFsm::new(prof);
    let clk = WallClock { year: 2026, month: 12, day: 23, hour: 10, minute: 5, second: 0 };
    let mut pkts = Vec::new();

    // Tick 1 at t=1000 starts TravelMap52
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 1_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "TravelMap52");

    // Stuck > 30s on same Map 15 -> 1st reset emits stuck event + zone switch (cmd=21) without reconnect
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 32_000, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == 21), "1st Xmap stuck reset must request zone switch");
    assert!(fsm.force_reconnect_reason.is_none());

    // Stuck another 30s on same Map 15 -> 2nd reset triggers clean reconnect
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk, 63_000, &mut pkts);
    assert!(fsm.force_reconnect_reason.is_some(), "2nd consecutive Xmap stuck must trigger clean reconnect");
}

#[test]
fn dst_map52_stand_near_npc23_snaps_to_floor_not_underground_y339() {
    use crate::world::shared::{MapGrid, T_TOP};

    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_DHVT);
    // 40x20 grid (960x480px) with solid floor T_TOP at row 14 (y = 336)
    let tmw = 40u16;
    let tmh = 20u16;
    let mut types = vec![0i32; (tmw * tmh) as usize];
    for x in 0..tmw as usize {
        types[14 * tmw as usize + x] = T_TOP;
    }
    st.map_grid = Some(Arc::new(MapGrid { tmw, tmh, maps: vec![0; (tmw * tmh) as usize] }));
    st.tile_types = types;
    st.cx = 560;
    st.cy = 336;
    // NPC 23 stored at ny + 3 = 339 (3px underground)
    st.npcs = vec![NpcState { template_id: NPC_GHI_DANH as i8, x: 492, y: 339, status: 14 }];

    let mut fsm = BotFsm::new(DhvtProfile::default());
    let clk_wait = WallClock { year: 2026, month: 12, day: 23, hour: 10, minute: 5, second: 0 };
    let mut pkts = Vec::new();
    fsm.tick_with_clock(&mut st, &world, &graph, clk_wait, 1_000, &mut pkts);
    assert_eq!(st.cy, 336, "approaching NPC 23 on Map 52 must snap to floor y=336, never underground y=339");
}

#[test]
fn dst_multi_tournament_registers_all_selected_and_handles_gem_fail_and_per_type_champion() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(MAP_DHVT);
    // Chọn 3 giải: Nhi đồng (0: 8,14,18), Siêu cấp 1 (1: 9,13,19), Ngoại hạng (4: 12,17,22,23)
    let prof: DhvtProfile = serde_json::from_str(
        r#"{"settings":{"tournament_type":4,"tournament_types":[4,0,1,1,9]}}"#,
    )
    .unwrap();
    assert_eq!(prof.selected_types(), vec![0, 1, 4]);

    let mut fsm = BotFsm::new(prof);
    let mut pkts = Vec::new();

    // 1. 13:05 VN -> khung Siêu cấp 1 (type=1): mở NPC 23 và chọn đúng giải Siêu cấp 1
    let clk13 = WallClock { year: 2026, month: 12, day: 23, hour: 13, minute: 5, second: 0 };
    fsm.tick_with_clock(&mut st, &world, &graph, clk13, 1_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "RegisterNpc23");
    st.menu = Some(MenuState {
        npc_id: NPC_GHI_DANH,
        chat: String::new(),
        options: vec!["Giải Nhi đồng (2 ngọc)".into(), "Giải Siêu cấp 1 (4 ngọc)".into(), "Giải Ngoại hạng (2000 vàng)".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk13, 2_000, &mut pkts);
    // Phải chọn option index 1 (Siêu cấp 1), không được chọn Ngoại hạng
    assert!(
        pkts.iter().any(|p| p.cmd == 32 && p.data.last() == Some(&1)),
        "13:05 must pick Siêu cấp 1 (index 1)"
    );

    // Nếu đã vô địch Siêu cấp 1 hôm nay -> KHÔNG được khóa Nhi đồng (14:00) hay Ngoại hạng (17:00)!
    fsm.on_server_text_with_clock("Bạn đã vô địch giải gần đây", &st, clk13, 2_500);
    assert!(!fsm.is_all_selected_champion(&clk13.day_key()));
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk13, 3_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "WaitNextSlot");
    assert!(fsm.status_text.contains("Nhi đồng") && fsm.status_text.contains("14:00"), "status={}", fsm.status_text);

    // 2. 14:05 VN -> khung Nhi đồng (type=0): vẫn mở NPC 23 đăng ký bình thường!
    let clk14 = WallClock { year: 2026, month: 12, day: 23, hour: 14, minute: 5, second: 0 };
    st.menu = None;
    pkts.clear();
    fsm.tick_with_clock(&mut st, &world, &graph, clk14, 10_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "RegisterNpc23");
    assert!(pkts.iter().any(|p| p.cmd == 33), "14:05 must still open NPC 23 for Nhi đồng");

    // 3. Thiếu ngọc khi đăng ký giải tốn ngọc -> RegisterFailed sạch sẽ, không spam menu
    assert_eq!(
        classify_server_text("Bạn không đủ ngọc để đăng ký giải này", false, "HeroTest"),
        DhvtTextSignal::RegisterFailed
    );

    // 4. Thông báo NPC 23 "[Bạn chỉ có thể tham gia giải Ngoại hạng và Siêu hạng]":
    //    - Đang đăng ký Siêu cấp 1 (type=1) -> phải chặn RegisterFailed ngay!
    //    - Đang đăng ký Ngoại hạng (type=4) -> KHÔNG được chặn (trả None để tiếp tục bấm Đăng kí)!
    use crate::bot::rules::classify_server_text_for_type;
    let eligible_msg = "Chào mừng tới ĐHVT |7|[Bạn chỉ có thể tham gia giải Ngoại hạng và Siêu hạng]";
    assert_eq!(
        classify_server_text_for_type(eligible_msg, false, "HeroTest", Some(1)),
        DhvtTextSignal::RegisterFailed
    );
    assert_eq!(
        classify_server_text_for_type(eligible_msg, false, "HeroTest", Some(4)),
        DhvtTextSignal::None
    );
}

#[test]
fn dst_auto_schedule_pre_wake_champion_sync_and_slot_closed_event() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = make_inworld_state(15); // Đồi hoang (ngoài Map 52)

    // 1. go_map52_early=false nhưng auto_schedule_enabled=true, wake_before_min=2 -> 21:58 phải Xmap ra Map 52 ngay!
    let prof: DhvtProfile = serde_json::from_str(
        r#"{"dhvt_role":"fighter","champion_days":{"1":"2026-12-24"},"settings":{"tournament_types":[1,4],"go_map52_early":false,"auto_schedule_enabled":true,"wake_before_min":2}}"#,
    )
    .unwrap();
    let mut fsm = BotFsm::new(prof);
    let mut pkts = Vec::new();
    let clk_pre = WallClock { year: 2026, month: 12, day: 24, hour: 21, minute: 58, second: 0 };
    fsm.tick_with_clock(&mut st, &world, &graph, clk_pre, 1_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "TravelMap52", "pre-wake at 21:58 must immediately Xmap to Map 52");

    // 2. Đã đồng bộ champion_days["1"]="2026-12-24" từ Go -> 13:05 khung Siêu cấp 1 bị bỏ qua, không mở NPC 23
    let mut st52 = make_inworld_state(MAP_DHVT);
    let clk_sc1 = WallClock { year: 2026, month: 12, day: 24, hour: 13, minute: 5, second: 0 };
    pkts.clear();
    fsm.tick_with_clock(&mut st52, &world, &graph, clk_sc1, 2_000, &mut pkts);
    assert_eq!(fsm.fsm_state, "WaitNextSlot");
    assert!(pkts.iter().all(|p| p.cmd != 33), "synced champion_days[1] must skip SC1");

    // 3. Quá 22:25 chưa đăng ký -> phát slot_closed ĐÚNG 1 LẦN để Go tắt acc ngủ
    let clk_late = WallClock { year: 2026, month: 12, day: 24, hour: 22, minute: 26, second: 0 };
    fsm.outbound.clear();
    fsm.tick_with_clock(&mut st52, &world, &graph, clk_late, 3_000, &mut pkts);
    fsm.tick_with_clock(&mut st52, &world, &graph, clk_late, 4_000, &mut pkts);
    let closed_cnt = fsm
        .outbound
        .iter()
        .filter(|m| matches!(m, OutboundMsg::DhvtEvent { kind, .. } if kind == "slot_closed"))
        .count();
    assert_eq!(closed_cnt, 1, "slot_closed must emit exactly once per slot");

    // 4. Phân biệt câu vô địch cá nhân vs thông báo toàn server
    assert_eq!(
        classify_server_text("Chúc mừng bạn đã vô địch giải Ngoại hạng!", false, "HeroTest"),
        DhvtTextSignal::ChampionToday
    );
    assert_eq!(
        classify_server_text("Chúc mừng Goku đã vô địch giải Ngoại hạng!", false, "HeroTest"),
        DhvtTextSignal::None
    );
    assert_eq!(
        classify_server_text("Giải đấu bị hủy vì không đủ thí sinh", false, "HeroTest"),
        DhvtTextSignal::RegisterFailed
    );

    // 5. Regression thực chiến Super 3: không bao giờ bấm nhầm "Hủy đăng ký" và không nhận "Bạn đã hủy đăng ký thành công" là RegisteredOk
    assert_eq!(
        find_dhvt_menu_index(&vec!["Thông tin".into(), "Hủy đăng ký".into(), "Đóng".into()], 4),
        None
    );
    assert_eq!(
        classify_server_text("Bạn đã hủy đăng ký thành công", false, "HeroTest"),
        DhvtTextSignal::None
    );
    let mut fsm_reg = BotFsm::new(
        serde_json::from_str::<DhvtProfile>(r#"{"registered_slot":"2026-12-23@23#4","settings":{"tournament_types":[4]}}"#).unwrap(),
    );
    assert_eq!(fsm_reg.registered_slot, "2026-12-23@23#4");
    let mut st_reg = make_inworld_state(MAP_DHVT);
    let clk23 = WallClock { year: 2026, month: 12, day: 23, hour: 23, minute: 24, second: 0 };
    pkts.clear();
    fsm_reg.tick_with_clock(&mut st_reg, &world, &graph, clk23, 5_000, &mut pkts);
    assert_eq!(fsm_reg.fsm_state, "Registered");
    assert!(pkts.iter().all(|p| p.cmd != 33), "synced registered_slot must NOT re-open NPC 23");
}
