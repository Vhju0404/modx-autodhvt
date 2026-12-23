use rand::Rng;
use std::collections::HashMap;
use std::fmt;
use std::io;
use std::net::{IpAddr, SocketAddr};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{OnceLock, RwLock};
use std::time::{Duration, Instant};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{lookup_host, TcpStream};
use tokio::sync::{Mutex as AsyncMutex, Semaphore};
use tokio::time::timeout;

const DNS_CACHE_TTL: Duration = Duration::from_secs(60);
const MAX_CONCURRENT_DIALS: usize = 36;

static DNS_CACHE: OnceLock<RwLock<HashMap<(String, u16), (Vec<SocketAddr>, Instant)>>> = OnceLock::new();
static DNS_RESOLVE_LOCK: OnceLock<AsyncMutex<()>> = OnceLock::new();
static DNS_RR: AtomicUsize = AtomicUsize::new(0);
static DIAL_SEM: OnceLock<Semaphore> = OnceLock::new();

fn dns_cache() -> &'static RwLock<HashMap<(String, u16), (Vec<SocketAddr>, Instant)>> {
    DNS_CACHE.get_or_init(|| RwLock::new(HashMap::new()))
}

fn dial_semaphore() -> &'static Semaphore {
    DIAL_SEM.get_or_init(|| Semaphore::new(MAX_CONCURRENT_DIALS))
}

/// Resolve `(host, port)` via 60s singleflight cache so 1,000 sessions emit ~1 DNS query/min
/// instead of spawning hundreds of blocking `getaddrinfo` threads and choking home router DNS.
pub async fn resolve_cached(host: &str, port: u16) -> io::Result<SocketAddr> {
    if let Ok(ip) = host.parse::<IpAddr>() {
        return Ok(SocketAddr::new(ip, port));
    }
    let key = (host.to_ascii_lowercase(), port);
    if let Ok(guard) = dns_cache().read() {
        if let Some((addrs, ts)) = guard.get(&key) {
            if !addrs.is_empty() && ts.elapsed() < DNS_CACHE_TTL {
                let idx = DNS_RR.fetch_add(1, Ordering::Relaxed) % addrs.len();
                return Ok(addrs[idx]);
            }
        }
    }
    // Coalesce concurrent cold lookups so only 1 OS DNS lookup runs per host
    let _single = DNS_RESOLVE_LOCK.get_or_init(|| AsyncMutex::new(())).lock().await;
    if let Ok(guard) = dns_cache().read() {
        if let Some((addrs, ts)) = guard.get(&key) {
            if !addrs.is_empty() && ts.elapsed() < DNS_CACHE_TTL {
                let idx = DNS_RR.fetch_add(1, Ordering::Relaxed) % addrs.len();
                return Ok(addrs[idx]);
            }
        }
    }
    let resolved: Vec<SocketAddr> = lookup_host((host, port)).await?.collect();
    if resolved.is_empty() {
        return Err(io::Error::new(io::ErrorKind::AddrNotAvailable, "DNS returned no addresses"));
    }
    // Prefer IPv4 records first for Windows ISP/SOCKS5 stability
    let mut ipv4: Vec<SocketAddr> = resolved.iter().copied().filter(|a| a.is_ipv4()).collect();
    let addrs = if !ipv4.is_empty() { ipv4.shrink_to_fit(); ipv4 } else { resolved };
    let pick = addrs[DNS_RR.fetch_add(1, Ordering::Relaxed) % addrs.len()];
    if let Ok(mut guard) = dns_cache().write() {
        if guard.len() > 128 {
            guard.clear();
        }
        guard.insert(key, (addrs, Instant::now()));
    }
    Ok(pick)
}

#[cfg(test)]
pub fn cached_dns_entry_count() -> usize {
    dns_cache().read().map(|g| g.len()).unwrap_or(0)
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum ProxyKind {
    Direct,
    Socks5,
    Http,
}

#[derive(Clone)]
pub struct ProxyConfig {
    pub kind: ProxyKind,
    pub host: String,
    pub port: u16,
    pub username: String,
    pub password: String,
}

impl fmt::Debug for ProxyConfig {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "Proxy({:?} {}:{})", self.kind, self.host, self.port)
    }
}

impl ProxyConfig {
    pub fn direct() -> Self {
        Self {
            kind: ProxyKind::Direct,
            host: String::new(),
            port: 0,
            username: String::new(),
            password: String::new(),
        }
    }

    /// Parse `socks5://user:pass@host:port`, `http://...`, or `host:port[:user:pass]`.
    pub fn parse(raw: &str) -> Result<Self, String> {
        let s = raw.trim();
        if s.is_empty() || s.eq_ignore_ascii_case("home") || s.eq_ignore_ascii_case("direct") {
            return Ok(Self::direct());
        }
        let (kind, rest) = if let Some(r) = s.strip_prefix("socks5://").or_else(|| s.strip_prefix("socks5h://")).or_else(|| s.strip_prefix("socks://")) {
            (ProxyKind::Socks5, r)
        } else if let Some(r) = s.strip_prefix("http://").or_else(|| s.strip_prefix("https://")) {
            (ProxyKind::Http, r)
        } else if s.contains("://") {
            return Err("unsupported proxy scheme".into());
        } else {
            (ProxyKind::Http, s)
        };
        let rest = rest.split('/').next().unwrap_or(rest).trim();

        if let Some(at) = rest.rfind('@') {
            let auth = &rest[..at];
            let hp = &rest[at + 1..];
            let (host, port_s) = hp.rsplit_once(':').ok_or("missing proxy port")?;
            let port: u16 = port_s.parse().map_err(|_| "invalid proxy port")?;
            let (user, pass) = auth.split_once(':').unwrap_or((auth, ""));
            return Ok(Self {
                kind,
                host: host.trim().to_string(),
                port,
                username: user.to_string(),
                password: pass.to_string(),
            });
        }

        let parts: Vec<&str> = rest.split(':').collect();
        if parts.len() == 2 {
            let port: u16 = parts[1].parse().map_err(|_| "invalid proxy port")?;
            return Ok(Self {
                kind,
                host: parts[0].trim().to_string(),
                port,
                username: String::new(),
                password: String::new(),
            });
        }
        if parts.len() >= 4 {
            let port: u16 = parts[1].parse().map_err(|_| "invalid proxy port")?;
            return Ok(Self {
                kind,
                host: parts[0].trim().to_string(),
                port,
                username: parts[2].to_string(),
                password: parts[3..].join(":"),
            });
        }
        Err("unrecognized proxy format".into())
    }

    pub fn is_sticky_template(&self) -> bool {
        self.kind != ProxyKind::Direct
            && (self.username.contains("-session-")
                || self.username.contains("_session_")
                || self.username.contains("{session}"))
    }

    pub fn with_session_id(&self, sid: &str) -> Self {
        if !self.is_sticky_template() || sid.is_empty() {
            return self.clone();
        }
        let mut out = self.clone();
        if let Some(idx) = out.username.find("-session-") {
            let start = idx + "-session-".len();
            let end = out.username[start..]
                .find(|c: char| !c.is_ascii_alphanumeric())
                .map(|o| start + o)
                .unwrap_or(out.username.len());
            out.username.replace_range(start..end, sid);
        } else if let Some(idx) = out.username.find("_session_") {
            let start = idx + "_session_".len();
            let end = out.username[start..]
                .find(|c: char| !c.is_ascii_alphanumeric())
                .map(|o| start + o)
                .unwrap_or(out.username.len());
            out.username.replace_range(start..end, sid);
        } else if out.username.contains("{session}") {
            out.username = out.username.replace("{session}", sid);
        }
        out
    }

    pub fn masked_label(&self) -> String {
        if self.kind == ProxyKind::Direct {
            return "Direct".to_string();
        }
        if let Some(idx) = self.username.find("-session-") {
            let start = idx + "-session-".len();
            let tail = &self.username[start..];
            let sid: String = tail.chars().take_while(|c| c.is_ascii_alphanumeric()).take(4).collect();
            return format!("{}:{} [s:{}]", self.host, self.port, sid);
        }
        format!("{}:{}", self.host, self.port)
    }

    pub fn login_gate_key(&self) -> String {
        if self.kind == ProxyKind::Direct {
            return "direct".to_string();
        }
        format!("{}:{}:{}", self.host.to_ascii_lowercase(), self.port, self.username)
    }
}

pub fn random_session_id() -> String {
    const ALPHABET: &[u8] = b"abcdefghijklmnopqrstuvwxyz0123456789";
    let mut rng = rand::thread_rng();
    let mut s = String::with_capacity(8);
    for _ in 0..8 {
        let idx = rng.gen_range(0..ALPHABET.len());
        s.push(ALPHABET[idx] as char);
    }
    s
}

/// Connect to target through Direct / SOCKS5 / HTTP CONNECT (strict fail-closed,
/// DNS-cached, and globally bounded by `MAX_CONCURRENT_DIALS` to protect home router NAT).
pub async fn connect_tcp(
    proxy: &ProxyConfig,
    target_host: &str,
    target_port: u16,
    connect_timeout: Duration,
) -> io::Result<TcpStream> {
    let _permit = timeout(Duration::from_secs(45), dial_semaphore().acquire())
        .await
        .map_err(|_| io::Error::new(io::ErrorKind::TimedOut, "dial queue timeout"))?
        .map_err(|_| io::Error::new(io::ErrorKind::Other, "dial semaphore closed"))?;

    timeout(connect_timeout, async {
        match proxy.kind {
            ProxyKind::Direct => {
                let addr = resolve_cached(target_host, target_port).await?;
                let s = TcpStream::connect(addr).await?;
                let _ = s.set_nodelay(true);
                Ok(s)
            }
            ProxyKind::Socks5 => {
                let addr = resolve_cached(proxy.host.as_str(), proxy.port).await?;
                let mut s = TcpStream::connect(addr).await?;
                let _ = s.set_nodelay(true);
                socks5_handshake(&mut s, proxy, target_host, target_port).await?;
                Ok(s)
            }
            ProxyKind::Http => {
                let addr = resolve_cached(proxy.host.as_str(), proxy.port).await?;
                let mut s = TcpStream::connect(addr).await?;
                let _ = s.set_nodelay(true);
                http_connect_handshake(&mut s, proxy, target_host, target_port).await?;
                Ok(s)
            }
        }
    })
    .await
    .map_err(|_| io::Error::new(io::ErrorKind::TimedOut, "proxy/target connect timeout"))?
}

async fn socks5_handshake(
    s: &mut TcpStream,
    proxy: &ProxyConfig,
    target_host: &str,
    target_port: u16,
) -> io::Result<()> {
    let has_auth = !proxy.username.is_empty();
    if has_auth {
        s.write_all(&[0x05, 0x02, 0x00, 0x02]).await?;
    } else {
        s.write_all(&[0x05, 0x01, 0x00]).await?;
    }
    let mut resp = [0u8; 2];
    s.read_exact(&mut resp).await?;
    if resp[0] != 0x05 {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "not SOCKS5"));
    }
    if resp[1] == 0x02 {
        let u = proxy.username.as_bytes();
        let p = proxy.password.as_bytes();
        if u.len() > 255 || p.len() > 255 {
            return Err(io::Error::new(io::ErrorKind::InvalidInput, "SOCKS5 auth too long"));
        }
        let mut auth = Vec::with_capacity(3 + u.len() + p.len());
        auth.push(0x01);
        auth.push(u.len() as u8);
        auth.extend_from_slice(u);
        auth.push(p.len() as u8);
        auth.extend_from_slice(p);
        s.write_all(&auth).await?;
        s.read_exact(&mut resp).await?;
        if resp[1] != 0x00 {
            return Err(io::Error::new(io::ErrorKind::PermissionDenied, format!("SOCKS5 auth rejected ({})", resp[1])));
        }
    } else if resp[1] != 0x00 {
        return Err(io::Error::new(io::ErrorKind::PermissionDenied, format!("SOCKS5 unsupported method {}", resp[1])));
    }

    let hb = target_host.as_bytes();
    if hb.len() > 255 {
        return Err(io::Error::new(io::ErrorKind::InvalidInput, "target host too long"));
    }
    let mut req = Vec::with_capacity(7 + hb.len());
    req.extend_from_slice(&[0x05, 0x01, 0x00, 0x03, hb.len() as u8]);
    req.extend_from_slice(hb);
    req.extend_from_slice(&target_port.to_be_bytes());
    s.write_all(&req).await?;

    let mut hdr = [0u8; 4];
    s.read_exact(&mut hdr).await?;
    if hdr[0] != 0x05 || hdr[1] != 0x00 {
        return Err(io::Error::new(io::ErrorKind::ConnectionRefused, format!("SOCKS5 connect rep=0x{:02x}", hdr[1])));
    }
    match hdr[3] {
        0x01 => {
            let mut b = [0u8; 6];
            s.read_exact(&mut b).await?;
        }
        0x03 => {
            let mut lb = [0u8; 1];
            s.read_exact(&mut lb).await?;
            let mut b = vec![0u8; lb[0] as usize + 2];
            s.read_exact(&mut b).await?;
        }
        0x04 => {
            let mut b = [0u8; 18];
            s.read_exact(&mut b).await?;
        }
        other => {
            return Err(io::Error::new(io::ErrorKind::InvalidData, format!("SOCKS5 bad atyp {}", other)));
        }
    }
    Ok(())
}

async fn http_connect_handshake(
    s: &mut TcpStream,
    proxy: &ProxyConfig,
    target_host: &str,
    target_port: u16,
) -> io::Result<()> {
    let mut req = format!(
        "CONNECT {}:{} HTTP/1.1\r\nHost: {}:{}\r\nProxy-Connection: Keep-Alive\r\n",
        target_host, target_port, target_host, target_port
    );
    if !proxy.username.is_empty() {
        let cred = format!("{}:{}", proxy.username, proxy.password);
        req.push_str("Proxy-Authorization: Basic ");
        req.push_str(&base64_encode(cred.as_bytes()));
        req.push_str("\r\n");
    }
    req.push_str("\r\n");
    s.write_all(req.as_bytes()).await?;

    let mut buf = Vec::with_capacity(256);
    let mut byte = [0u8; 1];
    while buf.len() < 4096 {
        s.read_exact(&mut byte).await?;
        buf.push(byte[0]);
        if buf.len() >= 4 && &buf[buf.len() - 4..] == b"\r\n\r\n" {
            break;
        }
    }
    let head = String::from_utf8_lossy(&buf);
    let first = head.lines().next().unwrap_or("");
    if !first.contains(" 200") {
        return Err(io::Error::new(io::ErrorKind::ConnectionRefused, format!("HTTP CONNECT failed: {}", first)));
    }
    Ok(())
}

fn base64_encode(input: &[u8]) -> String {
    const T: &[u8] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity((input.len() + 2) / 3 * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(T[((n >> 18) & 0x3F) as usize] as char);
        out.push(T[((n >> 12) & 0x3F) as usize] as char);
        out.push(if chunk.len() > 1 { T[((n >> 6) & 0x3F) as usize] as char } else { '=' });
        out.push(if chunk.len() > 2 { T[(n & 0x3F) as usize] as char } else { '=' });
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sticky_rotation_replaces_only_session_token() {
        let p = ProxyConfig::parse("socks5://user1-country-VN-time-60-session-xk1fadbn:pw123@proxy.example.com:9696").unwrap();
        assert_eq!(p.kind, ProxyKind::Socks5);
        assert!(p.is_sticky_template());
        let r = p.with_session_id("abcd9876");
        assert_eq!(r.username, "user1-country-VN-time-60-session-abcd9876");
        assert_eq!(r.password, "pw123");
        assert_eq!(r.masked_label(), "proxy.example.com:9696 [s:abcd]");
    }

    #[tokio::test]
    async fn resolve_cached_handles_ip_literal_and_caches_localhost() {
        let ip = resolve_cached("127.0.0.1", 14445).await.unwrap();
        assert_eq!(ip.port(), 14445);
        assert!(ip.is_ipv4());

        let lh = resolve_cached("localhost", 20278).await.unwrap();
        assert_eq!(lh.port(), 20278);
        assert!(cached_dns_entry_count() >= 1);
    }
}
