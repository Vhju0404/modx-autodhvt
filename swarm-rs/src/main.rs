mod accounts;
mod bot;
mod daemon;
mod ipc;
mod proto;
mod proxy;
mod session;
mod session_conn;
mod state;
mod text;
mod world;

use std::env;
use std::path::PathBuf;
use std::sync::Arc;

use crate::daemon::run_daemon;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;

fn resolve_assets_dir() -> PathBuf {
    for cand in [
        PathBuf::from("game/assets/files/res"),
        PathBuf::from("../game/assets/files/res"),
        PathBuf::from("assets/files/res"),
    ] {
        if cand.join("info").is_file() {
            return cand;
        }
    }
    PathBuf::from("game/assets/files/res")
}

#[tokio::main(flavor = "multi_thread", worker_threads = 4)]
async fn main() {
    let args: Vec<String> = env::args().collect();
    let mut mode = "help".to_string();
    let mut assets_dir = resolve_assets_dir();

    let mut i = 1;
    while i < args.len() {
        match args[i].as_str() {
            "--daemon" => mode = "daemon".to_string(),
            "--assets" if i + 1 < args.len() => {
                i += 1;
                assets_dir = PathBuf::from(&args[i]);
            }
            _ => {}
        }
        i += 1;
    }

    if mode != "daemon" {
        println!("nro-swarm v1.0.1-beta (MOD X · H TEAM — Auto Đại Hội Võ Thuật IOCP Engine)");
        println!("  --daemon --assets <res_dir>");
        return;
    }

    let world = SharedWorld::load(&assets_dir);
    let graph = Arc::new(MapGraph::nro_default());
    run_daemon(world, graph).await;
}
