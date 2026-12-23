use std::collections::HashMap;
use serde::{Deserialize, Serialize};

fn default_true() -> bool {
    true
}
fn default_wake_before_min() -> u8 {
    2
}
fn default_tournament_type() -> u8 {
    4 // Ngoại hạng (12h, 17h, 22h, 23h)
}
fn default_tournament_types() -> Vec<u8> {
    vec![4]
}
fn default_role() -> String {
    "fighter".into()
}
fn default_after_loss() -> String {
    "next_slot".into()
}
fn default_end_h() -> u8 {
    23
}
fn default_end_m() -> u8 {
    59
}
fn default_stuck_sec() -> i32 {
    45
}
fn default_support_skills() -> Vec<i8> {
    vec![6, 8, 12, 13, 19, 20, 21, 22, 23]
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct DhvtSettings {
    /// 0=Nhi đồng, 1=Siêu cấp 1, 2=Siêu cấp 2, 3=Siêu cấp 3, 4=Ngoại hạng (tương thích ngược)
    #[serde(default = "default_tournament_type")]
    pub tournament_type: u8,
    /// Danh sách các giải được phép đăng ký (tập con [0..=4]); rỗng -> rơi về [tournament_type]
    #[serde(default)]
    pub tournament_types: Vec<u8>,
    /// Tự hẹn giờ bật/tắt acc theo khung đăng ký (tiết kiệm time on, thua là tắt ngay)
    #[serde(default = "default_true")]
    pub auto_schedule_enabled: bool,
    /// Bật sớm trước giờ mở đăng ký HH:00 bao nhiêu phút (0..=15)
    #[serde(default = "default_wake_before_min")]
    pub wake_before_min: u8,
    /// "next_slot" (chờ khung giờ kế tiếp) | "stop" (thua là dừng hẳn acc)
    #[serde(default = "default_after_loss")]
    pub after_loss_mode: String,
    /// Tự dừng acc ngay khi hoàn tất NV 20.1 (Đại hội võ thuật 3/3)
    #[serde(default = "default_true")]
    pub stop_on_task20_done: bool,
    /// Đi sẵn ra Map 52 đứng chờ ngay cả khi chưa tới phút đăng ký
    #[serde(default = "default_true")]
    pub go_map52_early: bool,
    /// Tự ăn đậu thần khi tụt HP < 45% hoặc MP < 30%
    #[serde(default = "default_true")]
    pub auto_eat_bean: bool,
    /// Danh sách ID chiêu hỗ trợ được phép kích trên đài: {6, 8, 12, 13, 19, 20, 21, 22, 23}
    #[serde(default = "default_support_skills")]
    pub support_skills: Vec<i8>,
    /// Giới hạn khung giờ hoạt động trong ngày
    #[serde(default)]
    pub time_window_enabled: bool,
    #[serde(default)]
    pub window_start_h: u8,
    #[serde(default)]
    pub window_start_m: u8,
    #[serde(default = "default_end_h")]
    pub window_end_h: u8,
    #[serde(default = "default_end_m")]
    pub window_end_m: u8,
    #[serde(alias = "check_lag_sec", default = "default_stuck_sec")]
    pub stuck_timeout_sec: i32,
    #[serde(rename = "captcha_auto_solve", alias = "auto_captcha", default = "default_true")]
    pub auto_captcha: bool,
    #[serde(default = "default_true")]
    pub auto_stop_when_done: bool,
}

impl Default for DhvtSettings {
    fn default() -> Self {
        Self {
            tournament_type: default_tournament_type(),
            tournament_types: default_tournament_types(),
            auto_schedule_enabled: true,
            wake_before_min: default_wake_before_min(),
            after_loss_mode: default_after_loss(),
            stop_on_task20_done: true,
            go_map52_early: true,
            auto_eat_bean: true,
            support_skills: default_support_skills(),
            time_window_enabled: false,
            window_start_h: 0,
            window_start_m: 0,
            window_end_h: 23,
            window_end_m: 59,
            stuck_timeout_sec: 45,
            auto_captcha: true,
            auto_stop_when_done: true,
        }
    }
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct DhvtProfile {
    #[serde(default)]
    pub server: String,
    /// "fighter" (Acc Đánh) | "feeder" (Acc Kẹp đứng yên trên đài)
    #[serde(default = "default_role")]
    pub dhvt_role: String,
    /// Ngày đã vô địch theo từng giải ("0".."4" -> "YYYY-MM-DD"), đồng bộ từ Go QLTK sau mỗi lần tắt/bật theo lịch
    #[serde(default)]
    pub champion_days: HashMap<String, String>,
    /// Khung giờ đã ghi danh bền vững từ Go QLTK (chống mở lại NPC 23 bấm nhầm Hủy đăng ký sau khi relog)
    #[serde(default)]
    pub registered_slot: String,
    #[serde(default)]
    pub settings: DhvtSettings,
}

impl Default for DhvtProfile {
    fn default() -> Self {
        Self {
            server: String::new(),
            dhvt_role: default_role(),
            champion_days: HashMap::new(),
            registered_slot: String::new(),
            settings: DhvtSettings::default(),
        }
    }
}

impl DhvtProfile {
    pub fn selected_types(&self) -> Vec<usize> {
        let mut seen = [false; 5];
        let mut out = Vec::with_capacity(5);
        for &v in &self.settings.tournament_types {
            let idx = v as usize;
            if idx <= 4 && !seen[idx] {
                seen[idx] = true;
                out.push(idx);
            }
        }
        if out.is_empty() {
            out.push((self.settings.tournament_type as usize).min(4));
        }
        out.sort_unstable();
        out
    }

    pub fn normalized_type(&self) -> usize {
        self.selected_types()[0]
    }

    pub fn is_feeder(&self) -> bool {
        self.dhvt_role.trim().eq_ignore_ascii_case("feeder")
    }

    pub fn stop_on_loss(&self) -> bool {
        self.settings.after_loss_mode.trim().eq_ignore_ascii_case("stop")
    }
}
