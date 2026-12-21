use std::io;
use std::sync::Arc;

use crate::proto::codec::{Packet, Reader};
use crate::proto::tx;
use crate::state::*;
use crate::world::shared::{is_air_map, SharedWorld};

pub fn handle_map_info(
    rd: &mut Reader<'_>,
    full_buf: &[u8],
    st: &mut SessionState,
    world: &Arc<SharedWorld>,
    now_ms: i64,
    replies: &mut Vec<Packet>,
) -> io::Result<()> {
    st.is_loading_map = true;
    st.transport_pending = false;
    st.transport_sent = false;
    st.transport_ready_at_ms = 0;
    st.transport_expire_at_ms = 0;
    st.menu = None;
    st.popup_text = None;
    st.capsule_maps = None;
    st.shop_open = false;
    st.pending_sale_confirm = None;
    st.trade.open = false;
    st.trade.pending_invite = None;
    st.magic_tree = MagicTreeState::default();
    st.others.clear();
    st.rival_attack_until_ms = 0;
    st.items.clear();
    st.mobs.clear();
    st.npcs.clear();
    st.waypoints.clear();

    let map_id = rd.read_u8()? as u16;
    let _planet_id = rd.read_i8()?;
    let tile_id = rd.read_i8()?;
    let _bg_id = rd.read_i8()?;
    let _type_map = rd.read_i8()?;
    let map_name = rd.read_utf()?;
    let zone_id = rd.read_i8()?;

    if let Some(grid) = world.get_map_grid(map_id) {
        st.map_id = map_id;
        st.tile_id = tile_id;
        st.zone_id = zone_id;
        st.map_name = map_name;
        st.tile_types = world.build_tile_types(tile_id, &grid);
        st.map_grid = Some(grid);
        parse_load_info_map(rd, st, now_ms, replies)?;
    } else {
        let consumed = full_buf.len() - rd.remaining();
        st.pending_map_info_raw = Some(full_buf[consumed..].to_vec());
        st.pending_map_id = map_id;
        st.pending_tile_id = tile_id;
        st.pending_zone_id = zone_id;
        st.pending_map_name = map_name;
        replies.push(tx::request_map_template(map_id));
    }
    Ok(())
}

pub fn parse_load_info_map(
    rd: &mut Reader<'_>,
    st: &mut SessionState,
    now_ms: i64,
    replies: &mut Vec<Packet>,
) -> io::Result<()> {
    let cx = rd.read_i16()?;
    let cy = rd.read_i16()?;
    st.cx = cx;
    st.cy = cy;
    st.cx_send = cx;
    st.cy_send = cy;

    let n_wp = rd.read_u8()? as usize;
    st.waypoints.clear();
    for _ in 0..n_wp {
        st.waypoints.push(Waypoint {
            min_x: rd.read_i16()?,
            min_y: rd.read_i16()?,
            max_x: rd.read_i16()?,
            max_y: rd.read_i16()?,
            is_enter: rd.read_bool()?,
            is_offline: rd.read_bool()?,
            name: rd.read_utf()?,
        });
    }

    let n_mob = rd.read_u8()? as usize;
    st.mobs.clear();
    for idx in 0..n_mob {
        let _dis = rd.read_bool()?;
        let _dm = rd.read_bool()?;
        let _fire = rd.read_bool()?;
        let _ice = rd.read_bool()?;
        let _wind = rd.read_bool()?;
        let tpl = rd.read_i16()?;
        let _sys = rd.read_i8()?;
        let hp = rd.read_i64()?;
        let _lvl = rd.read_i8()?;
        let max_hp = rd.read_i64()?;
        let mx = rd.read_i16()?;
        let my = rd.read_i16()?;
        let status = rd.read_i8()?;
        let lvl_boss = rd.read_i8()?;
        let is_boss = rd.read_bool()?;
        st.mobs.push(MobState {
            mob_id: idx as u8,
            template_id: tpl,
            hp,
            max_hp,
            x: mx,
            y: my,
            x_first: mx,
            y_first: my,
            status,
            level_boss: lvl_boss,
            is_boss,
            is_die: hp <= 0 || status == 0 || status == 1,
        });
    }

    let _empty_cnt = rd.read_u8()?;

    let n_npc = rd.read_u8()? as usize;
    st.npcs.clear();
    for _ in 0..n_npc {
        let status = rd.read_i8()?;
        let nx = rd.read_i16()?;
        let ny = rd.read_i16()?;
        let tpl = rd.read_i8()?;
        let _av = rd.read_i16()?;
        if tpl == 4 {
            st.magic_tree.present = true;
            st.magic_tree.x = nx;
            st.magic_tree.y = ny;
            replies.push(tx::magic_tree(2));
        }
        st.npcs.push(NpcState {
            template_id: tpl,
            status,
            x: nx,
            y: ny + 3,
        });
    }

    let n_item = rd.read_u8()? as usize;
    st.items.clear();
    for _ in 0..n_item {
        let imid = rd.read_i16()?;
        let tid = rd.read_i16()?;
        let ix = rd.read_i16()?;
        let iy = rd.read_i16()?;
        let pid = rd.read_i32()?;
        if pid == -2 {
            let _ = rd.read_i16();
        }
        st.items.push(ItemMapState {
            item_map_id: imid,
            template_id: tid,
            x: ix,
            y: iy,
            player_id: pid,
        });
    }

    st.is_loading_map = false;
    st.reset_point_count = 0;
    st.last_reset_point_ms = 0;
    st.map_entered_ms = now_ms;
    if matches!(st.map_id, 21..=23) && st.hp > 0 {
        st.is_die = false;
    }
    st.phase = ScreenPhase::InWorld;
    replies.push(tx::finish_load_map());
    // Bỏ qua hoạt ảnh hạ cánh tàu vũ trụ (cy <= 10): chốt chân xuống mặt đất ngay để chạy map/train tức thì.
    if !is_air_map(st.map_id) && st.cy <= 10 {
        if let Some(grid) = st.map_grid.as_ref() {
            let land_y = grid.find_floor_y(&st.tile_types, st.cx, st.cy);
            if land_y > st.cy {
                st.cy = land_y;
                st.cy_send = land_y;
                replies.push(tx::char_move(false, st.cx, Some(land_y)));
            }
        }
    }
    Ok(())
}

pub fn read_item_array(rd: &mut Reader<'_>) -> io::Result<Vec<Option<ItemSlot>>> {
    let start = rd.pos();
    match read_item_array_inner(rd, false) {
        Ok(items) => Ok(items),
        Err(_) => {
            // TeaMobi CreateChar legacy box payload (-35) encodes ItemOption as u8 id + u16 param.
            rd.set_pos(start);
            read_item_array_inner(rd, true)
        }
    }
}

fn read_item_array_inner(rd: &mut Reader<'_>, legacy_opt: bool) -> io::Result<Vec<Option<ItemSlot>>> {
    let n = rd.read_u8()? as usize;
    let mut out = Vec::with_capacity(n);
    for i in 0..n {
        let tpl = rd.read_i16()?;
        if tpl == -1 {
            out.push(None);
            continue;
        }
        let qty = rd.read_i32()?;
        let _info = rd.read_utf()?;
        let _content = rd.read_utf()?;
        let n_opt = rd.read_u8()? as usize;
        let mut opts = Vec::with_capacity(n_opt);
        for _ in 0..n_opt {
            let (oid, param) = if legacy_opt {
                (rd.read_u8()? as i16, rd.read_u16()? as i32)
            } else {
                (rd.read_i16()?, rd.read_i32()?)
            };
            if oid != -1 {
                opts.push(ItemOption { id: oid, param });
            }
        }
        out.push(Some(ItemSlot {
            template_id: tpl,
            quantity: qty,
            index_ui: i as i8,
            options: opts,
        }));
    }
    Ok(out)
}

/// Decode `cmd=-42` (`ME_LOAD_POINT`), handling both v250 8-byte `long` payloads (>=75B)
/// and TeaMobi's 57-byte legacy CreateChar payload (4-byte `int` HP/MP/Dam/Def).
pub fn parse_load_point(rd: &mut Reader<'_>, st: &mut SessionState) -> io::Result<()> {
    let legacy = rd.remaining() < 75;
    st.hp_goc = rd.read_i32()?;
    st.mp_goc = rd.read_i32()?;
    st.dam_goc = rd.read_i32()?;
    if legacy {
        st.hp_max = rd.read_i32()? as i64;
        st.mp_max = rd.read_i32()? as i64;
        st.hp = rd.read_i32()? as i64;
        st.mp = rd.read_i32()? as i64;
    } else {
        st.hp_max = rd.read_i64()?;
        st.mp_max = rd.read_i64()?;
        st.hp = rd.read_i64()?;
        st.mp = rd.read_i64()?;
    }
    if st.hp > 0 {
        st.is_die = false;
    }
    let _speed = rd.read_i8()?;
    let _hp1k = rd.read_i8()?;
    let _mp1k = rd.read_i8()?;
    let _dam1k = rd.read_i8()?;
    if legacy {
        let _dam_full = rd.read_i32()?;
        let _def_full = rd.read_i32()?;
    } else {
        let _dam_full = rd.read_i64()?;
        let _def_full = rd.read_i64()?;
    }
    let _crit_full = rd.read_i8()?;
    st.potential = rd.read_i64()?;
    let _exp1 = rd.read_i16()?;
    st.def_goc = rd.read_i32()?;
    st.crit_goc = rd.read_i8()?;
    Ok(())
}

pub fn recount_potions(st: &mut SessionState, world: &Arc<SharedWorld>) {
    let mut total = 0;
    for slot in st.bag.iter().flatten() {
        if world.item_type(slot.template_id) == 6 {
            total += slot.quantity;
        }
    }
    st.hp_potion = total;
}

pub fn parse_other_char(cid: i32, clan_id: i32, rd: &mut Reader<'_>) -> io::Result<OtherCharState> {
    let _lvl = rd.read_i8()?;
    let _inv = rd.read_bool()?;
    let type_pk = rd.read_i8()?;
    let _nclass = rd.read_i8()?;
    let gender = rd.read_i8()?;
    let _head = rd.read_i16()?;
    let name = rd.read_utf()?;
    let hp = rd.read_i64()?;
    let max_hp = rd.read_i64()?;
    let _body = rd.read_i16()?;
    let _leg = rd.read_i16()?;
    let _bag = rd.read_i16()?;
    let _b = rd.read_i8()?;
    let x = rd.read_i16()?;
    let y = rd.read_i16()?;
    let _e1 = rd.read_i16()?;
    let _e2 = rd.read_i16()?;
    let n_eff = rd.read_u8()? as usize;
    for _ in 0..n_eff {
        let _ = rd.read_i8()?;
        let _ = rd.read_i32()?;
        let _ = rd.read_i32()?;
        let _ = rd.read_i16()?;
    }
    Ok(OtherCharState {
        char_id: cid,
        clan_id,
        name,
        gender,
        type_pk,
        hp,
        max_hp,
        x,
        y,
        is_die: hp <= 0,
    })
}

pub fn handle_mob_packet(
    cmd: i8,
    rd: &mut Reader<'_>,
    st: &mut SessionState,
    now_ms: i64,
) -> io::Result<()> {
    match cmd {
        -9 | 45 => {
            let idx = rd.read_u8()? as usize;
            let hp = rd.read_i64()?;
            if let Some(m) = st.mobs.get_mut(idx) {
                m.hp = hp;
                if cmd == -9 && hp <= 0 {
                    m.is_die = true;
                    m.status = 0;
                } else if hp > 0 && (m.is_die || m.status == 0) {
                    m.is_die = false;
                    m.status = 5;
                }
                if st.last_attack_sent_ms > 0
                    && now_ms - st.last_attack_sent_ms <= 650
                    && (st.last_attack_mob_ids.contains(&m.mob_id)
                        || (st.last_attack_mob_ids.is_empty() && st.count_other_players() == 0))
                {
                    st.last_hit_confirm_ms = now_ms;
                }
            }
        }
        -12 => {
            let idx = rd.read_u8()? as usize;
            let (mx, my, mob_id, was_alive) = if let Some(m) = st.mobs.get_mut(idx) {
                let alive = !m.is_die && m.status != 0;
                m.hp = 0;
                m.is_die = true;
                m.status = 0;
                (m.x, m.y, m.mob_id, alive)
            } else {
                (0, 0, idx as u8, false)
            };
            if was_alive && st.last_attack_sent_ms > 0 && now_ms - st.last_attack_sent_ms <= 650 {
                let ours = st.last_attack_mob_ids.contains(&mob_id)
                    || (st.last_attack_mob_ids.is_empty()
                        && (st.count_other_players() == 0
                            || ((mx - st.cx).abs() <= 240 && (my - st.cy).abs() <= 180)));
                if ours {
                    st.last_hit_confirm_ms = now_ms;
                    st.mobs_killed += 1;
                }
            }
            if rd.remaining() >= 9 {
                let _dmg = rd.read_i64()?;
                let _crit = rd.read_bool()?;
                if let Ok(cnt) = rd.read_u8() {
                    for _ in 0..cnt {
                        let imid = rd.read_i16()?;
                        let tid = rd.read_i16()?;
                        let ix = rd.read_i16()?;
                        let iy = rd.read_i16()?;
                        let pid = rd.read_i32()?;
                        st.items.push(ItemMapState {
                            item_map_id: imid,
                            template_id: tid,
                            x: if ix != 0 { ix } else { mx },
                            y: if iy != 0 { iy } else { my },
                            player_id: pid,
                        });
                    }
                }
            }
        }
        -75 => {
            let idx = rd.read_u8()? as usize;
            let lvl_boss = rd.read_i8()?;
            if let Some(m) = st.mobs.get_mut(idx) {
                m.level_boss = lvl_boss;
            }
        }
        -13 => {
            let idx = rd.read_u8()? as usize;
            let _sys = rd.read_i8()?;
            let lvl_boss = rd.read_i8()?;
            let hp = rd.read_i64()?;
            if let Some(m) = st.mobs.get_mut(idx) {
                m.level_boss = lvl_boss;
                m.x = m.x_first;
                m.y = m.y_first;
                m.hp = hp;
                m.max_hp = hp;
                m.status = 5;
                m.is_die = false;
            }
        }
        -11 => {
            let idx = rd.read_u8()? as usize;
            let dmg_hp = rd.read_i64()?;
            let dmg_mp = rd.read_i64().unwrap_or(0);
            st.hp = (st.hp - dmg_hp).max(0);
            st.mp = (st.mp - dmg_mp).max(0);
            revive_mob_if_marked_dead(st, idx);
        }
        -10 => {
            let idx = rd.read_u8()? as usize;
            revive_mob_if_marked_dead(st, idx);
        }
        _ => {}
    }
    Ok(())
}

fn revive_mob_if_marked_dead(st: &mut SessionState, idx: usize) {
    if let Some(m) = st.mobs.get_mut(idx) {
        if m.is_die || m.status == 0 || m.hp <= 0 {
            m.is_die = false;
            m.status = 5;
            if m.hp <= 0 {
                m.hp = m.max_hp.max(1);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hex_bytes(s: &str) -> Vec<u8> {
        (0..s.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&s[i..i + 2], 16).unwrap())
            .collect()
    }

    #[test]
    fn decodes_live_create_char_legacy_box_and_load_point() {
        // Real wire capture from dragon6.teamobi.com CreateChar: cmd=-35 (54B)
        let box_raw = hex_bytes(
            "0014000c0000000100000000010e0001\
             ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
        );
        let mut rd = Reader::new(&box_raw);
        assert_eq!(rd.read_i8().unwrap(), 0);
        let items = read_item_array(&mut rd).unwrap();
        assert_eq!(items.len(), 20);
        let radar = items[0].as_ref().expect("slot 0 radar");
        assert_eq!(radar.template_id, 12);
        assert_eq!(radar.quantity, 1);
        assert_eq!(radar.options.len(), 1);
        assert_eq!(radar.options[0].id, 14);
        assert_eq!(radar.options[0].param, 1);
        assert_eq!(rd.remaining(), 0);

        // Real wire capture from dragon6.teamobi.com CreateChar: cmd=-42 (57B)
        let pt_raw = hex_bytes(
            "00000064000000c80000000c00000078000000c800000078000000c805141401\
             0000000c0000000a0000000000000004b00064000000000000",
        );
        let mut prd = Reader::new(&pt_raw);
        let mut st = SessionState::default();
        parse_load_point(&mut prd, &mut st).unwrap();
        assert_eq!(st.hp_goc, 100);
        assert_eq!(st.mp_goc, 200);
        assert_eq!(st.dam_goc, 12);
        assert_eq!(st.hp_max, 120);
        assert_eq!(st.hp, 120);
        assert_eq!(st.mp_max, 200);
        assert_eq!(st.potential, 1200);
    }

    #[test]
    fn mob_packet_self_heals_on_attack_and_respawns_on_minus_13() {
        let mut st = SessionState::default();
        st.mobs.push(MobState {
            mob_id: 0,
            template_id: 39,
            hp: 0,
            max_hp: 50_000,
            x: 500,
            y: 336,
            x_first: 500,
            y_first: 336,
            status: 0,
            level_boss: 0,
            is_boss: false,
            is_die: true,
        });
        // Quái đánh người khác (-10) dù cờ local đang is_die -> tự hồi sống
        let mut rd10 = Reader::new(&[0u8]);
        handle_mob_packet(-10, &mut rd10, &mut st, 1000).unwrap();
        assert!(!st.mobs[0].is_die);
        assert_eq!(st.mobs[0].status, 5);
        assert_eq!(st.mobs[0].hp, 50_000);

        // Chết (-12) -> hồi sinh (-13)
        let mut rd12 = Reader::new(&[0u8]);
        handle_mob_packet(-12, &mut rd12, &mut st, 1200).unwrap();
        assert!(st.mobs[0].is_die);
        let mut live_buf = vec![0u8, 1u8, 0u8];
        live_buf.extend_from_slice(&60_000i64.to_be_bytes());
        let mut rd13 = Reader::new(&live_buf);
        handle_mob_packet(-13, &mut rd13, &mut st, 2000).unwrap();
        assert!(!st.mobs[0].is_die);
        assert_eq!(st.mobs[0].hp, 60_000);
        assert_eq!(st.mobs[0].status, 5);
    }
}
