use std::sync::Arc;
use std::time::{Duration, Instant};

use tokio::sync::oneshot;
use tokio::time::sleep;

use crate::bot::fsm::BotFsm;
use crate::bot::profile::DhvtProfile;
use crate::ipc::HubBridge;
use crate::proto::{rx, tx};
use crate::proxy::random_session_id;
use crate::session_conn::{
    adaptive_telemetry_interval, apply_server_cmd, connect_backoff_duration, wait_login_slot,
    wait_world_warmup, ActiveSessionGuard, LiveConn, SessionConfig, SessionOutcome,
};
use crate::state::{ScreenPhase, SessionState};
use crate::text::fold_vi;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;

async fn sleep_or_stop(dur: Duration, stop_rx: &mut Option<oneshot::Receiver<()>>) -> bool {
    if let Some(rx_s) = stop_rx.as_mut() {
        tokio::select! {
            _ = sleep(dur) => false,
            _ = rx_s => true,
        }
    } else {
        sleep(dur).await;
        false
    }
}

pub async fn run_dhvt_session(
    cfg: &SessionConfig,
    world: Arc<SharedWorld>,
    graph: Arc<MapGraph>,
    initial_profile: DhvtProfile,
    mut stop_rx: Option<oneshot::Receiver<()>>,
) -> SessionOutcome {
    let (_guard, active_idx) = ActiveSessionGuard::acquire();
    if active_idx > 1 && !wait_world_warmup(&world, &mut stop_rx).await {
        return SessionOutcome::StoppedByControl;
    }

    let mut hub = if cfg.hub_port > 0 {
        Some(HubBridge::connect(
            cfg.hub_port,
            cfg.account_id.clone(),
            cfg.cred.username.clone(),
            cfg.active_proxy_label.clone(),
        ))
    } else {
        None
    };

    let mut fsm = BotFsm::new(initial_profile);
    let started = Instant::now();
    let mut streak = 0u32;
    let mut cmd122_streak = 0u32;
    let mut sticky_sid = String::new();

    loop {
        if let Some(rx_s) = stop_rx.as_mut() {
            if rx_s.try_recv().is_ok() {
                return SessionOutcome::StoppedByControl;
            }
        }
        if cfg.max_secs > 0 && started.elapsed().as_secs() >= cfg.max_secs {
            return SessionOutcome::StoppedByControl;
        }

        let proxy = if sticky_sid.is_empty() {
            cfg.base_proxy.clone()
        } else {
            cfg.base_proxy.with_session_id(&sticky_sid)
        };
        if let Some(h) = hub.as_mut() {
            if !sticky_sid.is_empty() {
                h.set_active_proxy(proxy.masked_label());
            }
        }
        if !wait_login_slot(&proxy.login_gate_key(), Duration::from_secs(6), &mut stop_rx).await {
            return SessionOutcome::StoppedByControl;
        }
        let conn_res = if let Some(rx_s) = stop_rx.as_mut() {
            tokio::select! {
                r = LiveConn::connect_and_handshake(&proxy, &cfg.server, &world.info_blob) => Some(r),
                _ = rx_s => None,
            }
        } else {
            Some(LiveConn::connect_and_handshake(&proxy, &cfg.server, &world.info_blob).await)
        };
        let Some(conn_res) = conn_res else {
            return SessionOutcome::StoppedByControl;
        };
        let mut conn = match conn_res {
            Ok(c) => {
                streak = 0;
                c
            }
            Err(e) => {
                streak += 1;
                if cfg.base_proxy.is_sticky_template() {
                    sticky_sid = random_session_id();
                }
                fsm.fsm_state = "Reconnect".into();
                fsm.status_text = format!("Lỗi kết nối: {}", e);
                if let Some(h) = hub.as_ref() {
                    h.send_event("login_status", &fsm.status_text);
                }
                if sleep_or_stop(connect_backoff_duration(streak), &mut stop_rx).await {
                    return SessionOutcome::StoppedByControl;
                }
                continue;
            }
        };

        let mut st = SessionState::default();
        st.phase = ScreenPhase::LoggingIn;
        if conn.send(&tx::login(&cfg.cred.username, &cfg.cred.password)).await.is_err() {
            conn.shutdown().await;
            streak += 1;
            if sleep_or_stop(connect_backoff_duration(streak), &mut stop_rx).await {
                return SessionOutcome::StoppedByControl;
            }
            continue;
        }

        let mut login_started = Instant::now();
        let mut relogin_at: Option<Instant> = None;
        let mut loading_map_since: Option<Instant> = None;
        let mut last_tick = Instant::now();
        let mut last_tele = Instant::now();
        let mut last_map = u16::MAX;
        let mut last_zone = i8::MIN;
        let mut fatal_err: Option<String> = None;
        let mut retry_wait_secs: Option<u64> = None;

        loop {
            if let Some(rx_s) = stop_rx.as_mut() {
                if rx_s.try_recv().is_ok() {
                    conn.shutdown().await;
                    return SessionOutcome::StoppedByControl;
                }
            }
            if cfg.max_secs > 0 && started.elapsed().as_secs() >= cfg.max_secs {
                conn.shutdown().await;
                return SessionOutcome::StoppedByControl;
            }

            let now_ms = started.elapsed().as_millis() as i64;

            if !st.has_entered_world() {
                loading_map_since = None;
                if let Some(at) = relogin_at {
                    let now_inst = Instant::now();
                    if now_inst >= at {
                        relogin_at = None;
                        login_started = now_inst;
                        st.phase = ScreenPhase::LoggingIn;
                        fsm.fsm_state = "WaitWorld".into();
                        fsm.status_text = "Đang gửi lại đăng nhập...".into();
                        if conn.send(&tx::login(&cfg.cred.username, &cfg.cred.password)).await.is_err() {
                            break;
                        }
                    } else {
                        let rem_s = ((at.saturating_duration_since(now_inst).as_millis() + 999) / 1000).max(1);
                        fsm.fsm_state = "Cooldown".into();
                        fsm.status_text = format!("Chờ server {}s rồi đăng nhập lại...", rem_s);
                    }
                } else if login_started.elapsed() >= Duration::from_secs(20) {
                    fsm.fsm_state = "Reconnect".into();
                    fsm.status_text = "Quá thời gian vào game — kết nối lại".into();
                    if let Some(h) = hub.as_ref() {
                        h.send_telemetry(&st, &fsm);
                    }
                    break;
                }
            } else if st.is_loading_map {
                relogin_at = None;
                let since = *loading_map_since.get_or_insert_with(Instant::now);
                if since.elapsed() >= Duration::from_secs(15) {
                    fsm.fsm_state = "Reconnect".into();
                    fsm.status_text = "Kẹt tải bản đồ quá 15s — kết nối lại".into();
                    if let Some(h) = hub.as_ref() {
                        h.send_telemetry(&st, &fsm);
                    }
                    break;
                }
            } else {
                relogin_at = None;
                loading_map_since = None;
            }

            let recv_ms = if st.in_world() { 10 } else { 35 };
            match conn.recv_timeout(Duration::from_millis(recv_ms)).await {
                Ok(Some(pkt)) => {
                    let replies = rx::handle_packet(&pkt, &mut st, &world, now_ms);
                    if !replies.is_empty() && conn.send_all(&replies).await.is_err() {
                        break;
                    }
                    if let Some(secs) = st.login_delay_secs.take() {
                        if !st.has_entered_world() {
                            cmd122_streak = cmd122_streak.saturating_add(1);
                            if cmd122_streak >= 3 && cfg.base_proxy.is_sticky_template() {
                                sticky_sid = random_session_id();
                            }
                            // Giữ nguyên socket theo LoginScr.cs:492 (Super 3 gắn timer cmd=122 trên chính phiên TCP hiện tại;
                            // đóng socket sớm khiến server reset lại vòng 5s->24s). Nếu server tự đóng TCP (EOF) thì giữ nguyên thời gian còn lại.
                            let wait_s = secs.clamp(1, 180) + 1;
                            let jitter_ms = if active_idx > 1 {
                                rand::Rng::gen_range(&mut rand::thread_rng(), 300..1500u64)
                            } else {
                                0
                            };
                            relogin_at = Some(
                                Instant::now()
                                    + Duration::from_secs(wait_s)
                                    + Duration::from_millis(jitter_ms),
                            );
                            fsm.fsm_state = "Cooldown".into();
                            fsm.status_text = format!("Chờ server {}s rồi đăng nhập lại...", secs);
                            if let Some(h) = hub.as_ref() {
                                h.send_telemetry(&st, &fsm);
                            }
                        }
                    }
                    if st.in_world() && world.has_tile_sets() && st.tile_types.iter().all(|&t| t == 0) {
                        if let Some(ref grid) = st.map_grid {
                            st.tile_types = world.build_tile_types(st.tile_id, grid);
                        }
                    }
                    if st.phase == ScreenPhase::ChooseChar && !st.choose_chars.is_empty() {
                        let pid = st.choose_chars[0].0;
                        let _ = conn.send(&tx::finish_update_char(pid)).await;
                        st.phase = ScreenPhase::SyncingStatic;
                    }
                    if st.phase == ScreenPhase::RegisterKyc {
                        let _ = conn.send(&tx::kyc_char_info()).await;
                        st.phase = ScreenPhase::SyncingStatic;
                    }
                    while let Some(sys_msg) = st.pending_maint_queue.pop() {
                        fsm.report_maintenance_if_detected(&sys_msg);
                    }
                    while let Some(info_msg) = st.pending_info_queue.pop() {
                        fsm.on_server_text(&info_msg, &st, now_ms);
                    }
                    if let Some(dlg) = st.pending_dialog_queue.pop() {
                        fsm.on_server_text(&dlg, &st, now_ms);
                        let f = fold_vi(&dlg);
                        if crate::bot::rules::is_fatal_auth_dialog(&dlg) {
                            fatal_err = Some(dlg);
                            break;
                        }
                        if !st.has_entered_world() {
                            let short: String = dlg.chars().take(100).collect();
                            if let Some(h) = hub.as_ref() {
                                h.send_event("login_status", &short);
                            }
                            if f.contains("vuilongdoi")
                                || f.contains("vuilongcho")
                                || f.contains("dangdangnhap")
                                || f.contains("thulai")
                                || f.contains("baotri")
                                || f.contains("quatai")
                                || f.contains("khongthe")
                            {
                                let secs = crate::text::extract_first_number(&dlg)
                                    .map(|n| n.clamp(2, 60) as u64)
                                    .unwrap_or(6);
                                fsm.fsm_state = "Cooldown".into();
                                fsm.status_text = format!("Chờ server {}s · {}", secs, short);
                                if let Some(h) = hub.as_ref() {
                                    h.flush_outbound(&st, &mut fsm);
                                    h.send_telemetry(&st, &fsm);
                                }
                                retry_wait_secs = Some(secs + 1);
                                break;
                            }
                        } else if f.contains("dangnhap") || f.contains("taikhoan") || f.contains("ngatketnoi") || f.contains("baotri") {
                            let short: String = dlg.chars().take(120).collect();
                            if let Some(h) = hub.as_ref() {
                                h.send_event("login_status", &short);
                            }
                        }
                    }
                    if st.in_world() && (st.map_id != last_map || st.zone_id != last_zone) {
                        cmd122_streak = 0;
                        last_map = st.map_id;
                        last_zone = st.zone_id;
                        fsm.on_map_loaded(st.map_id, st.zone_id, now_ms);
                    }
                }
                Ok(None) => {}
                Err(_) => {
                    if retry_wait_secs.is_none() {
                        if let Some(at) = relogin_at {
                            let rem_ms = at.saturating_duration_since(Instant::now()).as_millis() as u64;
                            if rem_ms > 0 {
                                retry_wait_secs = Some((rem_ms + 999) / 1000);
                            }
                        }
                    }
                    break;
                }
            }

            let mut out_pkts = Vec::new();
            if let Some(h) = hub.as_mut() {
                while let Some(cmd) = h.try_recv() {
                    if apply_server_cmd(cmd, &mut fsm, now_ms, &mut out_pkts) {
                        conn.shutdown().await;
                        return SessionOutcome::StoppedByControl;
                    }
                }
            }

            let tick_ms = if st.in_world() { 12 } else { 50 };
            if relogin_at.is_none() && last_tick.elapsed() >= Duration::from_millis(tick_ms) {
                last_tick = Instant::now();
                fsm.tick(&mut st, &world, &graph, now_ms, &mut out_pkts);
            }

            if let Some(reconn) = fsm.force_reconnect_reason.take() {
                if let Some(h) = hub.as_ref() {
                    h.send_event("stuck", &reconn);
                    h.send_telemetry(&st, &fsm);
                }
                break;
            }

            if !out_pkts.is_empty() && conn.send_all(&out_pkts).await.is_err() {
                break;
            }

            if let Some(h) = hub.as_ref() {
                h.flush_outbound(&st, &mut fsm);
                if last_tele.elapsed() >= adaptive_telemetry_interval() {
                    last_tele = Instant::now();
                    h.send_telemetry(&st, &fsm);
                }
            }

            if fsm.target_reached && fsm.profile.settings.auto_stop_when_done {
                let msg = fsm.status_text.clone();
                if let Some(h) = hub.as_ref() {
                    h.flush_outbound(&st, &mut fsm);
                    h.send_telemetry(&st, &fsm);
                }
                sleep(Duration::from_millis(250)).await;
                conn.shutdown().await;
                return SessionOutcome::Completed(msg);
            }
        }

        conn.shutdown().await;

        if let Some(err_msg) = fatal_err {
            if let Some(h) = hub.as_ref() {
                h.send_event("fatal_error", &err_msg);
            }
            sleep(Duration::from_millis(150)).await;
            return SessionOutcome::FatalAuth(err_msg);
        }

        let wait_dur = if let Some(s) = retry_wait_secs {
            fsm.fsm_state = "Cooldown".into();
            fsm.status_text = format!("Chờ server {}s rồi kết nối lại...", s);
            Duration::from_secs(s)
        } else {
            streak += 1;
            let d = connect_backoff_duration(streak);
            fsm.fsm_state = "Reconnect".into();
            fsm.status_text = format!("Mất kết nối — thử lại sau {}s...", d.as_secs().max(1));
            d
        };
        if let Some(h) = hub.as_ref() {
            h.send_telemetry(&st, &fsm);
        }
        if sleep_or_stop(wait_dur, &mut stop_rx).await {
            return SessionOutcome::StoppedByControl;
        }
    }
}
