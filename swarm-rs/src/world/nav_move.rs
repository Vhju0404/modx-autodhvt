use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::{SessionState, Waypoint};
use crate::world::pathfind;
use crate::world::shared::{compute_bounded_step_y, is_air_map};

const ICON_TDLT_BUFF: i16 = 4387;

pub fn is_at_drop_threshold(cx: i16, cy: i16, tx: i16, ty: i16, map_h: i16, is_air: bool) -> bool {
    (is_air && map_h > 48 && cy >= map_h - 48 && (cx - tx).abs() <= 96) || (cx == tx && cy == ty)
}

pub fn can_fast_tdlt_blink(st: &SessionState, now_ms: i64) -> bool {
    st.has_item_time(ICON_TDLT_BUFF, now_ms)
        && st.reset_point_count < 2
        && (st.last_reset_point_ms == 0 || now_ms - st.last_reset_point_ms >= 8_000)
}

pub fn fast_nav_move_to(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    snap_floor: bool,
    max_hop_px: i16,
    now_ms: i64,
    out: &mut Vec<Packet>,
) -> bool {
    if !can_fast_tdlt_blink(st, now_ms) {
        return teleport_to_capped(st, dst_x, dst_y, snap_floor, max_hop_px, out);
    }
    let max_w = st.map_grid.as_ref().map(|g| (g.pxw() - 2).max(20)).unwrap_or(2000);
    let max_h = st.map_grid.as_ref().map(|g| (g.pxh() - 2).max(20)).unwrap_or(1000);
    let tx = dst_x.clamp(2, max_w);
    let air = is_air_map(st.map_id);
    let ty = if snap_floor && !air {
        st.map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, tx, dst_y))
            .unwrap_or(dst_y)
            .clamp(2, max_h)
    } else {
        dst_y.clamp(2, max_h)
    };
    st.cdir = if tx >= st.cx { 1 } else { -1 };
    st.cx = tx;
    st.cy = ty;
    st.cx_send = tx;
    st.cy_send = ty;
    let on_air = st
        .map_grid
        .as_ref()
        .map(|g| g.tile_type_at_pixel(&st.tile_types, tx, ty) == 0)
        .unwrap_or(false);
    out.push(tx::char_move(on_air, tx, Some(ty)));
    true
}

/// Anti-RESET_POINT bounded movement: uses tile-grid BFS + bounded hop (`<= 144px`, `<= 48px` after RESET_POINT)
/// and sends 1 clean `char_move` packet per tick so TeaMobi never rejects entry.
pub fn teleport_to(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    snap_floor: bool,
    out: &mut Vec<Packet>,
) -> bool {
    let cap = if st.reset_point_count >= 2 { 48 } else { 96 };
    teleport_to_capped(st, dst_x, dst_y, snap_floor, cap, out)
}

pub fn teleport_to_capped(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    snap_floor: bool,
    max_hop_px: i16,
    out: &mut Vec<Packet>,
) -> bool {
    let max_safe_hop: i16 = max_hop_px.clamp(24, 144);
    let max_w = st.map_grid.as_ref().map(|g| (g.pxw() - 2).max(20)).unwrap_or(2000);
    let max_h = st.map_grid.as_ref().map(|g| (g.pxh() - 2).max(20)).unwrap_or(1000);
    let tx = dst_x.clamp(2, max_w);
    let air = is_air_map(st.map_id);
    let ty = if snap_floor && !air {
        st.map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, tx, dst_y))
            .unwrap_or(dst_y)
            .clamp(2, max_h)
    } else {
        dst_y.clamp(2, max_h)
    };

    let dx = tx - st.cx;
    let dy = ty - st.cy;
    let adx = dx.abs();
    let ady = dy.abs();

    if st.cy > max_h || st.cx > max_w {
        let nx = if st.cx > max_w { (st.cx - max_safe_hop).max(max_w) } else { st.cx };
        let ny = if st.cy > max_h { (st.cy - max_safe_hop).max(max_h) } else { st.cy };
        st.cdir = if nx >= st.cx { 1 } else { -1 };
        let y_changed = ny != st.cy;
        st.cx = nx;
        st.cy = ny;
        st.cx_send = nx;
        st.cy_send = ny;
        out.push(tx::char_move(true, nx, if y_changed { Some(ny) } else { None }));
        return false;
    }

    if !air {
        if let Some(grid) = st.map_grid.as_ref() {
            if let Some((bfs_x, bfs_y, bfs_reached)) =
                pathfind::find_next_hop(grid, &st.tile_types, st.cx, st.cy, tx, ty, max_safe_hop)
            {
                if !bfs_reached {
                    let nx = bfs_x
                        .clamp(st.cx.saturating_sub(max_safe_hop), st.cx.saturating_add(max_safe_hop))
                        .clamp(2, max_w);
                    let ny = bfs_y
                        .clamp(st.cy.saturating_sub(max_safe_hop), st.cy.saturating_add(max_safe_hop))
                        .clamp(2, max_h);
                    if (nx - st.cx).abs() > 2 || (ny - st.cy).abs() > 2 {
                        st.cdir = if nx >= st.cx { 1 } else { -1 };
                        let y_changed = ny != st.cy;
                        st.cx = nx;
                        st.cy = ny;
                        st.cx_send = nx;
                        st.cy_send = ny;
                        let on_air = grid.tile_type_at_pixel(&st.tile_types, nx, ny) == 0;
                        out.push(tx::char_move(on_air, nx, if y_changed { Some(ny) } else { None }));
                        return false;
                    }
                }
            } else if adx > max_safe_hop || ady > max_safe_hop {
                let cur_surface_y = grid.find_floor_y(&st.tile_types, st.cx, 24);
                if cur_surface_y > 0 && st.cy > cur_surface_y {
                    // Đang chìm dưới mặt sàn: leo thẳng đứng lên trước khi dịch ngang (tránh kẹt dốc Map 47).
                    let ny = (st.cy - max_safe_hop).max(cur_surface_y).clamp(2, max_h);
                    let y_changed = ny != st.cy;
                    st.cy = ny;
                    st.cx_send = st.cx;
                    st.cy_send = ny;
                    out.push(tx::char_move(true, st.cx, if y_changed { Some(ny) } else { None }));
                    return false;
                }
                let nx = (st.cx + dx.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_w);
                let raw_ny = (st.cy + dy.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_h);
                let mid_x = (st.cx + nx) / 2;
                let surface_y = grid
                    .find_floor_y(&st.tile_types, nx, 24)
                    .min(grid.find_floor_y(&st.tile_types, mid_x, 24));
                let ny = compute_bounded_step_y(st.cy, raw_ny, surface_y, max_safe_hop, false, air).clamp(2, max_h);
                st.cdir = if nx >= st.cx { 1 } else { -1 };
                let y_changed = ny != st.cy;
                st.cx = nx;
                st.cy = ny;
                st.cx_send = nx;
                st.cy_send = ny;
                let on_air = grid.tile_type_at_pixel(&st.tile_types, nx, ny) == 0;
                out.push(tx::char_move(on_air, nx, if y_changed { Some(ny) } else { None }));
                return false;
            }
        } else if adx > max_safe_hop || ady > max_safe_hop {
            let nx = (st.cx + dx.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_w);
            let ny = (st.cy + dy.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_h);
            st.cdir = if nx >= st.cx { 1 } else { -1 };
            let y_changed = ny != st.cy;
            st.cx = nx;
            st.cy = ny;
            st.cx_send = nx;
            st.cy_send = ny;
            out.push(tx::char_move(false, nx, if y_changed { Some(ny) } else { None }));
            return false;
        }
    } else if adx > max_safe_hop || ady > max_safe_hop {
        let nx = (st.cx + dx.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_w);
        let ny = (st.cy + dy.clamp(-max_safe_hop, max_safe_hop)).clamp(2, max_h);
        st.cdir = if nx >= st.cx { 1 } else { -1 };
        let y_changed = ny != st.cy;
        st.cx = nx;
        st.cy = ny;
        st.cx_send = nx;
        st.cy_send = ny;
        out.push(tx::char_move(true, nx, if y_changed { Some(ny) } else { None }));
        return false;
    }

    let nx = tx.clamp(st.cx.saturating_sub(max_safe_hop), st.cx.saturating_add(max_safe_hop)).clamp(2, max_w);
    let ny = ty.clamp(st.cy.saturating_sub(max_safe_hop), st.cy.saturating_add(max_safe_hop)).clamp(2, max_h);
    let arrived = nx == tx && ny == ty;
    st.cdir = if nx >= st.cx { 1 } else { -1 };
    st.cx = nx;
    st.cy = ny;
    st.cx_send = nx;
    st.cy_send = ny;

    let on_air = st
        .map_grid
        .as_ref()
        .map(|g| g.tile_type_at_pixel(&st.tile_types, nx, ny) == 0)
        .unwrap_or(false);

    out.push(tx::char_move(on_air, nx, Some(ny)));
    arrived
}

/// Mirror `MapRouter.ComputePortalTarget`: stays inside `[minX..maxX, minY..maxY]`, respects engine
/// `Char.cs:2423` `[10..pxw-10]` bounds, and cycles both X and Y across probe modes (including ceiling portals).
pub fn compute_portal_target(
    min_x: i16,
    min_y: i16,
    max_x: i16,
    max_y: i16,
    is_enter: bool,
    is_offline: bool,
    map_w: i16,
    floor_y: i16,
    probe_mode: u8,
) -> (i16, i16) {
    let mut safe_lo_x = if max_x >= 10 { min_x.max(10) } else { min_x };
    let mut safe_hi_x = if map_w > 20 && min_x <= map_w - 10 {
        max_x.min(map_w - 10)
    } else {
        max_x
    };
    if safe_lo_x > safe_hi_x {
        safe_lo_x = min_x;
        safe_hi_x = max_x;
    }

    let is_left_edge = !is_enter && !is_offline && max_x <= 60;
    let is_right_edge = !is_enter && !is_offline && map_w > 120 && min_x >= map_w - 60;
    let tx = if is_left_edge {
        match probe_mode {
            2 => ((min_x + max_x) / 2).clamp(safe_lo_x, safe_hi_x),
            _ => (max_x - 4).clamp(safe_lo_x, safe_hi_x),
        }
    } else if is_right_edge {
        match probe_mode {
            2 => ((min_x + max_x) / 2).clamp(safe_lo_x, safe_hi_x),
            _ => (min_x + 4).clamp(safe_lo_x, safe_hi_x),
        }
    } else {
        ((min_x + max_x) / 2).clamp(safe_lo_x, safe_hi_x)
    };

    let floor_inside = !is_enter && !is_offline && floor_y >= min_y && floor_y <= max_y;
    let eff_max_y = if floor_inside { floor_y } else { max_y };
    let mid_y = (min_y + eff_max_y) / 2;
    let ty = match probe_mode {
        1 => {
            if floor_inside {
                floor_y
            } else if eff_max_y > min_y + 24 {
                (eff_max_y - 12).clamp(min_y, eff_max_y)
            } else {
                (eff_max_y - 2).clamp(min_y, eff_max_y)
            }
        }
        2 => {
            if eff_max_y > min_y + 4 {
                (min_y + 2).clamp(min_y, eff_max_y)
            } else {
                mid_y
            }
        }
        _ => mid_y,
    };
    (tx, ty)
}

pub fn is_inside_wp(cx: i16, cy: i16, wp: &Waypoint, map_id: u16) -> bool {
    if (map_id == 47 || is_air_map(map_id)) && cy <= wp.min_y + wp.max_y && cx > wp.min_x && cx < wp.max_x {
        return true;
    }
    cx >= wp.min_x && cx <= wp.max_x && cy >= wp.min_y && cy <= wp.max_y
}
