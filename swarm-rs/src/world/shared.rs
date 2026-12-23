use std::collections::HashMap;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};

pub const TILE_SIZE: i16 = 24;
pub const T_TOP: i32 = 2;

#[allow(dead_code)]
#[derive(Clone, Debug)]
pub struct SkillMeta {
    pub skill_id: i16,
    pub template_id: i8,
    pub name: String,
    pub skill_type: i8, // 1=attack, 2=buff/support, 3=special, 4=passive
    pub mana_use_type: i8,
    pub mana_use: i16,
    pub cooldown_ms: i32,
    pub dx: i16,
    pub dy: i16,
    pub max_fight: i8,
    pub damage: i16,
}

#[allow(dead_code)]
#[derive(Clone, Debug)]
pub struct ItemTemplateMeta {
    pub id: i16,
    pub item_type: i8, // 0=ao,1=quan,2=gang,3=giay,4=rada,6=dau,12=ngoc...
    pub gender: i8,
    pub name: String,
    pub str_require: i32,
    pub icon_id: i16,
}

#[allow(dead_code)]
#[derive(Clone, Debug)]
pub struct MobTemplateMeta {
    pub id: i16,
    pub mob_type: i8,
    pub name: String,
    pub hp: i64,
}

#[allow(dead_code)]
#[derive(Clone, Debug)]
pub struct NpcTemplateMeta {
    pub id: i8,
    pub name: String,
}

#[derive(Clone, Default)]
pub struct TileSetTable {
    /// `sets[tile_id - 1]` = list of `(type_bitmask, tile_indices)`.
    pub sets: Vec<Vec<(i32, Vec<u8>)>>,
}

impl TileSetTable {
    pub fn build_types(&self, tile_id: i8, maps: &[u8]) -> Vec<i32> {
        let mut types = vec![0i32; maps.len()];
        let idx = (tile_id as i32) - 1;
        if idx < 0 || (idx as usize) >= self.sets.len() {
            return types;
        }
        let rules = &self.sets[idx as usize];
        for (i, &cell) in maps.iter().enumerate() {
            let mut mask = 0i32;
            for (bit, indices) in rules {
                if indices.contains(&cell) {
                    mask |= *bit;
                }
            }
            types[i] = mask;
        }
        types
    }
}

#[derive(Clone)]
pub struct MapGrid {
    pub tmw: u16,
    pub tmh: u16,
    pub maps: Vec<u8>,
}

impl MapGrid {
    pub fn pxw(&self) -> i16 {
        (self.tmw as i16).saturating_mul(TILE_SIZE)
    }

    pub fn pxh(&self) -> i16 {
        (self.tmh as i16).saturating_mul(TILE_SIZE)
    }

    pub fn tile_type_at_pixel(&self, types: &[i32], px: i16, py: i16) -> i32 {
        if px < 0 || py < 0 || self.tmw == 0 || self.tmh == 0 {
            return 0;
        }
        let tx = (px / TILE_SIZE) as usize;
        let ty = (py / TILE_SIZE) as usize;
        if tx >= self.tmw as usize || ty >= self.tmh as usize {
            return 0;
        }
        types.get(ty * self.tmw as usize + tx).copied().unwrap_or(0)
    }

    /// Mirror `GameOps.FindFloorY(x, refY)`: nearest `T_TOP` surface tile.
    pub fn find_floor_y(&self, types: &[i32], x: i16, ref_y: i16) -> i16 {
        let pxw = self.pxw();
        let pxh = self.pxh();
        if pxw <= 0 || pxh <= 0 || types.is_empty() {
            return ref_y;
        }
        let cx = x.clamp(TILE_SIZE, (pxw - TILE_SIZE).max(TILE_SIZE));
        let start_y = ((ref_y.clamp(TILE_SIZE, pxh - TILE_SIZE)) / TILE_SIZE) * TILE_SIZE;

        let mut y = start_y;
        while y < pxh - TILE_SIZE {
            if (self.tile_type_at_pixel(types, cx, y) & T_TOP) == T_TOP {
                return y;
            }
            y += TILE_SIZE;
        }
        let mut y2 = start_y;
        while y2 >= TILE_SIZE {
            if (self.tile_type_at_pixel(types, cx, y2) & T_TOP) == T_TOP {
                return y2;
            }
            y2 -= TILE_SIZE;
        }
        ref_y
    }
}

/// Mirror `GameOps.ComputeSafeStepY` (Vực maima [12] cliff-clear + exact portal snap + air map).
pub fn compute_safe_step_y(raw_y: i16, surface_y: i16, is_final_exact: bool, is_air_map: bool) -> i16 {
    if is_final_exact || is_air_map {
        return raw_y;
    }
    if surface_y > 0 && surface_y < raw_y {
        surface_y
    } else {
        raw_y
    }
}

pub fn compute_bounded_step_y(
    cur_y: i16,
    raw_y: i16,
    surface_y: i16,
    max_step_px: i16,
    is_final_exact: bool,
    is_air_map: bool,
) -> i16 {
    let step = max_step_px.max(24);
    let mut y = raw_y;
    if !is_final_exact && !is_air_map && surface_y > 0 && surface_y < raw_y && cur_y - surface_y <= step {
        y = surface_y;
    }
    y.clamp(cur_y.saturating_sub(step), cur_y.saturating_add(step))
}

pub fn is_air_map(map_id: u16) -> bool {
    matches!(map_id, 45 | 46 | 48)
}

pub fn is_offline_map(map_id: u16) -> bool {
    matches!(map_id, 21 | 22 | 23 | 39 | 40 | 41)
}

#[derive(Default)]
pub struct StaticMeta {
    pub vs_data: i8,
    pub vs_map: i8,
    pub vs_skill: i8,
    pub vs_item: i8,
    pub has_data: bool,
    pub has_map: bool,
    pub has_skill: bool,
    pub has_item: bool,
    pub map_names: Vec<String>,
    pub npcs: HashMap<i8, NpcTemplateMeta>,
    pub mobs: HashMap<i16, MobTemplateMeta>,
    pub skills: HashMap<i16, SkillMeta>,
    pub items: HashMap<i16, ItemTemplateMeta>,
}

/// Read-only / write-once shared data across ALL sessions in the process (`Arc<SharedWorld>`).
#[allow(dead_code)]
pub struct SharedWorld {
    pub assets_res_dir: PathBuf,
    pub info_blob: Vec<u8>,
    pub tile_sets: RwLock<TileSetTable>,
    pub map_grids: RwLock<HashMap<u16, Arc<MapGrid>>>,
    pub meta: RwLock<StaticMeta>,
}

impl SharedWorld {
    pub fn load(assets_res_dir: &Path) -> Arc<Self> {
        let info_path = assets_res_dir.join("info");
        let info_blob = fs::read(&info_path).unwrap_or_default();

        let mut grids = HashMap::new();
        let mymap_dir = assets_res_dir.join("mymap");
        if let Ok(entries) = fs::read_dir(&mymap_dir) {
            for ent in entries.flatten() {
                if let Some(name) = ent.file_name().to_str() {
                    if let Ok(map_id) = name.parse::<u16>() {
                        if let Ok(raw) = fs::read(ent.path()) {
                            if raw.len() >= 2 {
                                let tmw = raw[0] as u16;
                                let tmh = raw[1] as u16;
                                let need = (tmw as usize) * (tmh as usize);
                                if raw.len() >= 2 + need {
                                    grids.insert(
                                        map_id,
                                        Arc::new(MapGrid {
                                            tmw,
                                            tmh,
                                            maps: raw[2..2 + need].to_vec(),
                                        }),
                                    );
                                }
                            }
                        }
                    }
                }
            }
        }

        Arc::new(Self {
            assets_res_dir: assets_res_dir.to_path_buf(),
            info_blob,
            tile_sets: RwLock::new(TileSetTable::default()),
            map_grids: RwLock::new(grids),
            meta: RwLock::new(StaticMeta::default()),
        })
    }

    pub fn get_map_grid(&self, map_id: u16) -> Option<Arc<MapGrid>> {
        self.map_grids.read().ok()?.get(&map_id).cloned()
    }

    pub fn store_map_grid(&self, map_id: u16, tmw: u16, tmh: u16, maps: Vec<u8>) -> Arc<MapGrid> {
        let grid = Arc::new(MapGrid { tmw, tmh, maps });
        if let Ok(mut w) = self.map_grids.write() {
            w.insert(map_id, grid.clone());
        }
        grid
    }

    pub fn has_tile_sets(&self) -> bool {
        self.tile_sets.read().map(|ts| !ts.sets.is_empty()).unwrap_or(false)
    }

    pub fn build_tile_types(&self, tile_id: i8, grid: &MapGrid) -> Vec<i32> {
        self.tile_sets
            .read()
            .map(|ts| ts.build_types(tile_id, &grid.maps))
            .unwrap_or_else(|_| vec![0; grid.maps.len()])
    }

    pub fn item_name(&self, tpl_id: i16) -> String {
        self.meta
            .read()
            .ok()
            .and_then(|m| m.items.get(&tpl_id).map(|t| t.name.clone()))
            .unwrap_or_default()
    }

    pub fn item_type(&self, tpl_id: i16) -> i8 {
        self.meta
            .read()
            .ok()
            .and_then(|m| m.items.get(&tpl_id).map(|t| t.item_type))
            .unwrap_or(-1)
    }

    pub fn item_icon_id(&self, tpl_id: i16) -> i16 {
        self.meta
            .read()
            .ok()
            .and_then(|m| m.items.get(&tpl_id).map(|t| t.icon_id))
            .unwrap_or(-1)
    }

    pub fn mob_name(&self, tpl_id: i16) -> String {
        self.meta
            .read()
            .ok()
            .and_then(|m| m.mobs.get(&tpl_id).map(|t| t.name.clone()))
            .unwrap_or_default()
    }

    pub fn mob_type(&self, tpl_id: i16) -> i8 {
        self.meta
            .read()
            .ok()
            .and_then(|m| m.mobs.get(&tpl_id).map(|t| t.mob_type))
            .unwrap_or(1)
    }

    pub fn map_name(&self, map_id: u16) -> String {
        self.meta
            .read()
            .ok()
            .and_then(|m| m.map_names.get(map_id as usize).cloned())
            .unwrap_or_else(|| format!("Map#{}", map_id))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn safe_step_y_clears_cliffs_and_preserves_portals_and_air() {
        assert_eq!(compute_safe_step_y(384, 288, false, false), 288);
        assert_eq!(compute_safe_step_y(384, 432, false, false), 384);
        assert_eq!(compute_safe_step_y(384, 288, true, false), 384);
        assert_eq!(compute_safe_step_y(576, 408, false, true), 576);
    }
}
