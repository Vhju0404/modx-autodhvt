# Spec: MOD X · H TEAM — Auto Đại Hội Võ Thuật (ĐHVT) v1.0.2-beta

- **Trạng thái:** `da-chot`
- **Thư mục dự án:** `auto-dhvt`
- **Kiến trúc Clean-Room (0 code/skeleton bên thứ 3):** Go QLTK (`ModX_HTeam_AutoDHVT.exe`, Web `127.0.0.1:20341`, IPC `127.0.0.1:20340`) + Rust IOCP (`game/nro-swarm.exe`, ~1 MB/acc) + .NET 10 Win32 (`game/NroClient250.exe`, `ModKit`).

## 1. Tài nguyên & Hợp đồng 4 Tầng (JS ↔ Go ↔ C# ↔ Rust)

| Tài nguyên / Khóa | Giá trị chuẩn (SSOT) |
|---|---|
| Cổng Web / IPC / Mutex | `20341` / `20340` / `Local\ModX_HTeam_AutoDHVT_SingleInstance` |
| Window Title Prefix | `MODX-DHVT` |
| `tournament_types` / `tournament_type` (`0..4`) | Tích chọn nhiều giải trong `[0..4]`: `0` Nhi đồng (`8,14,18h`), `1` Siêu cấp 1 (`9,13,19h`), `2` Siêu cấp 2 (`10,15,20h`), `3` Siêu cấp 3 (`11,16,21h`), `4` Ngoại hạng (`12,17,22,23h`, mặc định) |
| `auto_schedule_enabled` / `wake_before_min` | `true` / `2` (`0..15` phút): Tự hẹn giờ ON/OFF theo khung đăng ký; ngoài giờ ngủ OFF (0 RAM/0 time on), tự bật sớm `N` phút trước `HH:00` để Xmap Map 52, thua / lỗi ĐK / vô địch / hết khung tự tắt sau grace 1.5–3.5s và hẹn khung tiếp theo |
| `last_finished_slot` / `champion_days` | Lưu bền theo từng acc (đồng bộ Go ↔ Rust ↔ C#): chống bật lại khung vừa thua sau restart QLTK và ghi nhớ ngày vô địch riêng từng giải `0..4` |
| `dhvt_role` (per-acc) | `"fighter"` (Acc Đánh, mặc định) \| `"feeder"` (Acc Kẹp — đứng im trên đài) |
| `after_loss_mode` | `"next_slot"` (chờ khung giờ kế tiếp, mặc định) \| `"stop"` (thua là dừng hẳn acc) |
| `stop_on_task20_done` | `true` (mặc định): acc bắt đầu ở `NV 20.1` sẽ tự dừng & ghi `XONG NV 20` khi `taskId > 20` hoặc `(taskId == 20 && taskIdx > 1)` |
| `support_skills` (`[]int`) | Tập con của `[6, 8, 12, 13, 19, 20, 21, 22, 23]` (TDHS, TTNL, Đẻ trứng, Khỉ, Khiên, DCTT, Huýt sáo, Thôi miên, Trói) |
| `auto_eat_bean` / `go_map52_early` | `true` (HP < 45% hoặc MP < 30%) / `true` (đứng sẵn Map 52 chờ giờ để dễ kiểm soát & không lạc map) |
| Proxy / Captcha / Privacy | HTTP/SOCKS5 Fail-Closed, 5 acc/IP tĩnh, FlashProxy Sticky `[s:xxxx]`, `antibug.online` (7s retry x3, 35s ForceRelog), AES-256-GCM vault, che tên kín UI + `ServerListScreen` + HUD |

## 2. Dữ liệu Thật (Ground-Truth NRO v250) & Callee Đã Xác Minh

- **Map & NPC (đã kiểm chứng live trên `Super 3` + `MapGraph.cs` + `TileMap.cs:228`):**
  - `MAP_DHVT = 52` (*Đại hội võ thuật*), có 2 NPC `23` (*Ghi danh*) tại `(252,339)` và `(492,339)` → luôn chọn NPC `23` gần nhất, áp sát `<= 55px` trước khi gọi `openMenu(23)` (`cmd=33`).
  - `MAP_RING = 51` (*Đấu trường*), cao độ sàn an toàn `RING_Y = 312`.
  - Lịch giờ: cửa sổ ghi danh `HH:00..HH:24`, tập kết cạnh NPC `23` từ `HH:25`, server bốc lên đài `HH:30`, quá `HH:45` chưa lên đài → bỏ khung chờ giờ sau.
- **Gói chiến đấu & trạng thái trận (`Service.cs`, `Controller.cs:5875`, `tx.rs`):**
  - `cmd=-30 sub=35`: cập nhật `cTypePk` cho cả bản thân và `st.others`.
  - Chờ đúng thông báo `"Trận đấu bắt đầu"` (`trandaubatdau`, khác `"se bat dau sau 3 giay"`) tối đa `25_000ms` rồi mới đánh.
  - Chiêu không mục tiêu `Service.skill_not_focus(status)` (`cmd=-45`): `6→0`, `8→1/2/3`, `12→8`, `13→6`, `19→9`, `21→10`.
  - Chiêu có mục tiêu & đánh đối thủ `Service.sendPlayerAttack([], [target], -1)` (`cmd=-60` `attack_char(cid, cdir)`), Namek tự trị thương (`7`) gửi 4 byte `self_heal_char(char_id)`.
  - Phân loại chữ server: thắng (`doithukietsuc` + `<tên mình>dathang` | `chienthang` | `bandathang`), thua (`thatbai` | `bandathua` | `biloai` | chết trên Map 51), đăng ký OK (`dangkythanhcong` | `dangkithanhcong` | `dadangky` | `dadangki`), vô địch (`vodichgiaiganday` | `davodich`+`ganday`), lỗi đăng ký (`khongdusucmanh` | `vuotquasucmanh` | `khongdu`+`vang` | `hethan`+`dangky` | `dahetgio` | `baotri`).

## 3. State Machine & ControlLease

- `ControlLease`: `Critical` (`SessionGuard`) > `Survival` (Hồi sinh / Đậu thần / Captcha) > `Nav` (`MapRouter` → Map `52`) > `Task` (`DhvtEngine` đăng ký / chờ đài / đánh đài).
- Trạng thái FSM (`DhvtState`): `WaitWorld` → `TravelMap52` → `WaitSchedule` ↔ `RegisterNpc23` → `WaitSummon` → `OnRingWaitStart` → `OnRingFight` / `OnRingFeeder` → `Revive` / `Done`.
- Captcha khóa cứng FSM + 450ms settle + 35s ForceRelog (`doResetToLoginScr` trên C#, `force_reconnect_reason` trên Rust).

## 4. Tiêu Chí Nghiệm Thu 3 Tầng

- **T1 (Pure/DST):** Go `go test -race ./...` (schedule, roles, fatal_error, proxy sticky, HTTP API), Rust `cargo test` (DST full tournament cycle fighter + feeder + task20 stop + captcha 35s + fake TCP E2E), C# `--selftest` (rules, schedule, ring combat, captcha), JS `node --check`, `checksize.exe .` (0 FAIL).
- **T2 (Build & Clean-Room):** Build sạch 3 EXE (`ModX_HTeam_AutoDHVT.exe`, `game/nro-swarm.exe`, `game/NroClient250.exe`), `BINARY_LEAKS=[]`, `SOURCE_SECRET_LEAKS=[]`.
- **T3 (Live `Super 3`):** Chạy thật dàn acc `Super 3` của bố qua cả Chạy Ẩn (Rust) lẫn Chạy Hiện (C#), kiểm chứng đăng nhập, Xmap tới Map `52`, đọc đúng `NV 20.1 (0/3)`, đứng cạnh NPC `23` chờ giờ/ghi danh thật, không crash, không rò tên khi bật Che Tên.
