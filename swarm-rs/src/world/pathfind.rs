use std::collections::VecDeque;

use crate::world::shared::{MapGrid, TILE_SIZE, T_TOP};

pub const T_LEFT: i32 = 4;
pub const T_RIGHT: i32 = 8;
pub const T_SOLIDGROUND: i32 = 4096;
pub const T_BOTTOM: i32 = 8192;
pub const T_DIE: i32 = 16384;

const SOLID_MASK: i32 = T_LEFT | T_RIGHT | T_SOLIDGROUND | T_BOTTOM | T_DIE;
const MAX_GRID_CELLS: usize = 65_536;

pub fn is_blocked_tile(grid: &MapGrid, types: &[i32], gx: i32, gy: i32, block_top: bool) -> bool {
    let tmw = grid.tmw as i32;
    let tmh = grid.tmh as i32;
    if gx < 0 || gy < 0 || gx >= tmw || gy >= tmh {
        return true;
    }
    let idx = (gy as usize) * (grid.tmw as usize) + (gx as usize);
    let Some(&t) = types.get(idx) else { return true };
    if (t & SOLID_MASK) != 0 {
        return true;
    }
    if block_top && (t & T_TOP) != 0 {
        return true;
    }
    false
}

pub fn is_segment_clear(
    grid: &MapGrid,
    types: &[i32],
    x0: i16,
    y0: i16,
    x1: i16,
    y1: i16,
    block_top: bool,
) -> bool {
    let tmw = grid.tmw as i32;
    let tmh = grid.tmh as i32;
    if tmw <= 0 || tmh <= 0 {
        return true;
    }
    let dx = (x1 as i32) - (x0 as i32);
    let dy = (y1 as i32) - (y0 as i32);
    let dist = dx.abs().max(dy.abs());
    let steps = ((dist + 11) / 12).max(1);
    for s in 1..=steps {
        let px = (x0 as i32) + (dx * s) / steps;
        let py = (y0 as i32) + (dy * s) / steps;
        let gx = (px / (TILE_SIZE as i32)).clamp(0, tmw - 1);
        let gy = ((py - 1).max(0) / (TILE_SIZE as i32)).clamp(0, tmh - 1);
        if is_blocked_tile(grid, types, gx, gy, block_top) {
            return false;
        }
    }
    true
}

/// Mirror `TilePathfinder.TryComputeNextHop`: 2-pass tile-grid BFS + line-of-sight hop smoothing
/// so bots cleanly navigate around solid walls/ceilings/floors on Map 69/71/73 without RESET_POINT.
pub fn find_next_hop(
    grid: &MapGrid,
    types: &[i32],
    cur_x: i16,
    cur_y: i16,
    dst_x: i16,
    dst_y: i16,
    max_hop_px: i16,
) -> Option<(i16, i16, bool)> {
    let total = (grid.tmw as usize).saturating_mul(grid.tmh as usize);
    if total == 0 || total > MAX_GRID_CELLS || types.len() < total {
        return None;
    }
    let hop = max_hop_px.clamp(24, 144);
    let dx = (dst_x - cur_x).abs();
    let dy = (dst_y - cur_y).abs();
    if dx <= 4 && dy <= 4 {
        return Some((dst_x, dst_y, true));
    }
    let is_axis_or_tiny = dx <= 16 || dy <= 16 || (dx <= 24 && dy <= 24);
    let seg_block_top = dst_y >= cur_y;
    if is_axis_or_tiny
        && dx <= hop
        && dy <= hop
        && is_segment_clear(grid, types, cur_x, cur_y, dst_x, dst_y, seg_block_top)
    {
        return Some((dst_x, dst_y, true));
    }
    // Single cycle-free directed graph: SOLID_MASK always blocked; T_TOP is one-way jump-through
    // (allowed ONLY when stepping UP dy==-1, never downward/sideways into underground dirt).
    bfs_hop(grid, types, cur_x, cur_y, dst_x, dst_y, hop, false)
}

fn find_nearest_open(grid: &MapGrid, types: &[i32], gx: i32, gy: i32, block_top: bool) -> Option<(i32, i32)> {
    if !is_blocked_tile(grid, types, gx, gy, block_top) {
        return Some((gx, gy));
    }
    for ny in (0..gy).rev() {
        if !is_blocked_tile(grid, types, gx, ny, block_top) {
            return Some((gx, ny));
        }
    }
    let tmw = grid.tmw as i32;
    for dx in 1i32..=6 {
        for nx in [gx - dx, gx + dx] {
            if nx < 0 || nx >= tmw {
                continue;
            }
            for ny in (0..=gy).rev() {
                if !is_blocked_tile(grid, types, nx, ny, block_top) {
                    return Some((nx, ny));
                }
            }
        }
    }
    for r in 1i32..=3 {
        for dy in -r..=r {
            for dx in -r..=r {
                if dx.abs() + dy.abs() != r {
                    continue;
                }
                let nx = gx + dx;
                let ny = gy + dy;
                if !is_blocked_tile(grid, types, nx, ny, block_top) {
                    return Some((nx, ny));
                }
            }
        }
    }
    None
}

fn bfs_hop(
    grid: &MapGrid,
    types: &[i32],
    cur_x: i16,
    cur_y: i16,
    dst_x: i16,
    dst_y: i16,
    hop: i16,
    block_top: bool,
) -> Option<(i16, i16, bool)> {
    let tmw = grid.tmw as i32;
    let tmh = grid.tmh as i32;
    let start_gx = ((cur_x as i32) / (TILE_SIZE as i32)).clamp(0, tmw - 1);
    let start_gy = (((cur_y as i32) - 1).max(0) / (TILE_SIZE as i32)).clamp(0, tmh - 1);
    let goal_gx = ((dst_x as i32) / (TILE_SIZE as i32)).clamp(0, tmw - 1);
    let goal_gy = (((dst_y as i32) - 1).max(0) / (TILE_SIZE as i32)).clamp(0, tmh - 1);

    let (sx, sy) = find_nearest_open(grid, types, start_gx, start_gy, true)
        .or_else(|| find_nearest_open(grid, types, start_gx, start_gy, false))?;
    let (ex, ey) = find_nearest_open(grid, types, goal_gx, goal_gy, true)
        .or_else(|| find_nearest_open(grid, types, goal_gx, goal_gy, false))?;

    let total = (tmw as usize) * (tmh as usize);
    let start_idx = (sy as usize) * (tmw as usize) + (sx as usize);
    let goal_idx = (ey as usize) * (tmw as usize) + (ex as usize);
    let max_px_x = (grid.pxw() - 2).max(TILE_SIZE);
    let max_px_y = (grid.pxh() - 2).max(TILE_SIZE);
    if start_idx == goal_idx {
        return Some((dst_x, dst_y, true));
    }
    // If standing inside a blocked border/wall cell (e.g. Map 65 right-edge spawn), step out into (sx, sy) first.
    if sx != start_gx || sy != start_gy {
        let esc_x = if sx == start_gx {
            cur_x.clamp(2, max_px_x)
        } else {
            ((sx as i16) * TILE_SIZE + 12).clamp(2, max_px_x)
        };
        let esc_py = if (types[start_idx] & T_TOP) != 0 {
            (sy as i16) * TILE_SIZE
        } else {
            ((sy as i16) + 1) * TILE_SIZE
        };
        let esc_y = esc_py.clamp(2, max_px_y);
        if (esc_x - cur_x).abs() > 4 || (esc_y - cur_y).abs() > 4 {
            return Some((esc_x, esc_y, false));
        }
    }

    let mut parent = vec![usize::MAX; total];
    let mut queue = VecDeque::with_capacity(256);
    parent[start_idx] = start_idx;
    queue.push_back(start_idx);

    let mut found = false;
    while let Some(u) = queue.pop_front() {
        if u == goal_idx {
            found = true;
            break;
        }
        let ux = (u % (tmw as usize)) as i32;
        let uy = (u / (tmw as usize)) as i32;
        for (dx, dy) in [(-1, 0), (1, 0), (0, -1), (0, 1)] {
            let vx = ux + dx;
            let vy = uy + dy;
            if vx < 0 || vy < 0 || vx >= tmw || vy >= tmh {
                continue;
            }
            let v = (vy as usize) * (tmw as usize) + (vx as usize);
            if parent[v] != usize::MAX {
                continue;
            }
            let block_t_top_edge = block_top || dy != -1;
            if is_blocked_tile(grid, types, vx, vy, block_t_top_edge) {
                continue;
            }
            parent[v] = u;
            queue.push_back(v);
        }
    }
    if !found {
        return None;
    }

    let mut path = Vec::with_capacity(64);
    let mut cur = goal_idx;
    while cur != start_idx {
        path.push(cur);
        cur = parent[cur];
    }
    path.reverse();

    let safe_hop = hop.min(120);
    // Strict orthogonal run-length smoothing: merge consecutive cells along the first step's axis only
    // so we NEVER cut diagonally through cliff corners (Map 63/65/71 RESET_POINT root cause).
    let first = path[0];
    let first_dx = (first % (tmw as usize)) as i32 - sx;
    let first_dy = (first / (tmw as usize)) as i32 - sy;
    let mut best_i = 0usize;
    for (i, &cell) in path.iter().enumerate() {
        let cx_tile = (cell % (tmw as usize)) as i32;
        let cy_tile = (cell / (tmw as usize)) as i32;
        if first_dx != 0 && cy_tile != sy {
            break;
        }
        if first_dy != 0 && cx_tile != sx {
            break;
        }
        let px = ((cx_tile as i16) * TILE_SIZE + 12).clamp(2, max_px_x);
        let raw_py = if (types[cell] & T_TOP) != 0 {
            (cy_tile as i16) * TILE_SIZE
        } else {
            ((cy_tile as i16) + 1) * TILE_SIZE
        };
        let py = raw_py.clamp(2, max_px_y);
        if (px - cur_x).abs() <= safe_hop && (py - cur_y).abs() <= safe_hop {
            best_i = i;
        } else {
            break;
        }
    }

    if best_i + 1 == path.len()
        && (dst_x - cur_x).abs() <= hop
        && (dst_y - cur_y).abs() <= hop
        && ((dst_x - cur_x).abs() <= 24 || (dst_y - cur_y).abs() <= 24)
        && is_segment_clear(grid, types, cur_x, cur_y, dst_x, dst_y, block_top)
    {
        return Some((dst_x, dst_y, true));
    }

    let cell = path[best_i];
    let cx_tile = (cell % (tmw as usize)) as i16;
    let cy_tile = (cell / (tmw as usize)) as i16;
    let nx = (cx_tile * TILE_SIZE + 12).clamp(2, max_px_x);
    let chosen_py = if (types[cell] & T_TOP) != 0 {
        cy_tile * TILE_SIZE
    } else {
        (cy_tile + 1) * TILE_SIZE
    };
    let ny = chosen_py.clamp(2, max_px_y);
    if (nx - cur_x).abs() <= 2 && (ny - cur_y).abs() <= 2 {
        return None;
    }
    Some((nx, ny, false))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bfs_routes_over_vertical_wall_like_map71_without_clipping_solid() {
        // 40x20 grid (960x480px) with solid floor at row 19 and tall solid wall at col 20 (rows 6..=18)
        let tmw = 40u16;
        let tmh = 20u16;
        let grid = MapGrid { tmw, tmh, maps: vec![0; (tmw * tmh) as usize] };
        let mut types = vec![0i32; (tmw * tmh) as usize];
        for x in 0..tmw as usize {
            types[19 * tmw as usize + x] = T_TOP | T_SOLIDGROUND;
        }
        for y in 6..=18 {
            types[y * tmw as usize + 20] = T_SOLIDGROUND | T_LEFT | T_RIGHT;
        }

        // Start right of wall (700, 456), goal left of wall (24, 456)
        let mut cx = 700i16;
        let mut cy = 456i16;
        let mut reached = false;
        for _ in 0..25 {
            let (nx, ny, done) = find_next_hop(&grid, &types, cx, cy, 24, 456, 180).expect("path exists");
            assert!((nx - cx).abs() <= 180 && (ny - cy).abs() <= 180, "hop exceeded 180px: ({cx},{cy})->({nx},{ny})");
            assert!(is_segment_clear(&grid, &types, cx, cy, nx, ny, true), "clipped solid wall: ({cx},{cy})->({nx},{ny})");
            cx = nx;
            cy = ny;
            if done {
                reached = true;
                break;
            }
        }
        assert!(reached, "failed to reach goal around wall, stopped at ({cx},{cy})");
        assert_eq!((cx, cy), (24, 456));
    }

    #[test]
    fn bfs_never_cuts_cliff_corner_diagonally_like_map63() {
        // Cliff plateau at cols 0..=10 (rows 14..=19 solid), drop shaft at cols 11..=15
        let tmw = 20u16;
        let tmh = 20u16;
        let grid = MapGrid { tmw, tmh, maps: vec![0; (tmw * tmh) as usize] };
        let mut types = vec![0i32; (tmw * tmh) as usize];
        for y in 14..20 {
            for x in 0..=10 {
                types[y * tmw as usize + x] = T_SOLIDGROUND | T_TOP;
            }
        }
        // Standing on cliff edge (228, 336) going to (276, 432): first hop MUST clear horizontally (dy==0), NOT cut diagonally!
        let (nx, ny, done) = find_next_hop(&grid, &types, 228, 336, 276, 432, 120).expect("cliff path");
        assert!(!done);
        assert_eq!(ny, 336, "must walk horizontally off cliff before dropping, got ({nx},{ny})");
        assert!(nx > 228, "must move right toward shaft, got ({nx},{ny})");
    }

    #[test]
    fn bfs_never_emits_zero_hop_on_t_top_platform_and_jumps_up_only() {
        let tmw = 20u16;
        let tmh = 20u16;
        let grid = MapGrid { tmw, tmh, maps: vec![0; (tmw * tmh) as usize] };
        let mut types = vec![0i32; (tmw * tmh) as usize];
        // One-way T_TOP bridge at row 12 (y=288), solid ground at row 19
        for x in 0..tmw as usize {
            types[19 * tmw as usize + x] = T_SOLIDGROUND | T_TOP;
            if x >= 4 && x <= 16 {
                types[12 * tmw as usize + x] = T_TOP;
            }
        }
        // Standing on bridge (252, 288) going to (48, 456): must NEVER return zero-hop (252, 288)
        let (nx, ny, _) = find_next_hop(&grid, &types, 252, 288, 48, 456, 72).expect("path around bridge");
        assert!((nx - 252).abs() > 2 || (ny - 288).abs() > 2, "must not stall with zero-hop at ({nx},{ny})");
        // Below bridge (252, 336) jumping up onto bridge (252, 264): allowed via dy==-1
        let (ux, uy, _) = find_next_hop(&grid, &types, 252, 336, 252, 264, 72).expect("jump up through T_TOP");
        assert_eq!(ux, 252);
        assert!(uy < 336);
    }
}
