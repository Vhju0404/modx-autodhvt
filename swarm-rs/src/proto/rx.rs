use std::io;
use std::sync::Arc;

use crate::proto::codec::{Packet, Reader};
use crate::proto::rx_map::{
    handle_map_info, handle_mob_packet, parse_load_point, parse_other_char, read_item_array, recount_potions,
};
use crate::proto::rx_static::{parse_item_new, parse_tile_set};
use crate::proto::rx_world::{handle_not_map, handle_sub_command, maybe_send_client_ok};
use crate::proto::tx;
use crate::state::*;
use crate::world::shared::SharedWorld;

/// Apply one decoded RX packet to `SessionState` & `SharedWorld`, returning immediate TX replies.
pub fn handle_packet(
    pkt: &Packet,
    st: &mut SessionState,
    world: &Arc<SharedWorld>,
    now_ms: i64,
) -> Vec<Packet> {
    let mut replies = Vec::new();
    if let Err(e) = dispatch_inner(pkt, st, world, now_ms, &mut replies) {
        let hex: String = pkt.data.iter().take(64).map(|b| format!("{:02x}", b)).collect();
        eprintln!("[RX PARSE ERR] cmd={} len={} err={} hex={}", pkt.cmd, pkt.data.len(), e, hex);
    }
    replies
}

fn dispatch_inner(
    pkt: &Packet,
    st: &mut SessionState,
    world: &Arc<SharedWorld>,
    now_ms: i64,
    replies: &mut Vec<Packet>,
) -> io::Result<()> {
    let mut rd = Reader::new(&pkt.data);
    match pkt.cmd {
        -29 => {
            let sub = rd.read_i8()?;
            if sub == 2 {
                let _link = rd.read_utf()?;
                let _ = rd.read_i8();
                st.client_info_ok = true;
            }
        }
        -28 => handle_not_map(&mut rd, st, world, now_ms, replies)?,
        -30 => handle_sub_command(&mut rd, st, world, replies)?,
        -87 => {
            let vc_data = rd.read_i8()?;
            if let Ok(mut m) = world.meta.write() {
                m.vs_data = vc_data;
                m.has_data = true;
            }
            st.pending_data = false;
            maybe_send_client_ok(st, replies);
        }
        12 => {
            let sub = rd.read_i8()?;
            if sub == 0 {
                let _ = parse_item_new(&mut rd, world, Some(1));
                st.pending_item = false;
                maybe_send_client_ok(st, replies);
            }
        }
        -82 => parse_tile_set(&mut rd, world)?,
        0 => {
            let n = rd.read_u8()? as usize;
            st.choose_chars.clear();
            for _ in 0..n {
                let pid = rd.read_i32()?;
                let name = rd.read_utf()?;
                let _head = rd.read_i16()?;
                let _body = rd.read_i16()?;
                let _leg = rd.read_i16()?;
                let _pow = rd.read_i64()?;
                st.choose_chars.push((pid, name));
            }
            st.phase = ScreenPhase::ChooseChar;
        }
        2 => {
            st.is_loading_map = false;
            st.phase = ScreenPhase::CreateChar;
        }
        42 => {
            st.is_loading_map = false;
            st.kyc_have_name = rd.read_i8().unwrap_or(0);
            st.phase = ScreenPhase::RegisterKyc;
        }
        -26 => {
            let text = rd.read_utf()?;
            st.is_loading_map = false;
            st.last_dialog = Some(text.clone());
            st.pending_maint_queue.push(text.clone());
            st.pending_dialog_queue.push(text);
        }
        -25 | 94 | 35 => {
            let text = rd.read_utf()?;
            st.last_info = Some(text.clone());
            st.pending_maint_queue.push(text.clone());
            st.pending_info_queue.push(text);
        }
        92 => {
            let speaker = rd.read_utf()?;
            let text = rd.read_utf()?;
            if speaker.is_empty() && !text.is_empty() {
                st.last_info = Some(text.clone());
                st.pending_maint_queue.push(text.clone());
                st.pending_info_queue.push(text);
            }
        }
        -24 => handle_map_info(&mut rd, &pkt.data, st, world, now_ms, replies)?,
        -42 => parse_load_point(&mut rd, st)?,
        -37 => {
            let act = rd.read_i8()?;
            if act == 0 {
                let _head = rd.read_i16()?;
                st.body = read_item_array(&mut rd)?;
            }
        }
        -36 => {
            let act = rd.read_i8()?;
            if act == 0 {
                st.bag = read_item_array(&mut rd)?;
                recount_potions(st, world);
            } else if act == 2 {
                let idx = rd.read_u8()? as usize;
                let qty = rd.read_i32()?;
                if let Some(slot) = st.bag.get_mut(idx) {
                    if qty <= 0 {
                        *slot = None;
                    } else if let Some(it) = slot {
                        it.quantity = qty;
                    }
                }
                recount_potions(st, world);
            }
        }
        -35 => {
            if rd.read_i8()? == 0 {
                st.box_items = read_item_array(&mut rd)?;
            }
        }
        -34 => {
            let act = rd.read_i8()?;
            if act == 0 {
                let _id = rd.read_i16()?;
                let _name = rd.read_utf()?;
                st.magic_tree.x = rd.read_i16()?;
                st.magic_tree.y = rd.read_i16()?;
                st.magic_tree.level = rd.read_i8()?;
                st.magic_tree.curr_peas = rd.read_i16()?;
                st.magic_tree.max_peas = rd.read_i16()?;
                st.magic_tree.present = true;
            } else if act == 1 {
                let mut opts = Vec::new();
                while rd.remaining() >= 2 {
                    if let Ok(s) = rd.read_utf() {
                        opts.push(s);
                    } else {
                        break;
                    }
                }
                if !opts.is_empty() {
                    st.menu = Some(MenuState {
                        npc_id: 4,
                        chat: String::new(),
                        options: opts,
                        is_magic_tree: true,
                        use_cmd22: true,
                    });
                }
            } else if act == 2 {
                st.magic_tree.curr_peas = rd.read_i16()?;
                let _secs = rd.read_i32()?;
            }
        }
        -44 => {
            st.shop_open = true;
            st.menu = None;
            st.shop_items.clear();
            let shop_type = rd.read_i8()?;
            let n_tabs = rd.read_u8()? as usize;
            for tab in 0..n_tabs {
                let _tab_name = rd.read_utf()?;
                if shop_type == 2 {
                    let _max_page = rd.read_u8()?;
                }
                let n_items = rd.read_u8()? as usize;
                for _ in 0..n_items {
                    let tid = rd.read_i16()?;
                    if tid == -1 {
                        continue;
                    }
                    let mut entry = ShopItemEntry {
                        tab: tab as u8,
                        template_id: tid,
                        buy_coin: 0,
                        buy_gold: 0,
                        is_buy_spec: false,
                        icon_spec: 0,
                        buy_spec: 0,
                        options: Vec::new(),
                    };
                    match shop_type {
                        8 => {
                            entry.buy_coin = rd.read_i32()?;
                            entry.buy_gold = rd.read_i32()?;
                            let _qty = rd.read_i32()?;
                        }
                        4 => {
                            let _reason = rd.read_utf()?;
                        }
                        0 => {
                            entry.buy_coin = rd.read_i32()?;
                            entry.buy_gold = rd.read_i32()?;
                        }
                        1 => {
                            let _pow = rd.read_i64()?;
                        }
                        2 => {
                            let _item_id = rd.read_i16()?;
                            entry.buy_coin = rd.read_i32()?;
                            entry.buy_gold = rd.read_i32()?;
                            let _buy_type = rd.read_i8()?;
                            let _qty = rd.read_i32()?;
                            let _is_me = rd.read_i8()?;
                        }
                        3 => {
                            entry.is_buy_spec = true;
                            entry.icon_spec = rd.read_i16()?;
                            entry.buy_spec = rd.read_i32()?;
                        }
                        _ => {}
                    }
                    let n_opt = rd.read_u8()? as usize;
                    for _ in 0..n_opt {
                        let oid = rd.read_i16()?;
                        let param = rd.read_i32()?;
                        if oid != -1 {
                            entry.options.push(ItemOption { id: oid, param });
                        }
                    }
                    let _new_item = rd.read_i8()?;
                    let has_part = rd.read_i8()?;
                    if has_part == 1 {
                        let _ = rd.read_i16()?;
                        let _ = rd.read_i16()?;
                        let _ = rd.read_i16()?;
                        let _ = rd.read_i16()?;
                    }
                    if shop_type == 2 {
                        let _ = rd.read_utf();
                    }
                    st.shop_items.push(entry);
                }
            }
        }
        -106 => {
            let icon_id = rd.read_i16()?;
            let secs = rd.read_i16()? as i64;
            if secs <= 0 {
                st.item_times.remove(&icon_id);
            } else {
                st.item_times.insert(icon_id, now_ms + secs * 1000);
            }
        }
        -69 => {
            st.max_stamina = rd.read_i16()?;
        }
        -68 => {
            st.stamina = rd.read_i16()?;
        }
        -64 => {
            let cid = rd.read_i32()?;
            let bag_id = rd.read_i16()?;
            if cid == st.char_id {
                st.bag_part = bag_id;
            }
        }
        -105 => {
            let max_time = rd.read_i16()?;
            let t_type = rd.read_i8()?;
            let wait_ms = if t_type == 0 {
                // TeaMobi tự chuyển map miễn phí sau ~maxTime+5s; để fallback +15s tránh trừ 1 ngọc.
                (max_time.clamp(1, 90) as i64) * 1000 + 15_000
            } else {
                600
            };
            st.transport_pending = true;
            st.transport_sent = false;
            st.transport_ready_at_ms = now_ms + wait_ms;
            st.transport_expire_at_ms = now_ms + wait_ms + 12_000;
        }
        -103 => {
            let act = rd.read_i8()?;
            if act == 1 {
                let cid = rd.read_i32()?;
                let flg = rd.read_i8()?;
                if cid == st.char_id {
                    st.c_flag = flg;
                }
            }
        }
        7 => {
            let sale_type = rd.read_i8()?;
            let sale_id = rd.read_i16()?;
            let _info = rd.read_utf()?;
            st.pending_sale_confirm = Some((sale_type, sale_id));
        }
        -43 => {
            let item_action = rd.read_i8()?;
            let where_loc = rd.read_i8()?;
            let index = rd.read_i8()?;
            let _info = rd.read_utf().unwrap_or_default();
            st.pending_drop_confirm = Some((item_action, where_loc, index));
        }
        122 => {
            let secs = rd.read_i16()?;
            if secs > 0 {
                st.login_delay_secs = Some(secs.min(180) as u64);
            }
        }
        125 => {
            let fusion = rd.read_i8()?;
            let cid = rd.read_i32()?;
            if cid == st.char_id {
                st.is_fused = fusion != 1;
                if fusion == 4 || fusion == 5 {
                    replies.push(tx::fusion(fusion));
                }
            }
        }
        40 => {
            let task_id = rd.read_i16()?;
            let index = rd.read_i8()?;
            let name = rd.read_utf()?;
            let detail = rd.read_utf()?;
            let n = rd.read_u8()? as usize;
            let mut sub_names = Vec::with_capacity(n);
            let mut sub_npc_ids = Vec::with_capacity(n);
            let mut sub_map_ids = Vec::with_capacity(n);
            for _ in 0..n {
                let sub = rd.read_utf()?;
                let npc_id = rd.read_i8()?;
                let map_id = rd.read_i16()?;
                let _content = rd.read_utf()?;
                sub_names.push(sub);
                sub_npc_ids.push(npc_id);
                sub_map_ids.push(map_id);
            }
            let count = rd.read_i16().unwrap_or(0);
            let mut sub_counts = Vec::with_capacity(n);
            for _ in 0..n {
                sub_counts.push(rd.read_i16().unwrap_or(-1));
            }
            st.task = TaskState {
                task_id,
                index,
                name,
                detail,
                sub_names,
                sub_npc_ids,
                sub_map_ids,
                sub_counts,
                count,
            };
        }
        41 => {
            st.task.index += 1;
            st.task.count = 0;
        }
        43 => {
            st.task.count = rd.read_i16()?;
        }
        46 => {
            let rx = rd.read_i16()?;
            let ry = rd.read_i16()?;
            st.cx = rx;
            st.cy = ry;
            st.cx_send = rx;
            st.cy_send = ry;
            st.reset_point_count += 1;
            st.last_reset_point_ms = now_ms;
        }
        38 => {
            let npc_id = rd.read_i16()?;
            let text = rd.read_utf()?;
            st.pending_info_queue.push(text.clone());
            st.popup_text = Some((npc_id, text));
        }
        -70 => {
            let _avatar = rd.read_i16()?;
            let chat = rd.read_utf()?;
            st.pending_info_queue.push(chat);
        }
        65 => {
            let _id = rd.read_i8()?;
            let text = rd.read_utf()?;
            let _time_sec = rd.read_i16().unwrap_or(0);
            if !text.is_empty() {
                st.pending_info_queue.push(text);
            }
        }
        32 => {
            let npc_id = rd.read_i16()?;
            let chat = rd.read_utf()?;
            let n = rd.read_u8()? as usize;
            let mut opts = Vec::with_capacity(n);
            for _ in 0..n {
                opts.push(rd.read_utf()?);
            }
            if !chat.is_empty() {
                st.pending_info_queue.push(chat.clone());
            }
            st.menu = Some(MenuState {
                npc_id,
                chat,
                options: opts,
                is_magic_tree: false,
                use_cmd22: false,
            });
        }
        33 => {
            let mut opts = Vec::new();
            while rd.remaining() >= 2 {
                if let Ok(s) = rd.read_utf() {
                    opts.push(s);
                } else {
                    break;
                }
            }
            if !opts.is_empty() && st.last_opened_npc_id >= 0 {
                st.menu = Some(MenuState {
                    npc_id: st.last_opened_npc_id,
                    chat: String::new(),
                    options: opts,
                    is_magic_tree: false,
                    use_cmd22: true,
                });
            }
        }
        -125 => {
            let title = rd.read_utf()?;
            let n = rd.read_u8()? as usize;
            let mut fields = Vec::with_capacity(n);
            for _ in 0..n {
                let fname = rd.read_utf()?;
                let _ftype = rd.read_i8()?;
                fields.push(fname);
            }
            st.client_input = Some(ClientInputState { title, fields });
        }
        -91 => {
            let n = rd.read_u8()? as usize;
            let mut entries = Vec::with_capacity(n);
            for _ in 0..n {
                let m = rd.read_utf()?;
                let p = rd.read_utf()?;
                entries.push((m, p));
            }
            st.capsule_maps = Some(entries);
        }
        -86 => {
            let action = rd.read_i8()?;
            match action {
                0 => {
                    let pid = rd.read_i32()?;
                    st.trade.pending_invite = Some(pid);
                }
                1 => {
                    let pid = rd.read_i32()?;
                    st.trade.open = true;
                    st.trade.partner_id = pid;
                    st.trade.friend_locked = false;
                    st.trade.friend_money = 0;
                    st.trade.friend_items.clear();
                    st.trade.closed_event = false;
                }
                2 => {
                    let _idx = rd.read_i8()?;
                }
                5 => {}
                6 => {
                    st.trade.friend_money = rd.read_i32()?;
                    st.trade.friend_items.clear();
                    let cnt = rd.read_i8()?.max(0) as usize;
                    for _ in 0..cnt {
                        let tid = rd.read_i16()?;
                        let qty = rd.read_i32()?;
                        let n_opt = rd.read_u8()? as usize;
                        for _ in 0..n_opt {
                            let _oid = rd.read_i16()?;
                            let _param = rd.read_i32()?;
                        }
                        st.trade.friend_items.push((tid, qty));
                    }
                    st.trade.friend_locked = true;
                }
                7 => {
                    st.trade.open = false;
                    st.trade.closed_event = true;
                }
                _ => {}
            }
        }
        -85 => {
            let sub = rd.read_i8()?;
            if sub == 0 {
                let len = rd.read_u16()? as usize;
                let png = rd.read_bytes(len)?.to_vec();
                let challenge = rd.read_utf().unwrap_or_default();
                st.captcha_seq = st.captcha_seq.wrapping_add(1).max(1);
                st.captcha = Some(CaptchaState { seq: st.captcha_seq, png_bytes: png, challenge });
            } else if sub == 2 {
                st.captcha = None;
            }
        }
        -111 => replies.push(tx::image_source_ack()),
        -110 => {
            if rd.read_i8()? == 1 {
                let _id = rd.read_i32()?;
                replies.push(tx::send_server_data_empty(-1));
            }
        }
        29 => {
            let n = rd.read_u8()? as usize;
            st.zones.clear();
            for _ in 0..n {
                let zid = rd.read_i8()?;
                let _pts = rd.read_i8()?;
                let num_p = rd.read_i8()?;
                let max_p = rd.read_i8()?;
                if rd.read_i8()? == 1 {
                    let _ = rd.read_utf()?;
                    let _ = rd.read_i32()?;
                    let _ = rd.read_utf()?;
                    let _ = rd.read_i32()?;
                }
                st.zones.push(ZoneEntry {
                    zone_id: zid,
                    num_players: num_p,
                    max_players: max_p,
                });
            }
            st.zones_updated_ms = now_ms;
        }
        -53 => {
            let cid = rd.read_i32()?;
            st.clan_id = cid;
            if cid != -1 {
                st.clan_name = rd.read_utf().unwrap_or_default();
            } else {
                st.clan_name.clear();
            }
        }
        -47 => {
            let n = rd.read_u8()? as usize;
            st.clan_candidates.clear();
            for _ in 0..n {
                let id = rd.read_i32()?;
                let name = rd.read_utf()?;
                let _slogan = rd.read_utf()?;
                let _img = rd.read_u8()?;
                let _pow = rd.read_utf()?;
                let _leader = rd.read_utf()?;
                let cur_mem = rd.read_u8()? as i32;
                let max_mem = rd.read_u8()? as i32;
                let _time = rd.read_i32()?;
                st.clan_candidates.push((id, name, cur_mem, max_mem));
            }
        }
        -3 => {
            let kind = rd.read_i8()?;
            let delta = rd.read_i32()? as i64;
            if kind == 0 || kind == 2 {
                st.power += delta;
            }
            if kind == 1 || kind == 2 {
                st.potential += delta;
            }
            if delta > 0 {
                st.last_exp_ms = now_ms;
                st.last_power_seen = st.power;
                // Chỉ dùng EXP làm ACK cho skill diện rộng không ghi mob_id; skill chỉ mục tiêu xác nhận thẳng qua -9/-12/45 (tránh MobMe làm nhiễu)
                if st.last_attack_mob_ids.is_empty() && st.last_attack_sent_ms > 0 && now_ms - st.last_attack_sent_ms <= 650 {
                    st.last_hit_confirm_ms = now_ms;
                }
            }
        }
        -9 | 45 | -12 | -75 | -13 | -11 | -10 => {
            handle_mob_packet(pkt.cmd, &mut rd, st, now_ms)?;
        }
        68 => {
            let imid = rd.read_i16()?;
            let tid = rd.read_i16()?;
            let x = rd.read_i16()?;
            let y = rd.read_i16()?;
            let pid = rd.read_i32()?;
            if pid == -2 {
                let _ = rd.read_i16();
            }
            if !st.items.iter().any(|i| i.item_map_id == imid) {
                st.items.push(ItemMapState {
                    item_map_id: imid,
                    template_id: tid,
                    x,
                    y,
                    player_id: pid,
                });
            }
        }
        -20 | -21 => {
            let imid = rd.read_i16()?;
            st.items.retain(|i| i.item_map_id != imid);
        }
        -5 => {
            let cid = rd.read_i32()?;
            let clan_id = rd.read_i32()?;
            if let Ok(oc) = parse_other_char(cid, clan_id, &mut rd) {
                if let Some(ex) = st.others.iter_mut().find(|c| c.char_id == cid) {
                    *ex = oc;
                } else {
                    st.others.push(oc);
                }
            }
        }
        -6 => {
            let cid = rd.read_i32()?;
            st.others.retain(|c| c.char_id != cid);
            if !st.has_other_rival_unit() {
                st.rival_attack_until_ms = 0;
            }
        }
        54 | -4 => {
            let cid = rd.read_i32()?;
            if st.is_rival_attacker(cid) {
                st.rival_attack_until_ms = now_ms + 8_000;
            }
        }
        -45 => {
            let sub = rd.read_i8()?;
            let cid = rd.read_i32()?;
            if matches!(sub, 4 | 20 | 21) && st.is_rival_attacker(cid) {
                st.rival_attack_until_ms = now_ms + 8_000;
            }
        }
        -7 => {
            let cid = rd.read_i32()?;
            let nx = rd.read_i16()?;
            let ny = rd.read_i16()?;
            if let Some(c) = st.others.iter_mut().find(|c| c.char_id == cid) {
                c.x = nx;
                c.y = ny;
            }
        }
        56 => {
            let cid = rd.read_i32()?;
            let hp = rd.read_i64()?;
            if cid == st.char_id {
                st.hp = hp;
                if hp > 0 {
                    st.is_die = false;
                }
            } else if let Some(c) = st.others.iter_mut().find(|c| c.char_id == cid) {
                c.hp = hp;
                if hp <= 0 {
                    c.is_die = true;
                }
            }
        }
        -17 => {
            st.is_die = true;
            st.hp = 0;
        }
        -16 => st.is_die = false,
        6 => {
            st.xu = rd.read_i64()?;
            st.luong = rd.read_i32()?;
            st.luong_khoa = rd.read_i32()?;
        }
        -107 => {
            let sub = rd.read_i8()?;
            if sub == 0 {
                st.pet.have_pet = false;
            } else if sub == 1 {
                st.pet.have_pet = true;
            } else if sub == 2 {
                st.pet.have_pet = true;
                st.pet.loaded = true;
                let _head = rd.read_i16()?;
                let n_body = rd.read_u8()? as usize;
                for _ in 0..n_body {
                    let tid = rd.read_i16()?;
                    if tid == -1 {
                        continue;
                    }
                    let _qty = rd.read_i32()?;
                    let _info = rd.read_utf()?;
                    let _content = rd.read_utf()?;
                    let n_opt = rd.read_u8()? as usize;
                    for _ in 0..n_opt {
                        let _oid = rd.read_u8()?;
                        let _param = rd.read_i16()?;
                    }
                }
                st.pet.hp = rd.read_i64()?;
                st.pet.hp_max = rd.read_i64()?;
                st.pet.mp = rd.read_i64()?;
                st.pet.mp_max = rd.read_i64()?;
                st.pet.dam = rd.read_i64()?;
                st.pet.name = rd.read_utf()?;
                let _str_lvl = rd.read_utf()?;
                st.pet.power = rd.read_i64()?;
                st.pet.tiem_nang = rd.read_i64()?;
                st.pet.status = rd.read_i8()?;
                st.pet.stamina = rd.read_i16()?;
                st.pet.max_stamina = rd.read_i16()?;
                st.pet.crit = rd.read_i8()? as i32;
                st.pet.def = rd.read_i64()? as i32;
            }
        }
        -51 => {
            let msg_type = rd.read_i8()?;
            let id = rd.read_i32()?;
            let player_id = rd.read_i32()?;
            let player_name = rd.read_utf()?;
            let _role = rd.read_i8()?;
            let _time = rd.read_i32()?;
            let mut receive = 0i8;
            let mut max_cap = 0i8;
            if msg_type == 0 {
                let _text = rd.read_utf()?;
                let _color = rd.read_i8().unwrap_or(0);
            } else if msg_type == 1 {
                receive = rd.read_i8()?;
                max_cap = rd.read_i8()?;
                let _is_new = rd.read_i8().unwrap_or(0);
            }
            if let Some(ex) = st.clan_messages.iter_mut().find(|m| m.id == id) {
                ex.receive = receive;
                ex.max_cap = max_cap;
            } else {
                if st.clan_messages.len() >= 48 {
                    st.clan_messages.remove(0);
                }
                st.clan_messages.push(ClanMsgEntry {
                    id,
                    msg_type,
                    player_id,
                    player_name,
                    receive,
                    max_cap,
                });
            }
        }
        _ => {}
    }
    Ok(())
}
