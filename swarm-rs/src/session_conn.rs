use std::collections::HashMap;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use rand::Rng;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpStream;
use tokio::sync::oneshot;
use tokio::time::{sleep, timeout};

use crate::accounts::AccountCred;
use crate::bot::fsm::BotFsm;
use crate::ipc::HubCommand;
use crate::proto::codec::{parse_key_exchange, write_frame, FrameDecoder, NroCipher, Packet};
use crate::proto::tx;
use crate::proxy::{connect_tcp, ProxyConfig};
use crate::world::shared::SharedWorld;

static ACTIVE_SESSIONS: AtomicUsize = AtomicUsize::new(0);
static LOGIN_GATES: OnceLock<Mutex<HashMap<String, Instant>>> = OnceLock::new();

/// Reserve a staggered login slot per exit IP/proxy key (`min_gap`, e.g. 6s on Super 3)
/// so multiple accounts sharing one IP never trigger TeaMobi `cmd=122` login-burst storms.
pub fn reserve_login_wait(key: &str, min_gap: Duration, now: Instant) -> Duration {
    let map = LOGIN_GATES.get_or_init(|| Mutex::new(HashMap::new()));
    let Ok(mut guard) = map.lock() else {
        return Duration::ZERO;
    };
    if guard.len() > 256 {
        guard.retain(|_, &mut next| next > now);
    }
    let next_slot = guard.entry(key.to_string()).or_insert(now);
    let target = (*next_slot).max(now);
    *next_slot = target + min_gap;
    target.saturating_duration_since(now)
}

pub async fn wait_login_slot(
    key: &str,
    min_gap: Duration,
    stop_rx: &mut Option<oneshot::Receiver<()>>,
) -> bool {
    let wait = reserve_login_wait(key, min_gap, Instant::now());
    if wait.is_zero() {
        return true;
    }
    if let Some(rx_s) = stop_rx.as_mut() {
        tokio::select! {
            _ = sleep(wait) => true,
            _ = rx_s => false,
        }
    } else {
        sleep(wait).await;
        true
    }
}

pub struct ActiveSessionGuard;
impl ActiveSessionGuard {
    pub fn acquire() -> (Self, usize) {
        let n = ACTIVE_SESSIONS.fetch_add(1, Ordering::Relaxed) + 1;
        (Self, n)
    }
}
impl Drop for ActiveSessionGuard {
    fn drop(&mut self) {
        ACTIVE_SESSIONS.fetch_sub(1, Ordering::Relaxed);
    }
}

pub fn adaptive_telemetry_interval() -> Duration {
    let n = ACTIVE_SESSIONS.load(Ordering::Relaxed);
    if n > 200 {
        Duration::from_millis(2500)
    } else if n > 50 {
        Duration::from_millis(1500)
    } else {
        Duration::from_millis(900)
    }
}

pub fn connect_backoff_duration(streak: u32) -> Duration {
    const BASE_SECS: [u64; 5] = [4, 8, 14, 22, 30];
    let base = BASE_SECS[(streak as usize).min(BASE_SECS.len() - 1)];
    let jitter_ms = rand::thread_rng().gen_range(0..3000u64);
    Duration::from_secs(base) + Duration::from_millis(jitter_ms)
}

pub async fn wait_world_warmup(world: &Arc<SharedWorld>, stop_rx: &mut Option<oneshot::Receiver<()>>) -> bool {
    let warm_until = Instant::now() + Duration::from_secs(5);
    while Instant::now() < warm_until {
        let warm = world
            .meta
            .read()
            .map(|m| m.has_data && m.has_map && m.has_skill && m.has_item)
            .unwrap_or(false)
            && world.has_tile_sets();
        if warm {
            return true;
        }
        if let Some(rx_s) = stop_rx.as_mut() {
            if rx_s.try_recv().is_ok() {
                return false;
            }
        }
        sleep(Duration::from_millis(150)).await;
    }
    true
}

#[derive(Clone, Debug)]
pub struct ServerEndpoint {
    pub host: String,
    pub port: u16,
}

#[derive(Clone, Debug)]
pub struct SessionConfig {
    pub account_id: String,
    pub cred: AccountCred,
    pub server: ServerEndpoint,
    pub base_proxy: ProxyConfig,
    pub active_proxy_label: String,
    pub hub_port: u16,
    pub max_secs: u64,
}

#[derive(Debug, Clone)]
pub enum SessionOutcome {
    StoppedByControl,
    Completed(String),
    FatalAuth(String),
    Error(String),
}

pub struct LiveConn {
    stream: TcpStream,
    cipher: NroCipher,
    decoder: FrameDecoder,
    read_tmp: [u8; 2048],
}

impl LiveConn {
    pub async fn connect_and_handshake(
        proxy: &ProxyConfig,
        server: &ServerEndpoint,
        info_blob: &[u8],
    ) -> std::io::Result<Self> {
        let mut stream = connect_tcp(proxy, &server.host, server.port, Duration::from_secs(14)).await?;
        let _ = stream.set_nodelay(true);
        let mut cipher = NroCipher::default();
        let mut decoder = FrameDecoder::new();
        let mut read_tmp = [0u8; 2048];

        let key_req = tx::get_session_key();
        write_frame(&mut stream, &mut cipher, key_req.cmd, &key_req.data).await?;

        let deadline = Instant::now() + Duration::from_secs(12);
        let key_pkt = loop {
            if let Some(p) = decoder.next_packet(&mut cipher)? {
                break p;
            }
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                return Err(std::io::Error::new(std::io::ErrorKind::TimedOut, "key exchange timeout"));
            }
            let n = timeout(rem, stream.read(&mut read_tmp))
                .await
                .map_err(|_| std::io::Error::new(std::io::ErrorKind::TimedOut, "key exchange timeout"))??;
            if n == 0 {
                return Err(std::io::Error::new(std::io::ErrorKind::UnexpectedEof, "eof before key"));
            }
            decoder.push(&read_tmp[..n]);
        };
        if key_pkt.cmd != -27 {
            return Err(std::io::Error::new(
                std::io::ErrorKind::InvalidData,
                format!("expected -27, got {}", key_pkt.cmd),
            ));
        }
        let _ = parse_key_exchange(&key_pkt.data, &mut cipher)?;

        let ct = tx::set_client_type(info_blob);
        write_frame(&mut stream, &mut cipher, ct.cmd, &ct.data).await?;
        Ok(Self { stream, cipher, decoder, read_tmp })
    }

    pub async fn send(&mut self, pkt: &Packet) -> std::io::Result<()> {
        write_frame(&mut self.stream, &mut self.cipher, pkt.cmd, &pkt.data).await
    }

    pub async fn send_all(&mut self, pkts: &[Packet]) -> std::io::Result<()> {
        for p in pkts {
            self.send(p).await?;
        }
        Ok(())
    }

    pub async fn recv_timeout(&mut self, dur: Duration) -> std::io::Result<Option<Packet>> {
        if let Some(p) = self.decoder.next_packet(&mut self.cipher)? {
            return Ok(Some(p));
        }
        let deadline = Instant::now() + dur;
        loop {
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                return Ok(None);
            }
            match timeout(rem, self.stream.read(&mut self.read_tmp)).await {
                Ok(Ok(0)) => return Err(std::io::Error::new(std::io::ErrorKind::UnexpectedEof, "server closed")),
                Ok(Ok(n)) => {
                    self.decoder.push(&self.read_tmp[..n]);
                    if let Some(p) = self.decoder.next_packet(&mut self.cipher)? {
                        return Ok(Some(p));
                    }
                }
                Ok(Err(e)) => return Err(e),
                Err(_) => return Ok(None),
            }
        }
    }

    pub async fn shutdown(&mut self) {
        let _ = self.stream.shutdown().await;
    }
}

pub fn apply_server_cmd(
    cmd: HubCommand,
    fsm: &mut BotFsm,
    now_ms: i64,
    _out_pkts: &mut Vec<Packet>,
) -> bool {
    match cmd {
        HubCommand::ConfigSync(profile) => {
            fsm.apply_profile(profile, now_ms);
            false
        }
        HubCommand::ResetProgress => {
            fsm.reset_progress();
            false
        }
        HubCommand::Pause => {
            fsm.paused = true;
            false
        }
        HubCommand::Resume => {
            fsm.paused = false;
            false
        }
        HubCommand::CaptchaAnswer(ans) => {
            fsm.on_captcha_answer(&ans, now_ms);
            false
        }
        HubCommand::CaptchaError(err) => {
            fsm.on_captcha_error(&err, now_ms);
            false
        }
        HubCommand::Exit => true,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn login_gate_spaces_same_key_and_keeps_distinct_keys_immediate() {
        let base = Instant::now();
        let gap = Duration::from_secs(6);
        let w1 = reserve_login_wait("test_gate_shared_a", gap, base);
        let w2 = reserve_login_wait("test_gate_shared_a", gap, base);
        let w3 = reserve_login_wait("test_gate_other_b", gap, base);
        assert_eq!(w1, Duration::ZERO);
        assert_eq!(w2, gap);
        assert_eq!(w3, Duration::ZERO);
    }
}
