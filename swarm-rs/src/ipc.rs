use std::time::Duration;

use serde::{Deserialize, Serialize};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::net::TcpStream;
use tokio::sync::mpsc;
use tokio::time::sleep;

use crate::bot::fsm::{BotFsm, OutboundMsg};
use crate::bot::profile::DhvtProfile;
use crate::state::SessionState;

const BRAND_TITLE: &str = "MOD X";
const BRAND_TEAM: &str = "H TEAM";
const BRAND_KEY: &str = "HX9#2026!HTEAM@MODX";

pub fn compute_session_sig(account_id: &str) -> String {
    let s = format!("{}:{}:{}:DHVT:{}", BRAND_TITLE, BRAND_TEAM, BRAND_KEY, account_id.trim());
    let mut h: u64 = 14695981039346656037u64;
    for b in s.as_bytes() {
        h ^= *b as u64;
        h = h.wrapping_mul(1099511628211u64);
    }
    format!("{:016x}", h)
}

#[derive(Debug, Clone)]
pub enum HubCommand {
    ConfigSync(DhvtProfile),
    ResetProgress,
    Pause,
    Resume,
    CaptchaAnswer(String),
    CaptchaError(String),
    Exit,
}

#[derive(Deserialize)]
struct RawServerCmd {
    cmd: String,
    #[serde(default)]
    data: serde_json::Value,
}

#[derive(Serialize)]
struct HelloMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    pid: u32,
    sig: String,
}

#[derive(Serialize)]
struct Envelope<'a, T: Serialize> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    payload: T,
}

#[derive(Serialize)]
struct TelemetryBody<'a> {
    char_id: i32,
    char_name: &'a str,
    gender: i8,
    power: i64,
    gold: i64,
    map_id: u16,
    map_name: &'a str,
    zone_id: i8,
    cx: i16,
    cy: i16,
    hp: i64,
    hp_max: i64,
    mp: i64,
    mp_max: i64,
    task_id: i16,
    task_index: i8,
    task_count: i16,
    task_sub: &'a str,
    dhvt_role: &'a str,
    tournament_type: u8,
    registered_slot: &'a str,
    round: i32,
    wins: i32,
    losses: i32,
    champion_today: bool,
    in_ring: bool,
    fsm_state: &'a str,
    status_text: &'a str,
    paused: bool,
    black_screen: bool,
    active_proxy: &'a str,
}

#[derive(Serialize)]
struct DhvtEventBody<'a> {
    char_id: i32,
    char_name: &'a str,
    kind: &'a str,
    slot: &'a str,
    tournament_type: u8,
    round: i32,
    wins: i32,
    losses: i32,
    message: &'a str,
}

#[derive(Serialize)]
struct AccountDoneBody<'a> {
    char_id: i32,
    char_name: &'a str,
    wins: i32,
    losses: i32,
    rounds: i32,
    reason: &'a str,
    message: &'a str,
}

#[derive(Serialize)]
struct EventBody<'a> {
    kind: &'a str,
    message: &'a str,
}

#[derive(Serialize)]
struct CaptchaBody<'a> {
    request_id: &'a str,
    image_b64: String,
    hint: &'a str,
}

pub struct HubBridge {
    account_id: String,
    username: String,
    active_proxy: String,
    tx_out: mpsc::UnboundedSender<String>,
    rx_in: mpsc::UnboundedReceiver<HubCommand>,
}

impl HubBridge {
    pub fn connect(port: u16, account_id: String, username: String, active_proxy: String) -> Self {
        let (tx_out, mut rx_out) = mpsc::unbounded_channel::<String>();
        let (tx_in, rx_in) = mpsc::unbounded_channel::<HubCommand>();
        let aid = account_id.clone();
        let usr = username.clone();

        tokio::spawn(async move {
            loop {
                if rx_out.is_closed() {
                    return;
                }
                let addr = format!("127.0.0.1:{}", port);
                let Ok(stream) = TcpStream::connect(&addr).await else {
                    sleep(Duration::from_secs(2)).await;
                    continue;
                };
                let _ = stream.set_nodelay(true);
                let (r_half, mut w_half) = stream.into_split();

                let hello = HelloMsg {
                    msg_type: "hello",
                    account_id: &aid,
                    username: &usr,
                    pid: std::process::id(),
                    sig: compute_session_sig(&aid),
                };
                if let Ok(mut line) = serde_json::to_string(&hello) {
                    line.push('\n');
                    if w_half.write_all(line.as_bytes()).await.is_err() {
                        sleep(Duration::from_secs(2)).await;
                        continue;
                    }
                }

                let mut lines = BufReader::new(r_half).lines();
                loop {
                    tokio::select! {
                        out_opt = rx_out.recv() => {
                            let Some(mut msg) = out_opt else { return; };
                            msg.push('\n');
                            if w_half.write_all(msg.as_bytes()).await.is_err() { break; }
                        }
                        in_res = lines.next_line() => {
                            match in_res {
                                Ok(Some(line)) => {
                                    if let Ok(raw) = serde_json::from_str::<RawServerCmd>(&line) {
                                        if let Some(cmd) = parse_hub_cmd(raw) {
                                            let _ = tx_in.send(cmd);
                                        }
                                    }
                                }
                                _ => break,
                            }
                        }
                    }
                }
                sleep(Duration::from_secs(1)).await;
            }
        });

        Self { account_id, username, active_proxy, tx_out, rx_in }
    }

    pub fn try_recv(&mut self) -> Option<HubCommand> {
        self.rx_in.try_recv().ok()
    }

    pub fn set_active_proxy(&mut self, label: String) {
        self.active_proxy = label;
    }

    fn emit<T: Serialize>(&self, msg_type: &'static str, payload: T) {
        let env = Envelope {
            msg_type,
            account_id: &self.account_id,
            username: &self.username,
            payload,
        };
        if let Ok(line) = serde_json::to_string(&env) {
            let _ = self.tx_out.send(line);
        }
    }

    pub fn send_telemetry(&self, st: &SessionState, fsm: &BotFsm) {
        let now_clk = crate::bot::rules::local_wall_clock();
        let today = now_clk.day_key();
        let body = TelemetryBody {
            char_id: st.char_id,
            char_name: &st.char_name,
            gender: st.gender,
            power: st.power,
            gold: st.xu,
            map_id: st.map_id,
            map_name: &st.map_name,
            zone_id: st.zone_id,
            cx: st.cx,
            cy: st.cy,
            hp: st.hp,
            hp_max: st.hp_max,
            mp: st.mp,
            mp_max: st.mp_max,
            task_id: st.task.task_id,
            task_index: st.task.index,
            task_count: st.task.count,
            task_sub: st.task.current_sub_name(),
            dhvt_role: &fsm.profile.dhvt_role,
            tournament_type: fsm.resolve_active_type(now_clk.hour) as u8,
            registered_slot: &fsm.registered_slot,
            round: fsm.current_round,
            wins: fsm.wins,
            losses: fsm.losses,
            champion_today: fsm.is_all_selected_champion(&today),
            in_ring: fsm.in_ring,
            fsm_state: &fsm.fsm_state,
            status_text: &fsm.status_text,
            paused: fsm.paused,
            black_screen: true,
            active_proxy: &self.active_proxy,
        };
        self.emit("telemetry", body);
    }

    pub fn send_event(&self, kind: &str, message: &str) {
        self.emit("event", EventBody { kind, message });
    }

    pub fn flush_outbound(&self, st: &SessionState, fsm: &mut BotFsm) {
        let items = std::mem::take(&mut fsm.outbound);
        for item in items {
            match item {
                OutboundMsg::Event { kind, message } => {
                    self.emit("event", EventBody { kind: &kind, message: &message });
                }
                OutboundMsg::Captcha { request_id, png_bytes, hint } => {
                    let b64 = encode_base64(&png_bytes);
                    self.emit("captcha_request", CaptchaBody { request_id: &request_id, image_b64: b64, hint: &hint });
                }
                OutboundMsg::DhvtEvent { kind, slot, tournament_type, round, wins, losses, message } => {
                    self.emit(
                        "dhvt_event",
                        DhvtEventBody {
                            char_id: st.char_id,
                            char_name: &st.char_name,
                            kind: &kind,
                            slot: &slot,
                            tournament_type,
                            round,
                            wins,
                            losses,
                            message: &message,
                        },
                    );
                }
                OutboundMsg::AccountDone { reason, wins, losses, rounds, message } => {
                    self.emit(
                        "account_done",
                        AccountDoneBody {
                            char_id: st.char_id,
                            char_name: &st.char_name,
                            wins,
                            losses,
                            rounds,
                            reason: &reason,
                            message: &message,
                        },
                    );
                }
            }
        }
    }
}

fn encode_base64(input: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(((input.len() + 2) / 3) * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push(if chunk.len() > 1 { TABLE[((n >> 6) & 63) as usize] as char } else { '=' });
        out.push(if chunk.len() > 2 { TABLE[(n & 63) as usize] as char } else { '=' });
    }
    out
}

fn parse_hub_cmd(raw: RawServerCmd) -> Option<HubCommand> {
    match raw.cmd.as_str() {
        "config_sync" => serde_json::from_value::<DhvtProfile>(raw.data).ok().map(HubCommand::ConfigSync),
        "reset_progress" => Some(HubCommand::ResetProgress),
        "pause" => Some(HubCommand::Pause),
        "resume" => Some(HubCommand::Resume),
        "captcha_answer" => {
            if let Some(ans) = raw.data.get("answer").and_then(|v| v.as_str()).filter(|s| !s.trim().is_empty()) {
                Some(HubCommand::CaptchaAnswer(ans.to_string()))
            } else {
                raw.data
                    .get("error")
                    .and_then(|v| v.as_str())
                    .filter(|s| !s.trim().is_empty())
                    .map(|s| HubCommand::CaptchaError(s.to_string()))
            }
        }
        "exit" => Some(HubCommand::Exit),
        _ => None,
    }
}
