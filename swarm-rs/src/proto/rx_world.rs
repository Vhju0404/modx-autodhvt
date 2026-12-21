use std::io;
use std::sync::Arc;

use crate::proto::codec::{Packet, Reader};
use crate::proto::rx_map::{parse_load_info_map, parse_other_char, read_item_array, recount_potions};
use crate::proto::rx_static::{parse_item_new, parse_update_map, parse_update_skill};
use crate::proto::tx;
use crate::state::{ScreenPhase, SessionState};
use crate::world::shared::SharedWorld;

pub fn handle_not_map(
    rd: &mut Reader<'_>,
    st: &mut SessionState,
    world: &Arc<SharedWorld>,
    now_ms: i64,
    replies: &mut Vec<Packet>,
) -> io::Result<()> {
    match rd.read_i8()? {
        4 => {
            let vs_data = rd.read_i8()?;
            let vs_map = rd.read_i8()?;
            let vs_skill = rd.read_i8()?;
            let vs_item = rd.read_i8()?;
            let _ = rd.read_i8();
            st.phase = ScreenPhase::SyncingStatic;

            let (need_data, need_map, need_skill, need_item) = {
                let m = world.meta.read().unwrap();
                (
                    !m.has_data || m.vs_data != vs_data,
                    !m.has_map || m.vs_map != vs_map,
                    !m.has_skill || m.vs_skill != vs_skill,
                    !m.has_item || m.vs_item != vs_item,
                )
            };

            st.pending_data = need_data;
            st.pending_map = need_map;
            st.pending_skill = need_skill;
            st.pending_item = need_item;
            st.client_ok_sent = false;

            if need_data { replies.push(tx::update_data()); }
            if need_map { replies.push(tx::update_map()); }
            if need_skill { replies.push(tx::update_skill()); }
            if need_item { replies.push(tx::update_item()); }
            maybe_send_client_ok(st, replies);
        }
        6 => {
            parse_update_map(rd, world)?;
            st.pending_map = false;
            maybe_send_client_ok(st, replies);
        }
        7 => {
            parse_update_skill(rd, world)?;
            st.pending_skill = false;
            maybe_send_client_ok(st, replies);
        }
        8 => {
            if parse_item_new(rd, world, None)? == 1 {
                st.pending_item = false;
                maybe_send_client_ok(st, replies);
            }
        }
        10 => {
            let tmw = rd.read_u8()? as u16;
            let tmh = rd.read_u8()? as u16;
            let n = (tmw as usize) * (tmh as usize);
            let maps = rd.read_bytes(n)?.to_vec();
            let mid = st.pending_map_id;
            let grid = world.store_map_grid(mid, tmw, tmh, maps);
            if let Some(raw_rest) = st.pending_map_info_raw.take() {
                st.map_id = mid;
                st.tile_id = st.pending_tile_id;
                st.zone_id = st.pending_zone_id;
                st.map_name = st.pending_map_name.clone();
                st.tile_types = world.build_tile_types(st.tile_id, &grid);
                st.map_grid = Some(grid);
                let mut rest_rd = Reader::new(&raw_rest);
                parse_load_info_map(&mut rest_rd, st, now_ms, replies)?;
            }
        }
        35 => {
            if let Ok(txt) = rd.read_utf() {
                st.last_info = Some(txt.clone());
                st.pending_info_queue.push(txt);
            }
        }
        _ => {}
    }
    Ok(())
}

pub fn maybe_send_client_ok(st: &mut SessionState, replies: &mut Vec<Packet>) {
    if !st.client_ok_sent && !st.pending_data && !st.pending_map && !st.pending_skill && !st.pending_item {
        st.client_ok_sent = true;
        replies.push(tx::client_ok());
        replies.push(tx::finish_update());
    }
}

pub fn handle_sub_command(
    rd: &mut Reader<'_>,
    st: &mut SessionState,
    world: &Arc<SharedWorld>,
    replies: &mut Vec<Packet>,
) -> io::Result<()> {
    match rd.read_i8()? {
        0 => {
            st.char_id = rd.read_i32()?;
            let _task_id = rd.read_u8()?;
            st.gender = rd.read_i8()?;
            let _head = rd.read_i16()?;
            st.char_name = rd.read_utf()?;
            let _pk = rd.read_i8()?;
            st.type_pk = rd.read_i8()?;
            st.power = rd.read_i64()?;
            st.last_power_seen = st.power;
            let _eff5_hp = rd.read_i16()?;
            let _eff5_mp = rd.read_i16()?;
            let _nclass = rd.read_i8()?;
            let n_sk = rd.read_u8()? as usize;
            st.skill_ids.clear();
            for _ in 0..n_sk {
                st.skill_ids.push(rd.read_i16()?);
            }
            st.xu = rd.read_i64()?;
            st.luong_khoa = rd.read_i32()?;
            st.luong = rd.read_i32()?;
            st.body = read_item_array(rd)?;
            st.bag = read_item_array(rd)?;
            st.box_items = read_item_array(rd)?;
            // Đuôi gói sub=0 theo Controller.cs:5607-5622: idHead/idAvatar table + 3 charId shorts + isNhapThe byte
            if let Ok(n_head) = rd.read_i16() {
                let mut tail_ok = n_head >= 0;
                if tail_ok {
                    for _ in 0..n_head {
                        if rd.read_i16().is_err() || rd.read_i16().is_err() {
                            tail_ok = false;
                            break;
                        }
                    }
                }
                if tail_ok && rd.read_i16().is_ok() && rd.read_i16().is_ok() && rd.read_i16().is_ok() {
                    if let Ok(nt) = rd.read_i8() {
                        st.is_fused = nt == 1;
                    }
                }
            }
            recount_potions(st, world);
            replies.push(tx::update_caption(st.gender));
        }
        1 => {
            let _nclass = rd.read_i8()?;
            st.potential = rd.read_i64()?;
            st.skill_ids.clear();
        }
        2 => {
            let n_sk = rd.read_u8()? as usize;
            st.skill_ids.clear();
            for _ in 0..n_sk {
                st.skill_ids.push(rd.read_i16()?);
            }
        }
        4 => {
            st.xu = rd.read_i64()?;
            st.luong = rd.read_i32()?;
            st.hp = rd.read_i64()?;
            st.mp = rd.read_i64()?;
            st.luong_khoa = rd.read_i32()?;
            if st.hp > 0 {
                st.is_die = false;
            }
        }
        5 => {
            st.hp = rd.read_i64()?;
            if st.hp > 0 {
                st.is_die = false;
            }
        }
        6 => st.mp = rd.read_i64()?,
        7 => {
            let cid = rd.read_i32()?;
            let clan_id = rd.read_i32()?;
            if let Ok(oc) = parse_other_char(cid, clan_id, rd) {
                if let Some(ex) = st.others.iter_mut().find(|c| c.char_id == cid) {
                    *ex = oc;
                } else {
                    st.others.push(oc);
                }
            }
        }
        13 => {
            let cid = rd.read_i32()?;
            let hp = rd.read_i64()?;
            let hp_max = rd.read_i64()?;
            if cid == st.char_id {
                st.hp = hp;
                st.hp_max = hp_max;
                if hp > 0 {
                    st.is_die = false;
                }
            } else if let Some(c) = st.others.iter_mut().find(|o| o.char_id == cid) {
                c.hp = hp;
                c.max_hp = hp_max;
                c.is_die = hp <= 0;
            }
        }
        14 => {
            let cid = rd.read_i32()?;
            let hp = rd.read_i64()?;
            let _kind = rd.read_i8().unwrap_or(0);
            let hp_max = rd.read_i64().ok();
            if let Some(c) = st.others.iter_mut().find(|o| o.char_id == cid) {
                c.hp = hp;
                if let Some(mx) = hp_max {
                    c.max_hp = mx;
                }
                c.is_die = hp <= 0;
            }
        }
        15 => {
            let cid = rd.read_i32()?;
            let hp = rd.read_i64()?;
            let hp_max = rd.read_i64()?;
            let nx = rd.read_i16()?;
            let ny = rd.read_i16()?;
            if let Some(c) = st.others.iter_mut().find(|o| o.char_id == cid) {
                c.hp = hp;
                c.max_hp = hp_max;
                c.x = nx;
                c.y = ny;
                c.is_die = hp <= 0;
            }
        }
        35 => {
            let cid = rd.read_i32()?;
            let tpk = rd.read_i8()?;
            if cid == st.char_id {
                st.type_pk = tpk;
            } else if let Some(c) = st.others.iter_mut().find(|o| o.char_id == cid) {
                c.type_pk = tpk;
            }
        }
        _ => {}
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::proto::codec::Writer;
    use std::path::Path;

    #[test]
    fn login_sub0_parses_is_fused_tail() {
        let mut w = Writer::with_capacity(64);
        w.write_i8(0); // sub 0
        w.write_i32(4242); // char_id
        w.write_u8(1); // task_id
        w.write_i8(0); // gender
        w.write_i16(10); // head
        w.write_utf("HeroTest");
        w.write_i8(0); // pk
        w.write_i8(0); // type_pk
        w.write_raw(&1_000_000i64.to_be_bytes()); // power
        w.write_i16(0); // eff5_hp
        w.write_i16(0); // eff5_mp
        w.write_i8(0); // nclass
        w.write_u8(0); // n_sk
        w.write_raw(&5000i64.to_be_bytes()); // xu
        w.write_i32(0); // luong_khoa
        w.write_i32(0); // luong
        w.write_u8(0); // body len
        w.write_u8(0); // bag len
        w.write_u8(0); // box len
        w.write_i16(1); // idHead table len = 1
        w.write_i16(100); // idHead[0]
        w.write_i16(200); // idAvatar[0]
        w.write_i16(1); // charId[g][0]
        w.write_i16(2); // charId[g][1]
        w.write_i16(3); // charId[g][2]
        w.write_i8(1); // isNhapThe == 1
        let bytes = w.into_bytes();
        let mut rd = Reader::new(&bytes);
        let mut st = SessionState::default();
        let world = SharedWorld::load(Path::new("."));
        let mut replies = Vec::new();
        handle_sub_command(&mut rd, &mut st, &world, &mut replies).unwrap();
        assert_eq!(st.char_id, 4242);
        assert!(st.is_fused, "expected is_fused=true from sub=0 tail");
    }
}
