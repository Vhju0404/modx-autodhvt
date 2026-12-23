use std::collections::HashMap;
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use tokio::io::{self, AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::sync::{oneshot, Mutex};

use crate::accounts::AccountCred;
use crate::bot::profile::{DhvtProfile, DhvtSettings};
use crate::proxy::ProxyConfig;
use crate::session::run_dhvt_session;
use crate::session_conn::{ServerEndpoint, SessionConfig};
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;

fn default_role() -> String {
    "fighter".into()
}

#[derive(Deserialize)]
#[serde(tag = "op")]
enum DaemonOp {
    #[serde(rename = "start")]
    Start {
        account_id: String,
        username: String,
        password: String,
        #[serde(default)]
        server: String,
        host: String,
        port: u16,
        #[serde(default)]
        proxy: String,
        #[serde(default)]
        hub_port: u16,
        #[serde(default = "default_role")]
        dhvt_role: String,
        #[serde(default)]
        champion_days: HashMap<String, String>,
        #[serde(default)]
        registered_slot: String,
        #[serde(default)]
        settings: DhvtSettings,
    },
    #[serde(rename = "stop")]
    Stop { account_id: String },
    #[serde(rename = "shutdown")]
    Shutdown,
}

#[derive(Serialize)]
struct DaemonEvent<'a> {
    ev: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    pid: Option<u32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    account_id: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    reason: Option<&'a str>,
}

async fn emit_stdout(out_mu: &Arc<Mutex<io::Stdout>>, ev: &DaemonEvent<'_>) {
    if let Ok(line) = serde_json::to_string(ev) {
        let mut w = out_mu.lock().await;
        let _ = w.write_all(format!("{}\n", line).as_bytes()).await;
        let _ = w.flush().await;
    }
}

/// Long-lived Win32 IOCP daemon controlled by Go QLTK via STDIN/STDOUT NDJSON.
pub async fn run_daemon(world: Arc<SharedWorld>, graph: Arc<MapGraph>) {
    let stdout = Arc::new(Mutex::new(io::stdout()));
    let active: Arc<Mutex<HashMap<String, oneshot::Sender<()>>>> = Arc::new(Mutex::new(HashMap::new()));

    emit_stdout(
        &stdout,
        &DaemonEvent { ev: "ready", pid: Some(std::process::id()), account_id: None, reason: None },
    )
    .await;

    let mut lines = BufReader::new(io::stdin()).lines();
    while let Ok(Some(line)) = lines.next_line().await {
        let trimmed = line.trim();
        if trimmed.is_empty() {
            continue;
        }
        let op = match serde_json::from_str::<DaemonOp>(trimmed) {
            Ok(v) => v,
            Err(e) => {
                let msg = format!("bad daemon json: {}", e);
                emit_stdout(&stdout, &DaemonEvent { ev: "error", pid: None, account_id: None, reason: Some(&msg) }).await;
                continue;
            }
        };
        match op {
            DaemonOp::Start {
                account_id,
                username,
                password,
                server,
                host,
                port,
                proxy,
                hub_port,
                dhvt_role,
                champion_days,
                registered_slot,
                settings,
            } => {
                if let Some(prev) = active.lock().await.remove(&account_id) {
                    let _ = prev.send(());
                }
                let px_trimmed = proxy.trim();
                let base_proxy = if px_trimmed.is_empty() {
                    ProxyConfig::direct()
                } else {
                    match ProxyConfig::parse(px_trimmed) {
                        Ok(p) => p,
                        Err(e) => {
                            let reason = format!("Proxy lỗi (fail-closed): {}", e);
                            emit_stdout(
                                &stdout,
                                &DaemonEvent { ev: "stopped", pid: None, account_id: Some(&account_id), reason: Some(&reason) },
                            )
                            .await;
                            continue;
                        }
                    }
                };
                let active_proxy_label = if px_trimmed.is_empty() {
                    "Mạng gốc".into()
                } else {
                    base_proxy.masked_label()
                };
                let profile = DhvtProfile { server, dhvt_role, champion_days, registered_slot, settings };
                let cfg = SessionConfig {
                    account_id: account_id.clone(),
                    cred: AccountCred { username, password },
                    server: ServerEndpoint { host, port },
                    base_proxy,
                    active_proxy_label,
                    hub_port,
                    max_secs: 0,
                };
                let (stop_tx, stop_rx) = oneshot::channel();
                active.lock().await.insert(account_id.clone(), stop_tx);
                emit_stdout(&stdout, &DaemonEvent { ev: "started", pid: None, account_id: Some(&account_id), reason: None }).await;

                let w = world.clone();
                let g = graph.clone();
                let out_ref = stdout.clone();
                let act_ref = active.clone();
                let aid = account_id.clone();
                tokio::spawn(async move {
                    let outcome = run_dhvt_session(&cfg, w, g, profile, Some(stop_rx)).await;
                    act_ref.lock().await.remove(&aid);
                    let reason = format!("{:?}", outcome);
                    emit_stdout(&out_ref, &DaemonEvent { ev: "stopped", pid: None, account_id: Some(&aid), reason: Some(&reason) }).await;
                });
            }
            DaemonOp::Stop { account_id } => {
                if let Some(tx) = active.lock().await.remove(&account_id) {
                    let _ = tx.send(());
                }
            }
            DaemonOp::Shutdown => {
                let mut map = active.lock().await;
                for (_, tx) in map.drain() {
                    let _ = tx.send(());
                }
                break;
            }
        }
    }
}
