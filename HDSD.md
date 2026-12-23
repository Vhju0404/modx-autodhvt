# Hướng Dẫn Sử Dụng Nhanh — Auto ĐHVT v1.0.2-beta

1. Giải nén toàn bộ file ZIP ra thư mục riêng (vd `C:\ModX_AutoDHVT\`).
2. Mở `ModX_HTeam_AutoDHVT.exe` — giao diện Web QLTK tự mở tại `http://127.0.0.1:20341` (đồng hồ luôn chạy chuẩn **giờ server VN UTC+7**).
3. Chỉnh nhanh **🚀 Luồng (1–2000)** và **📐 Size (180×120..800×480)** ngay trên thanh trên cùng.
4. Ở khung **Điều Khiển Giải ĐHVT**:
   - Tích chọn **1 hoặc nhiều giải** muốn chạy (có nút **✓ Chọn tất cả 5 giải** cho acc dư ngọc, hoặc chỉ **Ngoại hạng — 12h, 17h, 22h, 23h** cho dàn 15M SM làm NV 20).
   - Bật **⏰ Tự hẹn giờ Bật/Tắt theo khung** (mặc định BẬT, bật sớm `2` phút trước `HH:00`): ngoài giờ đăng ký acc tự ngủ `OFF` (0 RAM, giảm time on), đến giờ tự bật lên Xmap ra Map 52 đăng ký đánh; hễ **thua / vô địch / lỗi ĐK / hết khung** là **tự tắt acc ngay** rồi hẹn giờ khung tiếp theo. Có nút **Bật ngay** trên từng dòng nếu muốn mở kiểm tra tức thì.
   - Chọn hành vi khi thua (**Chờ khung tiếp theo** hoặc **Thua là dừng hẳn**).
   - Tick **Tự dừng khi hoàn tất NV 20.1 ĐHVT** & tích các chiêu hỗ trợ muốn dùng → bấm **Lưu & Đồng Bộ ĐHVT**.
5. Thêm tài khoản (`+ Thêm Acc` hoặc `Nhập Hàng Loạt` dạng `taikhoan|matkhau|super3`), chọn vai **⚔️ Acc Đánh** hoặc **🛡️ Acc Kẹp** (Kẹp gặp Kẹp sau 8s tự phá hòa bằng acc `charID` nhỏ hơn; Namek tự Trị thương cả ở Map 52 lẫn Map 51).
6. (Tùy chọn) Thêm Proxy HTTP/SOCKS5 (5 acc/IP tĩnh, hoặc 1 dòng FlashProxy VN tự tách session riêng) & API Key Captcha (`antibug.online`).
7. Bấm **⚡ Chạy Ẩn (Rust)** hoặc **🖥 Chạy Hiện (C#)** — tool tự điều phối bật/tắt đúng giờ từng khung giải, không cần treo canh 24/7.
