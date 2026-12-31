# CloudSun VPS Manager

Bộ ứng dụng Windows Desktop cho Cloud VPS, gồm 2 file chạy độc lập:

| File | Chức năng | Quyền |
|---|---|---|
| `VPSManager.exe` | Tổng quan CPU/RAM, bảo mật, tài khoản & RDP, lịch sử đăng nhập, cảnh báo Telegram, dọn RAM | Administrator |
| `DownloadTools.exe` | Tải và giải nén công cụ ra Desktop | Người dùng thường |

Cả hai siêu nhẹ, tối ưu hóa đặc biệt cho VPS cấu hình thấp, được biên dịch bằng **Native AOT** trên nền tảng **.NET 10** và **Avalonia UI 12**.

---

## 🚀 Đặc điểm nổi bật
* **Native AOT (Ahead-Of-Time):** Biên dịch trực tiếp ra mã máy native, không cần cài đặt .NET Runtime trên VPS.
* **Siêu nhẹ & Tiết kiệm RAM:** Khởi động tức thì, tiêu hao rất ít RAM và tài nguyên CPU.
* **Scale / DPI Safe:** Fix triệt để lỗi giao diện co giãn, vỡ khung khi kết nối qua RDP với các tỷ lệ DPI khác nhau (100%, 125%, 150%, 175%).
* **Quản trị An toàn:** Đổi cổng RDP, đổi mật khẩu và đổi username trực tiếp qua các API hệ thống an toàn (P/Invoke), không lộ thông tin ra log hoặc process arguments.
* **Auto Clear RAM:** Giải phóng bộ nhớ vật lý định kỳ nhẹ nhàng qua API `EmptyWorkingSet`.
* **Chạy ngầm:** Đóng cửa sổ thì ứng dụng thu xuống khay hệ thống và vẫn gửi cảnh báo, chặn IP, dọn RAM. Mở lại file exe để hiện cửa sổ; chuột phải icon ở khay, chọn *Thoát hẳn* để tắt. Mặc định tự chạy ngầm khi đăng nhập Windows (tác vụ *CloudSun VPS Manager* trong Task Scheduler). Hai tùy chọn này nằm ở đầu trang *Tổng quan*.
* **Cảnh báo Telegram:** Tự động giám sát nhật ký Security Event Log (Event ID 4624/4625) và gửi thông báo đăng nhập VPS về Telegram.

---

## 🛠️ Hướng dẫn cài đặt & Cấu hình

Ứng dụng tự động tạo thư mục dữ liệu tại `%AppData%\VPSManager` khi khởi chạy lần đầu.

### 1. Cấu hình Telegram & Hệ thống (`appsettings.json`)
File cấu hình được lưu tại: `%AppData%\VPSManager\appsettings.json`.

Mã liên kết Telegram (`TelegramLinkCode`) sẽ được ứng dụng **tự động mã hóa bằng Windows DPAPI** (chỉ tài khoản chạy ứng dụng trên máy đó mới có quyền giải mã), đảm bảo an toàn tuyệt đối.

Cấu trúc file `appsettings.json` mẫu:
```json
{
  "TelegramEnabled": true,
  "TelegramLinkCode": "MÃ_LIÊN_KẾT_ĐÃ_MÃ_HÓA",
  "ClearRamEnabled": false,
  "ClearRamIntervalMinutes": 15,
  "LastProcessedEventRecordId": 0
}
```

### 2. Cấu hình Danh sách Tool tải từ GitHub (`tools.json`)
`DownloadTools.exe` đọc danh sách từ file `tools.json` ở nhánh `main` của repository này. Sửa file đó để thêm hoặc bớt công cụ, không cần build lại ứng dụng. Khi mất mạng, ứng dụng dùng bản đã lưu tại `%AppData%\VPSManager\DownloadTools\tools.json`:
```json
[
  {
    "Name": "UP ĐỆ TỬ",
    "Description": "Tự động treo đệ tử, Buff hồi sinh, Buff đậu thần",
    "FileName": "NRO.Auto.UpDeTu.rar",
    "OutputFolderName": "[NRO] Auto UpDeTu",
    "Category": "NRO Teamobi / Auto NRO"
  }
]
```
* **FileName:** Tên file trong release `tools` của repository này, hoặc một đường dẫn HTTPS đầy đủ. Hỗ trợ giải nén tự động định dạng `.zip` (qua thư viện chuẩn) và `.rar` (qua thư viện `GrindCore.SharpCompress` tương thích Native AOT).
* **Category:** Tên mục hiện trong menu của `DownloadTools.exe`. Menu tự tạo theo file này, không cần build lại ứng dụng.
  * `"NRO Teamobi / Auto NRO"`: mục *Auto NRO* nằm trong nhóm *NRO Teamobi*.
  * `"NRO Băng"`: mục đứng riêng, không có nhóm.
  * Muốn thêm mục mới thì ghi tên mới. Muốn đổi tên mục thì sửa ở mọi tool thuộc mục đó. Mục không còn tool nào sẽ tự ẩn.
  * Thứ tự mục theo thứ tự tool xuất hiện trong file. Tool bỏ trống `Category` nằm ở mục *Khác*.
* **Thời gian cập nhật:** `DownloadTools.exe` đọc thẳng từ GitHub nên thấy thay đổi sau khoảng 5 phút. Các bản VPS Manager cũ đọc qua jsDelivr; workflow `purge-tools-cache.yml` tự xóa cache jsDelivr mỗi khi `tools.json` thay đổi.
* **Tương thích bản cũ:** không đổi tên hoặc xóa `Name`, `Description`, `FileName`, `OutputFolderName`, vì các bản VPS Manager cũ vẫn đang đọc file này. Bản cũ bỏ qua `Category` và hiện mọi tool trong một danh sách.
* **OutputFolderName:** Thư mục giải nén sẽ được tạo trên Desktop với tên này.

---

## 🏗️ Hướng dẫn Build từ Source Code

### Yêu cầu hệ thống
* Cài đặt **.NET 10 SDK** (bản 10.0.301 hoặc mới hơn).
* Cài đặt **Visual Studio 2022** kèm theo gói *Desktop development with C++* (cần thiết cho trình liên kết Native AOT Linker trên Windows).

### Máy chủ bot Telegram
Khách nhắn cho `@vps_cloudsun_bot` để lấy mã liên kết, nhập mã vào thẻ *Cảnh báo Telegram* ở trang *Bảo mật*. `VPSManager.exe` gửi sự kiện tới `https://bot.cloudsun.vn`, máy chủ chuyển thành tin nhắn. Mã nguồn máy chủ ở `server/telegram-bot`, chạy bằng Node.js, không có thư viện ngoài hay cơ sở dữ liệu.

* **Trên VPS Linux:** dịch vụ `vps-bot`, thư mục `/opt/vps-bot`. Xem log: `journalctl -u vps-bot`. Quay lại bản trước: `app-activate rollback vps-bot`.
* **Đổi token bot:** sửa `BOT_TOKEN` trong `/opt/vps-bot/shared/.env` rồi chạy `systemctl restart vps-bot`. Khách không cần cập nhật ứng dụng.
* **Không đổi `LINK_SECRET`** trong file đó: đổi là mọi mã liên kết đã cấp hết hiệu lực.
* **Không ghi token vào mã nguồn**, vì repository này công khai.
* **Chạy thử:** `npm test` trong `server/telegram-bot`.
* **Cập nhật mã máy chủ:** nén `bot.js`, `server.js`, `package.json` thành `/srv/incoming/vps-bot-<mã hex>.tar.zst`, rồi chạy `app-activate activate vps-bot <mã hex>`. Cài trên máy mới thì chạy `deploy/setup-server.sh` trước.

### Lệnh Build & Publish

#### 1. Biên dịch thông thường (Debug/Release để chạy thử):
```bash
# Restore các package
dotnet restore

# Build dự án
dotnet build VPSManager.slnx -c Release
```

#### 2. Biên dịch Native AOT (Tạo file .exe chạy độc lập không phụ thuộc Runtime):
```bash
build_aot.bat
```

Kết quả nằm trong thư mục `output\`, gồm `VPSManager.exe`, `DownloadTools.exe` và các file `.dll` dùng chung. Khi chép sang VPS phải giữ các file `.dll` này cạnh file `.exe`.

### Phát hành bản cập nhật cho khách
Cả hai ứng dụng kiểm tra `update.json` ở nhánh `main` khi khởi động và mỗi 6 giờ. Có bản mới thì cuối menu hiện ô *Có bản mới* với nút **Cập nhật**: ứng dụng tự tải, thay file và mở lại. Lỗi giữa chừng thì bản cũ được khôi phục.

1. Chạy `release.bat 2.1.0` (số phiên bản phải lớn hơn bản trước) và nhập một câu mô tả. Kết quả nằm trong `output\release\`.
2. Giải nén và mở thử cả hai ứng dụng trong `CloudSun-2.1.0.zip`.
3. Tải file zip lên release có tag `app` (lần đầu thì tạo release này, bỏ chọn *Set as the latest release*).
4. Chép `output\release\update.json` ra thư mục gốc của nhánh `main`. Phải làm **sau** bước 3. Khách bắt đầu thấy thông báo sau khoảng 5 phút, hoặc ở lần kiểm tra kế tiếp.

* **Bản phát hành bị lỗi:** không quay lui được số phiên bản; sửa rồi phát hành số lớn hơn. Để tạm dừng cập nhật, xóa `update.json` khỏi nhánh `main`.
* **Khóa ký:** nằm tại `%USERPROFILE%\.cloudsun\update-signing.key`, ngoài repository. Ứng dụng chỉ cài bản được ký bằng khóa này. Phải sao lưu và **không bao giờ đưa lên GitHub**: mất khóa thì mọi máy khách phải tải tay bản mới; lộ khóa thì người khác có thể giả mạo bản cập nhật.

### Cấu trúc source
* `src/VPSManager`: ứng dụng quản trị VPS.
* `src/DownloadTools`: ứng dụng tải công cụ.
* `src/VPSManager.Shared`: theme, icon, hộp thoại, logger và phần tự cập nhật dùng chung.
* `server/telegram-bot`: máy chủ của bot Telegram.
* `tools/ReleaseTool.cs`: đóng gói và ký bản cập nhật, được `release.bat` gọi.

---

## 🔒 Yêu cầu Quyền hạn
* `VPSManager.exe` cần được chạy dưới quyền **Administrator** (Run as Administrator) để có thể thực thi các tác vụ hệ thống:
  * Đọc registry cổng RDP, chặn IP bằng IPsec và mở cổng RDP mới trên Windows Firewall.
  * Thay đổi tên Username / Password của tài khoản Windows Local.
  * Truy cập đọc Security Event Log để quét lịch sử đăng nhập.
  * Dọn dẹp RAM của các tiến trình hệ thống khác.
* Windows sẽ tự hỏi quyền Administrator khi mở `VPSManager.exe`. Trạng thái quyền hiển thị ở cuối menu bên trái.
* `DownloadTools.exe` không cần quyền Administrator.
