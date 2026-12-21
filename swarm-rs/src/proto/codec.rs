use std::io;
use tokio::io::{AsyncWrite, AsyncWriteExt};

/// Raw NRO v250 wire packet.
#[derive(Debug, Clone)]
pub struct Packet {
    pub cmd: i8,
    pub data: Vec<u8>,
}

/// Big-endian binary reader matching `myReader.cs`.
pub struct Reader<'a> {
    buf: &'a [u8],
    pos: usize,
}

impl<'a> Reader<'a> {
    pub fn new(buf: &'a [u8]) -> Self {
        Self { buf, pos: 0 }
    }

    pub fn remaining(&self) -> usize {
        self.buf.len().saturating_sub(self.pos)
    }

    pub fn pos(&self) -> usize {
        self.pos
    }

    pub fn set_pos(&mut self, pos: usize) {
        self.pos = pos.min(self.buf.len());
    }

    pub fn read_u8(&mut self) -> io::Result<u8> {
        if self.pos >= self.buf.len() {
            return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "eof u8"));
        }
        let v = self.buf[self.pos];
        self.pos += 1;
        Ok(v)
    }

    pub fn read_i8(&mut self) -> io::Result<i8> {
        Ok(self.read_u8()? as i8)
    }

    pub fn read_bool(&mut self) -> io::Result<bool> {
        Ok(self.read_i8()? > 0)
    }

    pub fn read_i16(&mut self) -> io::Result<i16> {
        Ok(i16::from_be_bytes([self.read_u8()?, self.read_u8()?]))
    }

    pub fn read_u16(&mut self) -> io::Result<u16> {
        Ok(u16::from_be_bytes([self.read_u8()?, self.read_u8()?]))
    }

    pub fn read_i32(&mut self) -> io::Result<i32> {
        Ok(i32::from_be_bytes([
            self.read_u8()?,
            self.read_u8()?,
            self.read_u8()?,
            self.read_u8()?,
        ]))
    }

    pub fn read_i64(&mut self) -> io::Result<i64> {
        let mut b = [0u8; 8];
        for slot in &mut b {
            *slot = self.read_u8()?;
        }
        Ok(i64::from_be_bytes(b))
    }

    pub fn read_utf(&mut self) -> io::Result<String> {
        let len = self.read_u16()? as usize;
        if self.pos + len > self.buf.len() {
            return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "eof utf"));
        }
        let slice = &self.buf[self.pos..self.pos + len];
        self.pos += len;
        Ok(String::from_utf8_lossy(slice).into_owned())
    }

    pub fn read_bytes(&mut self, len: usize) -> io::Result<&'a [u8]> {
        if self.pos + len > self.buf.len() {
            return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "eof bytes"));
        }
        let s = &self.buf[self.pos..self.pos + len];
        self.pos += len;
        Ok(s)
    }
}

/// Big-endian binary writer matching `myWriter.cs`.
pub struct Writer {
    buf: Vec<u8>,
}

impl Writer {
    pub fn with_capacity(cap: usize) -> Self {
        Self { buf: Vec::with_capacity(cap) }
    }

    pub fn write_i8(&mut self, v: i8) {
        self.buf.push(v as u8);
    }

    pub fn write_u8(&mut self, v: u8) {
        self.buf.push(v);
    }

    pub fn write_bool(&mut self, v: bool) {
        self.buf.push(if v { 1 } else { 0 });
    }

    pub fn write_i16(&mut self, v: i16) {
        self.buf.extend_from_slice(&v.to_be_bytes());
    }

    pub fn write_i32(&mut self, v: i32) {
        self.buf.extend_from_slice(&v.to_be_bytes());
    }

    pub fn write_char_be(&mut self, ch: char) {
        // Matches myWriter.writeChar: 0x00 followed by (sbyte)ch
        self.buf.push(0);
        self.buf.push(ch as u8);
    }

    pub fn write_utf(&mut self, s: &str) {
        let bytes = s.as_bytes();
        self.write_i16(bytes.len() as i16);
        self.buf.extend_from_slice(bytes);
    }

    pub fn write_raw(&mut self, data: &[u8]) {
        self.buf.extend_from_slice(data);
    }

    pub fn into_bytes(self) -> Vec<u8> {
        self.buf
    }
}

/// NRO v250 XOR stream cipher matching `Session_ME.cs` + `MessageFrameWriter.cs`.
#[derive(Default)]
pub struct NroCipher {
    key: Vec<u8>,
    cur_r: usize,
    cur_w: usize,
}

impl NroCipher {
    pub fn is_ready(&self) -> bool {
        !self.key.is_empty()
    }

    /// Decode raw key bytes received in `cmd = -27`: `for j in 0..len-1 { key[j+1] ^= key[j]; }`.
    pub fn init_from_raw_key(&mut self, raw: &[u8]) {
        let mut k = raw.to_vec();
        if k.len() > 1 {
            for j in 0..(k.len() - 1) {
                k[j + 1] ^= k[j];
            }
        }
        self.key = k;
        self.cur_r = 0;
        self.cur_w = 0;
    }

    #[inline]
    pub fn dec(&mut self, v: u8) -> u8 {
        if self.key.is_empty() {
            return v;
        }
        let out = self.key[self.cur_r] ^ v;
        self.cur_r += 1;
        if self.cur_r >= self.key.len() {
            self.cur_r = 0;
        }
        out
    }

    #[inline]
    pub fn skip_dec(&mut self, n: usize) {
        if !self.key.is_empty() {
            self.cur_r = (self.cur_r + (n % self.key.len())) % self.key.len();
        }
    }

    #[inline]
    pub fn enc(&mut self, v: u8) -> u8 {
        if self.key.is_empty() {
            return v;
        }
        let out = self.key[self.cur_w] ^ v;
        self.cur_w += 1;
        if self.cur_w >= self.key.len() {
            self.cur_w = 0;
        }
        out
    }
}

pub fn is_big_rx_cmd(cmd: i8) -> bool {
    matches!(cmd, -32 | -66 | 11 | -67 | -74 | -87 | 66 | 12)
}

/// Pure visual / heavy resource replies safely discarded directly off the TCP stream with 0 heap alloc.
pub fn is_discardable_visual_cmd(cmd: i8) -> bool {
    matches!(cmd, -32 | -66 | -67 | 66 | -74 | 11)
}

/// Write one NRO frame to an async stream (`MessageFrameWriter.cs` exact wire order).
pub async fn write_frame<W: AsyncWrite + Unpin>(
    w: &mut W,
    cipher: &mut NroCipher,
    cmd: i8,
    payload: &[u8],
) -> io::Result<()> {
    let len = payload.len();
    if cipher.is_ready() {
        let mut out = Vec::with_capacity(3 + len);
        out.push(cipher.enc(cmd as u8));
        out.push(cipher.enc(((len >> 8) & 0xFF) as u8));
        out.push(cipher.enc((len & 0xFF) as u8));
        for &b in payload {
            out.push(cipher.enc(b));
        }
        w.write_all(&out).await?;
    } else {
        // Pre-key unencrypted header: [cmd, len_lo, len_hi] (only used for cmd=-27 len=0).
        let hdr = [cmd as u8, (len & 0xFF) as u8, ((len >> 8) & 0xFF) as u8];
        w.write_all(&hdr).await?;
        if !payload.is_empty() {
            w.write_all(payload).await?;
        }
    }
    w.flush().await
}

/// Cancel-safe streaming NRO v250 frame decoder (safe inside `tokio::select!`).
/// Never advances `cipher.cur_r` unless the needed header/payload bytes are buffered,
/// and skips heavy visual cmds (`-32/-66/-67/66/-74/11`) in chunks with 0 heap alloc.
pub struct FrameDecoder {
    buf: Vec<u8>,
    pos: usize,
    pending: Option<PendingFrame>,
}

struct PendingFrame {
    cmd: i8,
    remaining: usize,
    discard: bool,
    payload: Vec<u8>,
}

impl FrameDecoder {
    pub fn new() -> Self {
        Self {
            buf: Vec::with_capacity(4096),
            pos: 0,
            pending: None,
        }
    }

    pub fn push(&mut self, data: &[u8]) {
        if self.pos > 0 && self.pos >= self.buf.len() {
            self.buf.clear();
            self.pos = 0;
        } else if self.pos >= 4096 && self.pos * 2 >= self.buf.len() {
            self.buf.drain(..self.pos);
            self.pos = 0;
        }
        self.buf.extend_from_slice(data);
    }

    fn avail(&self) -> usize {
        self.buf.len().saturating_sub(self.pos)
    }

    /// Try to extract the next complete non-visual packet from the internal buffer.
    pub fn next_packet(&mut self, cipher: &mut NroCipher) -> io::Result<Option<Packet>> {
        const MAX_FRAME_LEN: usize = 8 * 1024 * 1024;
        loop {
            if self.pending.is_none() {
                if self.avail() < 3 {
                    return Ok(None);
                }
                let raw_cmd = self.buf[self.pos];
                let peek_cmd = if cipher.is_ready() {
                    let mut tmp = NroCipher {
                        key: cipher.key.clone(),
                        cur_r: cipher.cur_r,
                        cur_w: 0,
                    };
                    tmp.dec(raw_cmd) as i8
                } else {
                    raw_cmd as i8
                };
                let big = is_big_rx_cmd(peek_cmd);
                let hdr_len = if big { 4 } else { 3 };
                if self.avail() < hdr_len {
                    return Ok(None);
                }

                let cmd = if cipher.is_ready() {
                    cipher.dec(self.buf[self.pos]) as i8
                } else {
                    self.buf[self.pos] as i8
                };
                self.pos += 1;

                let len: usize = if big {
                    let n0 = (cipher.dec(self.buf[self.pos]) as i8 as i32) + 128;
                    let n1 = (cipher.dec(self.buf[self.pos + 1]) as i8 as i32) + 128;
                    let n2 = (cipher.dec(self.buf[self.pos + 2]) as i8 as i32) + 128;
                    self.pos += 3;
                    let total = (n2 * 256 + n1) * 256 + n0;
                    if total < 0 || total as usize > MAX_FRAME_LEN {
                        return Err(io::Error::new(
                            io::ErrorKind::InvalidData,
                            format!("bad big frame len {} for cmd {}", total, cmd),
                        ));
                    }
                    total as usize
                } else {
                    let b1 = self.buf[self.pos];
                    let b2 = self.buf[self.pos + 1];
                    self.pos += 2;
                    if cipher.is_ready() {
                        ((cipher.dec(b1) as usize) << 8) | (cipher.dec(b2) as usize)
                    } else {
                        ((b1 as usize) << 8) | (b2 as usize)
                    }
                };

                let discard = is_discardable_visual_cmd(cmd);
                let payload = if discard { Vec::new() } else { Vec::with_capacity(len.min(65536)) };
                self.pending = Some(PendingFrame {
                    cmd,
                    remaining: len,
                    discard,
                    payload,
                });
            }

            let avail = self.avail();
            let pf = self.pending.as_mut().unwrap();
            let take = pf.remaining.min(avail);
            if take > 0 {
                if pf.discard {
                    cipher.skip_dec(take);
                } else if cipher.is_ready() {
                    for &b in &self.buf[self.pos..self.pos + take] {
                        pf.payload.push(cipher.dec(b));
                    }
                } else {
                    pf.payload.extend_from_slice(&self.buf[self.pos..self.pos + take]);
                }
                self.pos += take;
                pf.remaining -= take;
            }

            if pf.remaining == 0 {
                let done = self.pending.take().unwrap();
                if self.pos >= self.buf.len() {
                    self.buf.clear();
                    self.pos = 0;
                    if self.buf.capacity() > 16384 {
                        self.buf.shrink_to(4096);
                    }
                }
                if done.discard {
                    continue;
                }
                return Ok(Some(Packet {
                    cmd: done.cmd,
                    data: done.payload,
                }));
            }
            return Ok(None);
        }
    }
}

/// Parse `cmd = -27` key exchange payload and initialize cipher.
pub fn parse_key_exchange(payload: &[u8], cipher: &mut NroCipher) -> io::Result<(String, i32, bool)> {
    let mut rd = Reader::new(payload);
    let klen = rd.read_u8()? as usize;
    let raw = rd.read_bytes(klen)?;
    cipher.init_from_raw_key(raw);
    let host = rd.read_utf().unwrap_or_default();
    let port = rd.read_i32().unwrap_or(0);
    let secondary = rd.read_u8().unwrap_or(0) != 0;
    Ok((host, port, secondary))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn roundtrip_encrypted_frame_and_key_decode() {
        let mut c_tx = NroCipher::default();
        let mut c_rx = NroCipher::default();
        let raw_key = [12u8, 45, 99, 201, 7, 88, 134, 51];
        c_tx.init_from_raw_key(&raw_key);
        c_rx.init_from_raw_key(&raw_key);

        let mut wire = Vec::new();
        let mut w = Writer::with_capacity(32);
        w.write_i8(2);
        w.write_utf("hello_v250");
        w.write_i32(14445);
        let payload = w.into_bytes();

        write_frame(&mut wire, &mut c_tx, -28, &payload).await.unwrap();
        let mut dec = FrameDecoder::new();
        let mut got = None;
        for b in &wire {
            dec.push(&[*b]);
            if let Some(p) = dec.next_packet(&mut c_rx).unwrap() {
                got = Some(p);
                break;
            }
        }
        let pkt = got.expect("expected decoded packet");
        assert_eq!(pkt.cmd, -28);
        let mut rd = Reader::new(&pkt.data);
        assert_eq!(rd.read_i8().unwrap(), 2);
        assert_eq!(rd.read_utf().unwrap(), "hello_v250");
        assert_eq!(rd.read_i32().unwrap(), 14445);
    }
}
