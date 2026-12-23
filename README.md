# MOD X · H TEAM — Auto Đại Hội Võ Thuật (ĐHVT) NRO v1.0.2-beta

Tool **Auto Đại Hội Võ Thuật (Map 52 → Đấu trường 51)** kiến trúc Clean-Room 3 tầng (**Bản Thử Nghiệm Beta**):
- **Go QLTK Web (`ModX_HTeam_AutoDHVT.exe`)**: Web UI `http://127.0.0.1:20341`, Socket IPC `127.0.0.1:20340`, AES-256-GCM vault mã hóa mật khẩu cục bộ, chỉnh nhanh **🚀 Luồng (1–2000)** & **📐 Size (180×120..800×480)** ngay trên thanh đầu, SSE realtime, xuất CSV, báo Telegram.
- **Chạy Ẩn Rust IOCP (`game\nro-swarm.exe`)**: ~1 MB RAM/acc, 0% GPU, hỗ trợ hàng trăm acc đồng thời trên VPS/PC yếu (Win Server 2012 R2 – Win 11).
- **Chạy Hiện .NET 10 Win32 (`game\NroClient250.exe`)**: không Unity, EcoRender 4 mức, tự xếp lưới cửa sổ, che tên kín toàn bộ UI + màn chọn server + HUD.

## Tính năng chính
1. **Tự Hẹn Giờ Bật/Tắt Acc Theo Khung Đăng Ký (Giảm Time On — Không Treo 24/7):** Tích chọn giải muốn đánh → ngoài giờ đăng ký acc tự ngủ `OFF` (0 RAM, 0 kết nối); trước giờ mở đăng ký `N` phút (`0–15`, mặc định `2` phút) tool tự bật acc chạy thẳng ra Map 52 đăng ký chờ lên đài; hễ **thua (`round_loss`) / vô địch / lỗi ĐK / hết khung** là **tự tắt acc ngay** (sau grace 1.5–3.5s) và hẹn đồng hồ bật lại đúng khung tiếp theo (độc lập từng acc, có đếm ngược sống từng giây & nút **Bật ngay**).
2. **Tích chọn nhiều giải ĐHVT cùng lúc theo giờ server VN (UTC+7 cố định, không lệch khi PC/VPS đặt UTC+8 / UTC+0):** Nhi đồng (`8, 14, 18h · Ngọc`), Siêu cấp 1 (`9, 13, 19h · Ngọc`), Siêu cấp 2 (`10, 15, 20h · Ngọc`), Siêu cấp 3 (`11, 16, 21h · Ngọc`), Ngoại hạng (`12, 17, 22, 23h · Vàng / NV 20`) — lưu bền ngày vô địch riêng từng giải `0..4`, tự lọc giải không đủ SM/ngọc & chuyển khung kế tiếp.
2. **Đúng nhịp ĐHVT thực tế + Anti-MKN 25s:** Xmap ra Map 52, tự ghi danh tại NPC 23 gần nhất trong `HH:00–HH:24`, chặn bấm nhầm menu lạ (Ôsin), tự nhích `±24px` mỗi `25s` chống MKN khi đứng chờ, tập kết từ `HH:25`, lên đài Map 51 căn `y=312`, chờ đúng chữ `"Trận đấu bắt đầu"` (tối đa 25s) rồi mới đánh.
3. **2 vai trò Đánh / Kẹp linh hoạt + Phá hòa Kẹp gặp Kẹp:**
   - **Acc Đánh (`fighter`):** kích 9 chiêu hỗ trợ tích chọn (`TDHS`, `TTNL`, `Đẻ trứng`, `Biến khỉ`, `Khiên`, `DCTT`, `Huýt sáo`, `Thôi miên`, `Trói`) + Namek tự Trị thương 2 pha chuẩn 4 byte (`cmd=-60`, chạy cả Map 52 `<= 85%` lẫn Map 51 `<= 70%`) + ăn đậu + xả combo `attack_char`.
   - **Acc Kẹp (`feeder`):** đứng yên cho Acc Đánh hạ; nếu quá `8s` chưa mất máu (Kẹp gặp Kẹp), acc có `charID` nhỏ hơn tự đánh dứt điểm trong ~3s (quá `20s` tự đánh nốt nếu gặp khách AFK ngoài tool).
4. **Tự động xong NV 20.1 ĐHVT:** tự nhận diện acc ở `NV 20.1 (Đại hội võ thuật)` và tự dừng gọn khi hoàn tất (`taskId > 20` hoặc `taskIndex > 1`).
5. **Proxy Fail-Closed & Auto Captcha:** hỗ trợ HTTP/SOCKS5 fail-closed (5 acc/IP tĩnh, tách session Sticky riêng cho FlashProxy, tự kiểm tra 16 luồng), giải Captcha qua `antibug.online` khóa cứng FSM (retry 4.5s/7s/15s x4 + tự relog sau 35s).
