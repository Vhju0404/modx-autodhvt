use crate::text::fold_vi;

pub const MAP_DHVT: u16 = 52;
pub const MAP_RING: u16 = 51;
pub const NPC_GHI_DANH: i16 = 23;
pub const RING_Y: i16 = 312;

/// Đăng ký HH:00..HH:24; HH:25 quay về đứng cạnh NPC 23 chờ lên đài lúc HH:30; quá HH:45 chưa lên đài -> bỏ khung.
pub const REG_END_MIN: u8 = 25;
pub const BACK_MIN: u8 = 25;
pub const WAIT_RING_GIVEUP_MIN: u8 = 45;
pub const START_WAIT_MAX_MS: i64 = 25_000;
pub const ANTI_AFK_INTERVAL_MS: i64 = 25_000;
pub const FEEDER_TIEBREAK_DELAY_MS: i64 = 8_000;

pub const CAPTCHA_SETTLE_HOLD_MS: i64 = 450;
pub const CAPTCHA_MAX_STUCK_MS: i64 = 35_000;
pub const CAPTCHA_RETRY_AFTER_ANSWER_MS: i64 = 4_500;
pub const CAPTCHA_RETRY_NO_ANSWER_MS: i64 = 7_000;
pub const CAPTCHA_FATAL_BACKOFF_MS: i64 = 15_000;
pub const MAX_CAPTCHA_RETRIES: u8 = 4;

/// Pure gate 1-1 với C# DhvtPlugin.ShouldRetryCaptcha & UpSmPlugin.Captcha.ShouldRetryCaptcha.
pub fn should_retry_captcha(
    has_captcha: bool,
    pending_chars: usize,
    retry_count: u8,
    now_ms: i64,
    last_sent_ms: i64,
    answer_recv_ms: i64,
    fatal_until_ms: i64,
) -> bool {
    if !has_captcha || pending_chars > 0 || retry_count >= MAX_CAPTCHA_RETRIES {
        return false;
    }
    if fatal_until_ms > 0 && now_ms < fatal_until_ms {
        return false;
    }
    if answer_recv_ms > 0 {
        return now_ms - answer_recv_ms >= CAPTCHA_RETRY_AFTER_ANSWER_MS;
    }
    last_sent_ms > 0 && now_ms - last_sent_ms >= CAPTCHA_RETRY_NO_ANSWER_MS
}

pub fn is_fatal_captcha_error(err: &str) -> bool {
    let low = err.to_lowercase();
    low.contains("403") || low.contains("401") || low.contains("key") || low.contains("hết lượt")
}

pub const TOURNAMENT_NAMES: [&str; 5] = [
    "Nhi đồng",
    "Siêu cấp 1",
    "Siêu cấp 2",
    "Siêu cấp 3",
    "Ngoại hạng",
];

pub const TOURNAMENT_MENU_KEYS: [&str; 5] = [
    "nhidong",
    "sieucap1",
    "sieucap2",
    "sieucap3",
    "ngoaihang",
];

pub const TOURNAMENT_HOURS: [&[u8]; 5] = [
    &[8, 14, 18],
    &[9, 13, 19],
    &[10, 15, 20],
    &[11, 16, 21],
    &[12, 17, 22, 23],
];

/// Chiêu hỗ trợ ĐHVT: 6 TDHS, 8 TTNL, 12 Đẻ trứng, 13 Biến khỉ, 19 Khiên, 20 DCTT, 21 Huýt sáo, 22 Thôi miên, 23 Trói.
pub const SUPPORT_SKILLS_ALL: [i8; 9] = [6, 8, 12, 13, 19, 20, 21, 22, 23];
pub const TARGET_SUPPORT_SKILLS: [i8; 3] = [20, 22, 23];

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct WallClock {
    pub year: i32,
    pub month: u8,
    pub day: u8,
    pub hour: u8,
    pub minute: u8,
    pub second: u8,
}

impl WallClock {
    pub fn day_key(self) -> String {
        format!("{:04}-{:02}-{:02}", self.year, self.month, self.day)
    }

    pub fn slot_key(self, t_type: usize) -> String {
        format!("{}@{:02}#{}", self.day_key(), self.hour, t_type.min(4))
    }

    pub fn minutes_of_day(self) -> u16 {
        (self.hour as u16) * 60 + (self.minute as u16)
    }
}

/// Quy đổi giây Unix -> lịch Dương chính xác (thuật toán Howard Hinnant) theo múi giờ Việt Nam UTC+7.
pub fn wall_clock_from_unix_vn(unix_secs: u64) -> WallClock {
    let vn = unix_secs.saturating_add(7 * 3600);
    let days = (vn / 86_400) as i64;
    let rem = vn % 86_400;
    let z = days + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let doe = (z - era * 146_097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let y = (yoe as i64) + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = if m <= 2 { y + 1 } else { y };
    WallClock {
        year: year as i32,
        month: m as u8,
        day: d as u8,
        hour: (rem / 3600) as u8,
        minute: ((rem % 3600) / 60) as u8,
        second: (rem % 60) as u8,
    }
}

/// Giờ máy chủ NRO TeaMobi luôn là UTC+7 Việt Nam (tránh lệch múi giờ khi PC/VPS đặt UTC+8 / UTC+0).
pub fn local_wall_clock() -> WallClock {
    use std::time::{SystemTime, UNIX_EPOCH};
    let secs = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    wall_clock_from_unix_vn(secs)
}

pub fn tournament_name(t_type: usize) -> &'static str {
    TOURNAMENT_NAMES[t_type.min(4)]
}

pub fn is_slot_hour(t_type: usize, hour: u8) -> bool {
    TOURNAMENT_HOURS[t_type.min(4)].contains(&hour)
}

/// Kiểm tra có đang trong cửa sổ bật sớm trước giờ mở ĐK của 1 giải đã chọn (vd 11:58 cho khung 12:00) hay không.
pub fn is_pre_wake_for_selected(
    types: &[usize],
    clock: WallClock,
    wake_before_min: u8,
    skip_today_types: &[bool; 5],
) -> Option<(u8, usize)> {
    let wb = wake_before_min.min(15);
    if wb == 0 || clock.minute < 60u8.saturating_sub(wb) {
        return None;
    }
    let next_h = (clock.hour + 1) % 24;
    let t = active_tournament_for_hour(types, next_h)?;
    if next_h > clock.hour && skip_today_types[t.min(4)] {
        return None;
    }
    Some((next_h, t))
}

pub fn active_tournament_for_hour(types: &[usize], hour: u8) -> Option<usize> {
    for &t in types {
        let idx = t.min(4);
        if is_slot_hour(idx, hour) {
            return Some(idx);
        }
    }
    None
}

/// Tìm khung giờ kế tiếp sớm nhất trên toàn bộ các giải đã chọn (có thể bỏ qua giờ hiện tại hoặc giải đã vô địch hôm nay).
pub fn next_slot_for_types(
    types: &[usize],
    clock: WallClock,
    exclude_current_hour: bool,
    skip_today_types: &[bool; 5],
) -> (u8, usize, bool) {
    let fallback = types.first().copied().unwrap_or(4).min(4);
    let mut best_today: Option<(u8, usize)> = None;
    for &raw_t in types {
        let t = raw_t.min(4);
        if skip_today_types[t] {
            continue;
        }
        for &h in TOURNAMENT_HOURS[t] {
            let valid = h > clock.hour || (!exclude_current_hour && h == clock.hour && clock.minute < REG_END_MIN);
            if valid && best_today.map_or(true, |(bh, _)| h < bh) {
                best_today = Some((h, t));
            }
        }
    }
    if let Some((h, t)) = best_today {
        return (h, t, false);
    }
    let mut best_tomorrow: Option<(u8, usize)> = None;
    for &raw_t in types {
        let t = raw_t.min(4);
        for &h in TOURNAMENT_HOURS[t] {
            if best_tomorrow.map_or(true, |(bh, _)| h < bh) {
                best_tomorrow = Some((h, t));
            }
        }
    }
    if let Some((h, t)) = best_tomorrow {
        (h, t, true)
    } else {
        (TOURNAMENT_HOURS[fallback][0], fallback, true)
    }
}

pub fn next_slot_label_for_types(
    types: &[usize],
    clock: WallClock,
    exclude_current_hour: bool,
    skip_today_types: &[bool; 5],
) -> String {
    let (h, t, tomorrow) = next_slot_for_types(types, clock, exclude_current_hour, skip_today_types);
    if tomorrow {
        format!("{} lúc {:02}:00 ngày mai", tournament_name(t), h)
    } else {
        format!("{} lúc {:02}:00", tournament_name(t), h)
    }
}

pub fn in_time_window(clock: WallClock, enabled: bool, h1: u8, m1: u8, h2: u8, m2: u8) -> bool {
    if !enabled {
        return true;
    }
    let cur = clock.minutes_of_day();
    let start = (h1.min(23) as u16) * 60 + (m1.min(59) as u16);
    let end = (h2.min(23) as u16) * 60 + (m2.min(59) as u16);
    if start <= end {
        cur >= start && cur <= end
    } else {
        cur >= start || cur <= end
    }
}

#[allow(dead_code)]
pub fn next_slot_label(t_type: usize, clock: WallClock) -> String {
    let hours = TOURNAMENT_HOURS[t_type.min(4)];
    for &h in hours {
        if h > clock.hour || (h == clock.hour && clock.minute < REG_END_MIN) {
            return format!("{:02}:00", h);
        }
    }
    format!("{:02}:00 ngày mai", hours[0])
}

/// Kiểm tra menu NPC 23 có dòng "Hủy đăng ký" hay không (TeaMobi chỉ hiện khi acc ĐÃ ghi danh khung này rồi).
pub fn menu_shows_already_registered(options: &[String]) -> bool {
    options.iter().any(|opt| {
        let f = fold_vi(opt);
        f.contains("huydangky") || f.contains("huydangki") || f.contains("huyghidanh")
    })
}

/// Tìm dòng menu thích hợp tại NPC 23 Ghi danh: ưu tiên tên giải -> nút Đăng ký -> Xác nhận (TUYỆT ĐỐI tránh "Hủy đăng ký").
pub fn find_dhvt_menu_index(options: &[String], t_type: usize) -> Option<usize> {
    let key = TOURNAMENT_MENU_KEYS[t_type.min(4)];
    for (i, opt) in options.iter().enumerate() {
        let f = fold_vi(opt);
        if f.contains("huydangky") || f.contains("huydangki") || f.contains("huyghidanh") {
            continue;
        }
        if f.contains(key) {
            return Some(i);
        }
    }
    for (i, opt) in options.iter().enumerate() {
        let f = fold_vi(opt);
        if f.contains("huydangky") || f.contains("huydangki") || f.contains("huyghidanh") {
            continue;
        }
        if f.contains("dangky") || f.contains("dangki") || f.contains("thamgiagiai") || f.contains("ghidanh") {
            return Some(i);
        }
    }
    for (i, opt) in options.iter().enumerate() {
        let f = fold_vi(opt);
        if f == "ok" || f == "dongy" || f == "co" || f == "xacnhan" || f.contains("dongy") {
            return Some(i);
        }
    }
    None
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DhvtTextSignal {
    None,
    MatchStarted,
    RoundWin,
    RoundLoss,
    RegisteredOk,
    RegisterFailed,
    ChampionToday,
}

fn trim_non_alnum_start(s: &str) -> &str {
    s.trim_start_matches(|c: char| !c.is_ascii_alphanumeric())
}

/// Kiểm tra chính xác câu "Đối thủ kiệt sức, <tên mình> đã thắng" để không tính nhầm khi đối thủ thắng.
pub fn is_exhausted_win_for_me(folded: &str, my_char_name: &str) -> bool {
    let Some(pos) = folded.find("doithukietsuc") else {
        return false;
    };
    let folded_name = fold_vi(my_char_name);
    let my_name = trim_non_alnum_start(&folded_name);
    if my_name.is_empty() {
        return false;
    }
    let rest = trim_non_alnum_start(&folded[pos + "doithukietsuc".len()..]);
    rest.starts_with(&format!("{}dathang", my_name))
}

/// Kiểm tra thông báo "Bạn chỉ có thể tham gia giải ..." từ NPC 23:
/// nếu liệt kê rõ giải hợp lệ mà KHÔNG chứa giải đang muốn đăng ký (`t_type`) -> acc không đủ/vượt ngưỡng SM cho giải này.
pub fn is_excluded_by_eligible_notice(folded: &str, t_type: usize) -> bool {
    let Some(pos) = folded.find("chicothethamgia") else {
        return false;
    };
    let rest = &folded[pos + "chicothethamgia".len()..];
    let mentions_any = rest.contains("nhidong")
        || rest.contains("sieucap")
        || rest.contains("ngoaihang")
        || rest.contains("sieuhang");
    if !mentions_any {
        return false;
    }
    let key = TOURNAMENT_MENU_KEYS[t_type.min(4)];
    !rest.contains(key)
}

pub fn classify_server_text(raw: &str, on_ring: bool, my_char_name: &str) -> DhvtTextSignal {
    classify_server_text_for_type(raw, on_ring, my_char_name, None)
}

pub fn classify_server_text_for_type(
    raw: &str,
    on_ring: bool,
    my_char_name: &str,
    t_type: Option<usize>,
) -> DhvtTextSignal {
    let f = fold_vi(raw);
    if f.is_empty() {
        return DhvtTextSignal::None;
    }
    if on_ring && f.contains("trandaubatdau") {
        return DhvtTextSignal::MatchStarted;
    }
    if on_ring && f.contains("doithukietsuc") {
        if is_exhausted_win_for_me(&f, my_char_name) {
            return DhvtTextSignal::RoundWin;
        }
        return DhvtTextSignal::None;
    }
    if f.contains("vodichgiaiganday")
        || (f.contains("davodich") && f.contains("ganday"))
        || f.contains("chucmungbandavodich")
        || f.contains("bandavodichgiai")
    {
        return DhvtTextSignal::ChampionToday;
    }
    if !f.contains("huydangky")
        && !f.contains("huydangki")
        && (f.contains("dangkythanhcong")
            || f.contains("dangkithanhcong")
            || f.contains("dadangky")
            || f.contains("dadangki"))
    {
        return DhvtTextSignal::RegisteredOk;
    }
    if !on_ring {
        if let Some(tt) = t_type {
            if is_excluded_by_eligible_notice(&f, tt) {
                return DhvtTextSignal::RegisterFailed;
            }
        }
        if f.contains("khongdusucmanh")
            || f.contains("vuotquasucmanh")
            || f.contains("sucmanhquacao")
            || f.contains("quasucmanh")
            || (f.contains("vuotqua") && f.contains("sucmanh"))
            || f.contains("khongthethamgia")
            || f.contains("khongthedangky")
            || f.contains("khongthedangki")
            || f.contains("khongtheghidanh")
            || (f.contains("khongdu") && (f.contains("vang") || f.contains("ngoc")))
            || (f.contains("thieu") && (f.contains("vang") || f.contains("ngoc")))
            || (f.contains("hethan") && (f.contains("dangky") || f.contains("dangki")))
            || f.contains("dahetgio")
            || f.contains("hetgiodangky")
            || f.contains("hetgiodangki")
            || f.contains("giaidaubihuy")
            || f.contains("huygiaidau")
            || f.contains("khongduthisinh")
            || (f.contains("baotri") && f.contains("phut"))
        {
            return DhvtTextSignal::RegisterFailed;
        }
    }
    if on_ring && (f.contains("thatbai") || f.contains("bandathua") || f.contains("biloai")) {
        return DhvtTextSignal::RoundLoss;
    }
    if on_ring && (f.contains("chienthang") || f.contains("bandathang")) {
        return DhvtTextSignal::RoundWin;
    }
    DhvtTextSignal::None
}

/// Kiểm tra xem acc có đang ở bước NV 20.1 (Đại hội võ thuật) hay không.
pub fn is_on_task20_dhvt(task_id: i16, task_index: i8, sub_name: &str) -> bool {
    if task_id == 20 && task_index == 1 {
        return true;
    }
    let f = fold_vi(sub_name);
    f.contains("daihoivothuat") && !f.contains("baocao") && !f.contains("noichuyen")
}

/// Đã vượt qua bước NV 20.1 ĐHVT.
pub fn is_task20_dhvt_finished(started_on_task20: bool, task_id: i16, task_index: i8) -> bool {
    started_on_task20 && (task_id > 20 || (task_id == 20 && task_index > 1))
}

pub fn is_fatal_auth_dialog(raw: &str) -> bool {
    let f = fold_vi(raw);
    if f.contains("tamkhoa") || f.contains("vuilongdoi") || f.contains("vuilongcho") {
        return false;
    }
    f.contains("saitaikhoan")
        || f.contains("saimatkhau")
        || f.contains("khongchinhxac")
        || f.contains("khongtontai")
        || f.contains("taikhoanbikhoa")
        || f.contains("bikhoavinhvien")
        || f.contains("chuakichhoat")
}
