use std::collections::{HashMap, HashSet};

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum EdgeKind {
    Portal,
    NpcMenu,
    DropCoord,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum PortalSide {
    Auto,
    Left,
    Right,
    Center,
}

#[derive(Clone, Debug)]
pub struct RouteEdge {
    pub from_map: u16,
    pub to_map: u16,
    pub kind: EdgeKind,
    pub cost: i32,
    pub side: PortalSide,
    pub npc_id: i16,
    pub menu_hints: &'static [&'static str],
    pub fallback_idx: i8,
    pub fallback_steps: &'static [i8],
    pub target_x: i16,
    pub target_y: i16,
    pub required_planet: i8, // -1 = any
    pub min_task_id: i16,    // 0 = unlocked for all
}

impl RouteEdge {
    pub fn fallback_for_step(&self, step: usize) -> i8 {
        if !self.fallback_steps.is_empty() {
            let idx = step.min(self.fallback_steps.len() - 1);
            return self.fallback_steps[idx];
        }
        self.fallback_idx
    }

    fn portal(from: u16, to: u16, cost: i32, side: PortalSide) -> Self {
        Self {
            from_map: from,
            to_map: to,
            kind: EdgeKind::Portal,
            cost,
            side,
            npc_id: -1,
            menu_hints: &[],
            fallback_idx: -1,
            fallback_steps: &[],
            target_x: -1,
            target_y: -1,
            required_planet: -1,
            min_task_id: 0,
        }
    }

    fn portal_planet(from: u16, to: u16, cost: i32, side: PortalSide, planet: i8) -> Self {
        let mut e = Self::portal(from, to, cost, side);
        e.required_planet = planet;
        e
    }

    fn portal_gated(from: u16, to: u16, cost: i32, side: PortalSide, min_task_id: i16) -> Self {
        let mut e = Self::portal(from, to, cost, side);
        e.min_task_id = min_task_id;
        e
    }

    fn drop(from: u16, to: u16, tx: i16, ty: i16) -> Self {
        Self {
            from_map: from,
            to_map: to,
            kind: EdgeKind::DropCoord,
            cost: 12,
            side: PortalSide::Auto,
            npc_id: -1,
            menu_hints: &[],
            fallback_idx: -1,
            fallback_steps: &[],
            target_x: tx,
            target_y: ty,
            required_planet: -1,
            min_task_id: 0,
        }
    }

    fn npc(
        from: u16,
        to: u16,
        npc_id: i16,
        hints: &'static [&'static str],
        fallback: i8,
        planet: i8,
    ) -> Self {
        Self {
            from_map: from,
            to_map: to,
            kind: EdgeKind::NpcMenu,
            cost: 25,
            side: PortalSide::Auto,
            npc_id,
            menu_hints: hints,
            fallback_idx: fallback,
            fallback_steps: &[],
            target_x: -1,
            target_y: -1,
            required_planet: planet,
            min_task_id: 0,
        }
    }

    fn npc_cost(
        from: u16,
        to: u16,
        cost: i32,
        npc_id: i16,
        hints: &'static [&'static str],
        fallback: i8,
        planet: i8,
    ) -> Self {
        let mut e = Self::npc(from, to, npc_id, hints, fallback, planet);
        e.cost = cost;
        e
    }

    fn npc_steps(
        from: u16,
        to: u16,
        cost: i32,
        npc_id: i16,
        hints: &'static [&'static str],
        steps: &'static [i8],
    ) -> Self {
        let mut e = Self::npc_cost(from, to, cost, npc_id, hints, steps.first().copied().unwrap_or(-1), -1);
        e.fallback_steps = steps;
        e
    }

    fn npc_gated(
        from: u16,
        to: u16,
        cost: i32,
        npc_id: i16,
        hints: &'static [&'static str],
        fallback: i8,
        planet: i8,
        min_task_id: i16,
    ) -> Self {
        let mut e = Self::npc_cost(from, to, cost, npc_id, hints, fallback, planet);
        e.min_task_id = min_task_id;
        e
    }
}

pub fn route_cost(route: &[RouteEdge]) -> i32 {
    route.iter().map(|e| e.cost).sum()
}

pub struct MapGraph {
    adj: HashMap<u16, Vec<RouteEdge>>,
}

impl MapGraph {
    pub fn nro_default() -> Self {
        let mut g = Self { adj: HashMap::new() };
        // 1. Trái Đất (cliff tân thủ 39->21 1 chiều)
        g.add_chain(&[42, 0, 1, 2, 3, 4, 5, 6], 10);
        g.add_edge(RouteEdge::portal_planet(0, 21, 8, PortalSide::Left, 0));
        g.add_edge(RouteEdge::portal(21, 0, 8, PortalSide::Right));
        g.add_edge(RouteEdge::portal(39, 21, 8, PortalSide::Right));
        g.add_chain(&[3, 27, 28, 29, 30], 10);
        g.add_bidir(5, 29, 10);
        g.add_bidir(2, 24, 10);
        g.add_bidir(1, 47, 12);
        g.add_bidir(47, 111, 12);

        // 1b. Tháp Karin (46) -> Thần Điện (45) -> Kaio (48) -> Thánh địa Kaio (50) -> Bill (154) -> Ngục tù (155, 166) + Con đường rắn độc (141..143)
        g.add_edge(RouteEdge::portal(47, 46, 12, PortalSide::Center));
        g.add_edge(RouteEdge::portal(46, 45, 12, PortalSide::Center));
        g.add_edge(RouteEdge::drop(46, 47, 100, 576));
        g.add_edge(RouteEdge::drop(45, 46, 100, 576));
        g.add_edge(RouteEdge::npc_cost(45, 48, 18, 19, &["denkaio", "gotokaio"], 3, -1));
        g.add_edge(RouteEdge::npc_steps(48, 45, 18, 20, &["vethandien", "palace", "dichuyen", "move"], &[3, 0]));
        g.add_edge(RouteEdge::npc_steps(48, 50, 18, 20, &["thanhdiakaio", "kaiorealm", "dichuyen", "move"], &[3, 1]));
        g.add_edge(RouteEdge::npc_steps(48, 141, 22, 20, &["conduongrandoc", "snakeway", "dichuyen", "move", "vaoconduong", "ok", "dongy"], &[3, 2, -1]));
        g.add_chain(&[141, 142, 143], 10);
        g.add_edge(RouteEdge::npc_cost(50, 48, 18, 44, &["denkaio", "gotokaio"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(50, 154, 20, 44, &["denhanhtinhbill", "hanhtinhbill", "beerus"], 1, -1));
        g.add_edge(RouteEdge::npc_cost(154, 50, 20, 55, &["vethanhdiakaio", "thanhdiakaio", "sacredworld"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(154, 155, 20, 44, &["denhanhtinhnguctu", "hanhtinhnguctu", "nguctu", "prison"], 1, -1));
        g.add_edge(RouteEdge::npc_cost(155, 154, 20, 44, &["denhanhtinhbill", "hanhtinhbill", "beerus"], 0, -1));
        g.add_chain(&[155, 166], 10);

        // 2. Namếc (cliff tân thủ 40->22 1 chiều)
        g.add_chain(&[43, 7, 8, 9, 11, 12, 13, 10], 10);
        g.add_edge(RouteEdge::portal_planet(7, 22, 8, PortalSide::Left, 1));
        g.add_edge(RouteEdge::portal(22, 7, 8, PortalSide::Right));
        g.add_edge(RouteEdge::portal(40, 22, 8, PortalSide::Right));
        g.add_chain(&[11, 31, 32, 33, 34], 10);
        g.add_bidir(13, 33, 10);
        g.add_bidir(9, 25, 10);

        // 3. Xayda (cliff tân thủ 41->23 1 chiều) & Đại Hội Võ Thuật (52, 113, 127, 129, 181)
        g.add_chain(&[52, 44, 14, 15, 16, 17, 18, 20, 19], 10);
        g.add_edge(RouteEdge::portal_planet(14, 23, 8, PortalSide::Left, 2));
        g.add_edge(RouteEdge::portal(23, 14, 8, PortalSide::Right));
        g.add_edge(RouteEdge::portal(41, 23, 8, PortalSide::Right));
        g.add_chain(&[17, 35, 36, 37, 38], 10);
        g.add_bidir(20, 37, 10);
        g.add_bidir(16, 26, 10);
        g.add_edge(RouteEdge::npc_cost(52, 113, 20, 23, &["giaisieuhang", "superrank"], 2, -1));
        g.add_edge(RouteEdge::npc_cost(113, 52, 20, 22, &["vedaihoivothuat", "martialart", "ve"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(52, 129, 20, 23, &["daihoivothuatlanthu23", "lanthu23", "23rd"], 3, -1));
        g.add_edge(RouteEdge::npc_cost(129, 52, 20, 23, &["vedaihoivothuat", "martialart"], 3, -1));
        g.add_edge(RouteEdge::npc(52, 127, 44, &["ngocrong", "saoden"], 0, -1));
        g.add_edge(RouteEdge::npc(127, 52, 44, &["ve", "xayda"], 2, -1));
        g.add_edge(RouteEdge::npc_steps(52, 181, 25, 44, &["binhhutnangluong", "ok"], &[0, 0]));
        g.add_edge(RouteEdge::npc(181, 52, 44, &["ve", "daihoi"], 0, -1));

        // 4. Liên hành tinh qua Trạm tàu vũ trụ (24/25/26, cost=35), Siêu thị (84, 104), Potaufeu (139, 140), Santa (126)
        g.add_edge(RouteEdge::npc_cost(24, 25, 35, 10, &["namek", "namec"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(24, 26, 35, 10, &["xayda"], 1, -1));
        g.add_edge(RouteEdge::npc_cost(24, 84, 35, 10, &["sieuthi"], 2, -1));
        g.add_edge(RouteEdge::npc_cost(25, 24, 35, 11, &["traidat"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(25, 26, 35, 11, &["xayda"], 1, -1));
        g.add_edge(RouteEdge::npc_cost(25, 84, 35, 11, &["sieuthi"], 2, -1));
        g.add_edge(RouteEdge::npc_cost(26, 24, 35, 12, &["traidat"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(26, 25, 35, 12, &["namek", "namec"], 1, -1));
        g.add_edge(RouteEdge::npc_cost(26, 84, 35, 12, &["sieuthi"], 2, -1));
        g.add_edge(RouteEdge::npc_cost(84, 24, 35, 10, &["traidat", "ve"], 0, 0));
        g.add_edge(RouteEdge::npc_cost(84, 25, 35, 10, &["namek", "namec", "ve"], 0, 1));
        g.add_edge(RouteEdge::npc_cost(84, 26, 35, 10, &["xayda", "ve"], 0, 2));
        g.add_bidir(84, 104, 10);
        g.add_edge(RouteEdge::npc_cost(24, 139, 35, 63, &["potaufeu", "hanhtinh"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(139, 24, 35, 63, &["traidat", "earth"], 0, -1));
        g.add_edge(RouteEdge::npc_cost(139, 25, 35, 63, &["namek", "namec"], 1, -1));
        g.add_edge(RouteEdge::npc_cost(139, 26, 35, 63, &["xayda", "saiyan"], 2, -1));
        g.add_chain(&[139, 140], 10);
        g.add_edge(RouteEdge::npc(19, 126, 53, &["santa", "thanhpho"], 0, -1));
        g.add_edge(RouteEdge::npc(126, 19, 53, &["vegeta", "xayda", "ve"], 0, -1));

        // 5. Nappa / Fide (68..83, 63..67) & Yardart (131..133)
        g.add_edge(RouteEdge::npc_gated(19, 68, 35, 12, &["nappa"], 1, -1, 22));
        g.add_edge(RouteEdge::npc_cost(68, 19, 35, 12, &["vegeta", "xayda", "ve"], 0, -1));
        g.add_chain(&[68, 69, 70, 71, 72, 64, 65, 63, 66, 67, 73, 74, 75, 76, 77, 81, 82, 83, 79, 80], 10);
        g.add_edge(RouteEdge::npc(80, 131, 60, &["yardart", "hanh"], 0, -1));
        g.add_edge(RouteEdge::npc(131, 80, 60, &["ve", "nappa"], 1, -1));
        g.add_chain(&[131, 132, 133], 10);

        // 6. Hành tinh Cold (105..110)
        g.add_edge(RouteEdge::npc_gated(19, 109, 35, 12, &["cold"], 0, -1, 31));
        g.add_chain(&[109, 108, 107, 110, 106], 10);
        g.add_bidir(109, 105, 10);
        g.add_bidir(109, 106, 10);
        g.add_bidir(106, 107, 10);
        g.add_bidir(108, 105, 10);
        g.add_edge(RouteEdge::portal_gated(80, 105, 40, PortalSide::Right, 31));
        g.add_edge(RouteEdge::portal(105, 80, 200, PortalSide::Left));

        // 7. Tương Lai (92..103) qua Calick (NPC 38 tại 27/28/29, bay tàu 60s -> cost 120)
        g.add_edge(RouteEdge::npc_gated(27, 102, 120, 38, &["tuonglai"], 1, -1, 25));
        g.add_edge(RouteEdge::npc_gated(28, 102, 120, 38, &["tuonglai"], 1, -1, 25));
        g.add_edge(RouteEdge::npc_gated(29, 102, 120, 38, &["tuonglai"], 1, -1, 25));
        g.add_edge(RouteEdge::npc(102, 27, 38, &["quakhu", "bamboo", "traidat"], 1, -1));
        g.add_chain(&[102, 92, 93, 94, 96, 97, 98, 99, 100, 103], 10);

        // 8. Doanh Trại (53..62), Khí Gas (147..152), Bang hội (153, 156..159, 165), Thực Vật (160..163), Ngũ Hành Sơn (122..124), NRD (85..91), Noel (173..175)
        g.add_edge(RouteEdge::npc(27, 53, 25, &["doanhtrai", "vao"], 0, -1));
        g.add_edge(RouteEdge::portal(53, 27, 10, PortalSide::Left));
        g.add_chain(&[53, 58, 59, 60, 61, 62, 55, 56, 54, 57], 10);

        g.add_edge(RouteEdge::npc_steps(0, 149, 25, 67, &["khigas", "ok", "dongy", "yes"], &[3, -1]));
        g.add_chain(&[149, 147, 152, 151, 148], 10);

        g.add_edge(RouteEdge::npc_steps(5, 153, 25, 13, &["vekhuvucbang", "khuvucbang", "clan", "noichuyen", "talk"], &[1, 0]));
        g.add_edge(RouteEdge::npc(153, 5, 10, &["daokame", "kameisland"], 0, -1));
        g.add_edge(RouteEdge::npc_steps(153, 165, 25, 47, &["mienphi", "khieuchienboss", "challengeboss"], &[0, 0]));
        g.add_edge(RouteEdge::npc(153, 156, 47, &["thanhdia", "ngocbang", "vaobang", "ok"], -1, -1));
        g.add_chain(&[156, 157, 158, 159], 10);
        g.add_chain(&[160, 161, 162, 163], 10);

        g.add_edge(RouteEdge::npc(0, 122, 49, &["nguhanhson", "ok", "dongy"], 0, -1));
        g.add_edge(RouteEdge::npc(122, 0, 49, &["langaru", "ve", "traidat"], 0, -1));
        g.add_chain(&[122, 123, 124], 10);

        let nrd_npcs: [i16; 7] = [36, 30, 31, 32, 33, 34, 35];
        for (i, &npc_id) in nrd_npcs.iter().enumerate() {
            let m = 85 + i as u16;
            for p in 0..3i8 {
                g.add_edge(RouteEdge::npc_cost(m, 21 + p as u16, 20, npc_id, &["venha", "home", "house"], 0, p));
            }
        }

        g.add_edge(RouteEdge::npc(0, 173, 81, &["vungdatbanggia", "noel"], 0, -1));
        g.add_edge(RouteEdge::npc(7, 173, 81, &["vungdatbanggia", "noel"], 0, -1));
        g.add_edge(RouteEdge::npc(17, 173, 81, &["vungdatbanggia", "noel"], 0, -1));
        g.add_chain(&[173, 174, 175], 10);
        g
    }

    fn add_edge(&mut self, e: RouteEdge) {
        self.adj.entry(e.from_map).or_default().push(e);
    }

    fn add_bidir(&mut self, a: u16, b: u16, cost: i32) {
        self.add_edge(RouteEdge::portal(a, b, cost, PortalSide::Right));
        self.add_edge(RouteEdge::portal(b, a, cost, PortalSide::Left));
    }

    fn add_chain(&mut self, maps: &[u16], cost: i32) {
        for pair in maps.windows(2) {
            self.add_bidir(pair[0], pair[1], cost);
        }
    }

    pub fn find_path(
        &self,
        start: u16,
        goal: u16,
        planet: i8,
        penalties: &HashMap<(u16, u16), i64>,
        now_ms: i64,
    ) -> Option<Vec<RouteEdge>> {
        self.find_path_with_task(start, goal, planet, -1, penalties, now_ms)
    }

    pub fn find_path_with_task(
        &self,
        start: u16,
        goal: u16,
        planet: i8,
        task_id: i16,
        penalties: &HashMap<(u16, u16), i64>,
        now_ms: i64,
    ) -> Option<Vec<RouteEdge>> {
        if start == goal {
            return Some(Vec::new());
        }
        let mut dist: HashMap<u16, i32> = HashMap::new();
        let mut prev: HashMap<u16, RouteEdge> = HashMap::new();
        let mut visited: HashSet<u16> = HashSet::new();
        let mut frontier: Vec<u16> = vec![start];
        dist.insert(start, 0);

        while !frontier.is_empty() {
            let mut best_i = 0;
            let mut best_d = dist[&frontier[0]];
            for (i, &n) in frontier.iter().enumerate().skip(1) {
                let d = dist[&n];
                if d < best_d {
                    best_d = d;
                    best_i = i;
                }
            }
            let u = frontier.swap_remove(best_i);
            if !visited.insert(u) {
                continue;
            }
            if u == goal {
                break;
            }
            if let Some(edges) = self.adj.get(&u) {
                for e in edges {
                    if e.required_planet >= 0 && planet >= 0 && e.required_planet != planet {
                        continue;
                    }
                    if e.min_task_id > 0 && task_id > 0 && task_id < e.min_task_id {
                        continue;
                    }
                    let mut step_cost = e.cost;
                    if let Some(&until) = penalties.get(&(e.from_map, e.to_map)) {
                        if until > now_ms {
                            step_cost += 500;
                        }
                    }
                    let nd = best_d + step_cost;
                    if dist.get(&e.to_map).map(|&cur| nd < cur).unwrap_or(true) {
                        dist.insert(e.to_map, nd);
                        prev.insert(e.to_map, e.clone());
                        if !visited.contains(&e.to_map) {
                            frontier.push(e.to_map);
                        }
                    }
                }
            }
        }

        if !prev.contains_key(&goal) {
            return None;
        }
        let mut path = Vec::new();
        let mut cur = goal;
        let mut guard = 0;
        while cur != start && guard < 128 {
            guard += 1;
            let e = prev.get(&cur)?.clone();
            cur = e.from_map;
            path.push(e);
        }
        if cur != start {
            return None;
        }
        path.reverse();
        Some(path)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dijkstra_routes_across_planets_and_avoids_penalized_edges() {
        let g = MapGraph::nro_default();
        let pen = HashMap::new();
        let p = g.find_path(22, 46, 1, &pen, 1000).unwrap();
        assert!(p.iter().any(|e| e.from_map == 25 && e.to_map == 24));
        assert_eq!(p.last().unwrap().to_map, 46);

        let mut pen2 = HashMap::new();
        pen2.insert((11, 31), 60_000);
        let p2 = g.find_path(11, 13, 1, &pen2, 1000).unwrap();
        assert_eq!(p2[0].to_map, 12);
        assert_eq!(p2[1].to_map, 13);

        // Future (21 -> 92 via Calick 38) & Yardart (23 -> 131 via NPC 60)
        let pf = g.find_path(21, 92, 0, &pen, 1000).unwrap();
        assert!(pf.iter().any(|e| e.npc_id == 38 && e.to_map == 102));
        assert_eq!(pf.last().unwrap().to_map, 92);
        let py = g.find_path(23, 131, 2, &pen, 1000).unwrap();
        assert!(py.iter().any(|e| e.npc_id == 60 && e.to_map == 131));

        // Nappa 19 -> 74 must go via 68 (never shortcut through Cold 109), Cold gated at task >= 31
        let p_nappa_low = g.find_path_with_task(19, 74, 2, 25, &pen, 1000).unwrap();
        let p_nappa_hi = g.find_path_with_task(19, 74, 2, 32, &pen, 1000).unwrap();
        assert_eq!(p_nappa_low[0].to_map, 68);
        assert!(!p_nappa_low.iter().any(|e| e.to_map == 109));
        assert_eq!(p_nappa_hi[0].to_map, 68);
        assert!(!p_nappa_hi.iter().any(|e| e.to_map == 109));
        assert!(g.find_path_with_task(19, 109, 2, 28, &pen, 1000).is_none());
        assert_eq!(g.find_path_with_task(19, 109, 2, 31, &pen, 1000).unwrap()[0].to_map, 109);
        assert!(g.find_path(109, 19, 2, &pen, 1000).unwrap().iter().any(|e| e.from_map == 105 && e.to_map == 80));
    }
}
