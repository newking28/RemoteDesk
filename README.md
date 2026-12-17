# RemoteDesk

Phần mềm điều khiển máy tính từ xa cho Windows: một file `RemoteDesk.exe` duy nhất (vừa là máy được điều khiển, vừa là máy điều khiển), đăng nhập bằng **ID + mật khẩu**, mã hóa đầu-cuối, và được thiết kế **ưu tiên cho màn hình cảm ứng**: mọi phím tắt (Ctrl+C, Ctrl+V, Alt+Tab, Ctrl+Alt+Del, Win…) đều có nút bấm/menu riêng nên điều khiển được từ máy tính bảng hay màn hình cảm ứng không có bàn phím.

Ngoài bản Windows còn có **bản web cho iPhone, iPad, Android**: mở bằng trình duyệt, thêm vào màn hình chính là dùng như một app, không phải cài gì.

| Cửa sổ chính | Đang điều khiển, bật bàn phím phím tắt |
|---|---|
| ![Cửa sổ chính của RemoteDesk](docs/images/windows-main.png) | ![Thanh công cụ và bàn phím phím tắt khi điều khiển](docs/images/windows-viewer.png) |

| Điện thoại: kết nối | Điện thoại: đang điều khiển | Điện thoại: menu phím tắt |
|---|---|---|
| <img src="docs/images/phone-connect.png" width="240" alt="Màn hình kết nối trên điện thoại"> | <img src="docs/images/phone-session.png" width="240" alt="Đang điều khiển máy tính từ điện thoại"> | <img src="docs/images/phone-shortcuts.png" width="240" alt="Menu phím tắt trên điện thoại"> |

## Tải về

Vào mục [**Releases**](https://github.com/newking28/RemoteDesk/releases/latest) và tải:

- `RemoteDesk.exe`: bản Windows, chỉ một file, chạy luôn không cần cài. Bản này gắn sẵn máy chủ trung gian `remote.army2.net:21800`, nên mở lên là kết nối được qua Internet.
- `RemoteDesk-1.0.0.zip`: gồm `RemoteDesk.exe` và thư mục `relay` (máy chủ trung gian dựng sẵn cho Linux và Windows, kèm giao diện web), dùng khi muốn tự dựng máy chủ trung gian riêng.

Trên điện thoại: mở [https://remote.army2.net](https://remote.army2.net) bằng Safari (iPhone) hoặc Chrome (Android), rồi làm theo phần [Điều khiển từ iPhone, iPad, Android](#điều-khiển-từ-iphone-ipad-android-trình-duyệt).

Muốn dùng máy chủ trung gian của riêng bạn: xem phần [Kết nối qua Internet](#kết-nối-qua-internet-dựng-máy-chủ-trung-gian), rồi build lại exe với địa chỉ máy chủ đó (phần [Build](#build)).

## Tính năng chính

**Kết nối**
- ID 9 chữ số cố định theo máy + mật khẩu tạm thời (tự đổi được sau mỗi phiên) và/hoặc mật khẩu cố định cho truy cập không cần người trực.
- Tự tìm máy trong mạng LAN theo ID; kết nối trực tiếp bằng IP; kết nối qua Internet thông qua **máy chủ trung gian (relay) do bạn tự dựng** (file Go chạy trên VPS Linux, hoặc chạy ngay trong RemoteDesk trên Windows).
- Hỏi xác nhận trước khi cho phép kết nối (tùy chọn), khóa IP đoán sai mật khẩu nhiều lần, phân quyền: điều khiển / clipboard / truyền file / công cụ hệ thống.
- 4 chế độ kết nối: Điều khiển, Chỉ xem, Truyền file, Chat.
- **Điều khiển từ iPhone, iPad, Android** bằng trình duyệt, không cần cài app: máy chủ trung gian phục vụ luôn giao diện web qua HTTPS (xem phần riêng ở dưới).
- Danh bạ (lưu mật khẩu đã mã hóa DPAPI, hiện trạng thái trực tuyến), lịch sử kết nối gần đây, danh sách máy trong LAN.

**Hình ảnh mượt**
- Chụp màn hình bằng DXGI Desktop Duplication (tự chuyển sang GDI khi cần), chỉ gửi vùng thay đổi.
- Bộ mã hóa ảnh theo ô 64×64: ô một màu, ô bảng màu nén (chữ/giao diện sắc nét), JPEG cho vùng ảnh/video, hoặc không mất dữ liệu.
- Tự điều chỉnh chất lượng theo đường truyền, điều tiết bằng xác nhận khung hình (không bao giờ dồn ứ độ trễ).
- 5 mức chất lượng (Tự động, Chất lượng cao, Cân bằng, Tốc độ, Nét tuyệt đối), tới 60 khung hình/giây, độ phân giải truyền 25–100 %, chế độ đen trắng tiết kiệm băng thông.
- Nhiều màn hình (chọn từng màn hình hoặc tất cả), con trỏ chuột thật của máy kia, phóng to/thu nhỏ, toàn màn hình.

**Cảm ứng và phím tắt không cần bàn phím**
- Menu **Phím tắt**: Sao chép, Dán, Cắt, Hoàn tác, Làm lại, Chọn tất cả, Lưu, Tìm kiếm, In, Ctrl+Alt+Del, Task Manager, Alt+Tab, Alt+F4, Win, Win+D/E/R/L/Tab/I/X, chụp vùng màn hình, menu chuột phải, F1–F12, phím mũi tên, Home/End/PgUp/PgDn…, cộng thêm **phím tắt tùy chỉnh** do bạn tự tạo.
- Dải phím **Ctrl / Alt / Shift / Win dính**: chạm một lần = giữ cho lần bấm tiếp theo, chạm hai lần = khóa giữ.
- **Bàn phím ảo** ở đáy màn hình: tab phím tắt nhanh (nút to) và bàn phím QWERTY đầy đủ, có lặp phím khi giữ.
- Ô **gõ văn bản** gửi thẳng sang máy kia (hỗ trợ tiếng Việt có dấu, không phụ thuộc bộ gõ của máy kia).
- 3 chế độ cảm ứng: **Chạm trực tiếp** (chạm đâu nhấp đó), **Touchpad** (con trỏ ảo như bàn di chuột laptop), hoặc **Cảm ứng gốc** (truyền nguyên cảm ứng đa điểm sang máy kia). Hỗ trợ bút cảm ứng.

**Tiện ích**
- Đồng bộ clipboard hai chiều (văn bản và hình ảnh), gửi/lấy clipboard thủ công.
- Truyền file hai khung (Máy này | Máy kia): tải lên/tải về cả thư mục, kéo thả từ Explorer, tạo/xóa/đổi tên, hiện tốc độ và tiến độ.
- Chat với bong bóng tin nhắn, trả lời nhanh, đếm tin chưa đọc.
- Thông tin hệ thống máy kia, quản lý tiến trình (kết thúc tiến trình), chạy lệnh/mở ứng dụng.
- Khóa máy, Đăng xuất, Khởi động lại, Tắt máy, Ngủ, Ctrl+Alt+Del.
- Chụp ảnh màn hình máy kia (PNG), quay video phiên làm việc (AVI).
- Chế độ dịch vụ Windows: truy cập không cần người trực, điều khiển được màn hình UAC, màn hình khóa và màn hình đăng nhập.
- Bảng phiên đang mở ở góc màn hình máy được điều khiển (tạm dừng quyền điều khiển, chat, ngắt). Từ Windows 10 bản 2004 trở lên, bảng này không hiện trong hình gửi đi.
- Máy được ghost hoặc nhân bản tự nhận ra mình đang chạy trên phần cứng khác và đổi sang ID riêng ở lần mở đầu tiên. Thay ổ cứng hay mainboard thì ID vẫn giữ nguyên. Muốn tự đổi: *Cài đặt → Chung → Tạo ID mới*.
- Mở một bản `RemoteDesk.exe` khác khi đang có bản cũ chạy ngầm: RemoteDesk hỏi dùng bản nào, rồi tự đóng bản cũ nếu bạn chọn bản vừa mở.

## Yêu cầu

- Chạy: Windows 7 SP1 / 8.1 / 10 / 11 có **.NET Framework 4.8** (Windows 10 bản 1903 trở lên và Windows 11 đã có sẵn).
- Build: **.NET SDK 6 trở lên** (dùng để biên dịch cho .NET Framework 4.8). Không cần Visual Studio. Nếu máy chưa cài *.NET Framework 4.8 Developer Pack*, lần build đầu cần Internet để `dotnet` tự tải gói tham chiếu.
- Máy chủ trung gian đã có bản dựng sẵn cho Linux (amd64, arm64) và Windows trong `relay-go\dist\`, không cần cài Go. Chỉ khi sửa mã nguồn trong `relay-go\` mới cần **Go 1.24+** và chạy `relay-go\build-relay.bat` (lần đầu cần Internet).

## Build

```bat
build.bat
```

Kết quả: `dist\RemoteDesk.exe` và thư mục `dist\relay\` (máy chủ trung gian dựng sẵn kèm giao diện web). Chỉ cần mang file `RemoteDesk.exe` sang máy khác là chạy được.

Đã có máy chủ trung gian (xem phần "Kết nối qua Internet")? Gắn sẵn địa chỉ của nó vào exe để mọi máy chạy lên là kết nối được qua Internet, không phải vào Cài đặt:

```bat
build.bat relay.ten-mien-cua-ban.com:21800
```

Địa chỉ gắn sẵn được điền vào ô *Máy chủ trung gian* ở lần chạy đầu. Máy nào đã tự điền một máy chủ khác thì giữ nguyên; người dùng xóa ô này đi thì RemoteDesk không tự điền lại. Chạy `build.bat` không kèm địa chỉ để có bản không gắn sẵn.

Hoặc dùng lệnh trực tiếp (thêm `-p:DefaultRelay=địa-chỉ:cổng` để gắn sẵn máy chủ trung gian):

```bat
dotnet build RemoteDesk.csproj -c Release -o dist
```

## Sử dụng nhanh

**Máy cần được hỗ trợ (máy bị điều khiển):** mở `RemoteDesk.exe`, đọc **ID** và **Mật khẩu** ở thẻ "Cho phép điều khiển máy này" cho người hỗ trợ (nút "Sao chép ID và mật khẩu" để gửi qua Zalo/Messenger).

**Máy điều khiển:** nhập ID (hoặc địa chỉ IP) và mật khẩu ở thẻ "Điều khiển máy tính khác", chọn chế độ rồi bấm **Kết nối**.

- Cùng mạng LAN: nhập ID là kết nối được ngay (tự tìm máy), hoặc nhập IP trong LAN.
- Khác mạng (qua Internet): cả hai máy phải điền cùng một **máy chủ trung gian** trong *Cài đặt → Kết nối* (xem phần dưới), hoặc dùng bản exe đã gắn sẵn máy chủ trung gian (xem phần Build).

**Lần đầu chạy:** file `RemoteDesk.exe` chưa có chữ ký số, nên khi tải về qua trình duyệt, Zalo hay Messenger, Windows có thể hiện "Windows đã bảo vệ PC của bạn". Bấm **Thông tin thêm** → **Vẫn chạy**. Nếu phần mềm diệt virus chặn nhầm (hay gặp với phần mềm điều khiển từ xa chưa ký số), thêm file vào danh sách cho phép. Máy Windows 11 bật *Smart App Control* sẽ chặn hẳn file chưa ký số; muốn chạy trên các máy đó cần ký file exe bằng chứng thư ký mã (code signing). Windows cũng có thể hỏi cho phép RemoteDesk qua tường lửa: chọn **Cho phép**.

## Điều khiển bằng cảm ứng

Chọn chế độ ở nút **Chuột** trên thanh công cụ.

| Thao tác | Chạm trực tiếp (mặc định) | Touchpad |
|---|---|---|
| Chạm 1 ngón | Nhấp chuột trái tại điểm chạm | Nhấp chuột trái tại con trỏ |
| Chạm 2 lần | Nhấp đúp | Nhấp đúp |
| Chạm giữ ~0,5 giây | Nhấp chuột phải | — |
| Kéo 1 ngón | Kéo thả (giữ chuột trái) | Di chuyển con trỏ |
| Chạm 2 lần rồi giữ và kéo | — | Kéo thả |
| Chạm 2 ngón | Nhấp chuột phải | Nhấp chuột phải |
| Vuốt 2 ngón | Cuộn | Cuộn |
| Chụm/mở 2 ngón | Phóng to/thu nhỏ hình | Phóng to/thu nhỏ hình |
| Kéo 3 ngón | Di chuyển vùng xem khi đang phóng to | Di chuyển vùng xem |
| Chạm nhanh 3 ngón | Hiện/ẩn bàn phím ảo | Hiện/ẩn bàn phím ảo |

Chế độ **Cảm ứng gốc** gửi nguyên các điểm chạm (tối đa 10) sang máy kia — phù hợp khi máy kia cũng là máy cảm ứng (Windows 8 trở lên).

Menu **Chuột** còn có: nhấp chuột phải ở lần chạm tới, giữ chuột trái để kéo thả, nhấp đúp, nhấp chuột giữa, cuộn lên/xuống, chế độ chỉ xem.

## Phím tắt không cần bàn phím

- **Phím tắt ▾**: các phím tắt hay dùng nằm ngay đầu menu (Sao chép, Dán, Cắt, Hoàn tác, Chọn tất cả, Chuyển cửa sổ, Ctrl+Alt+Del, menu Start), tiếp theo là các nhóm Chỉnh sửa / Hệ thống / Phím đơn (Esc, Tab, Enter, F1–F12, phím mũi tên…) / Tùy chỉnh. "Thêm phím tắt..." để tự tạo tổ hợp (ví dụ Ctrl+Shift+T) — được lưu lại và hiện cả trên bàn phím ảo.
- **Ctrl Alt Shift Win** trên thanh công cụ: chạm 1 lần (sáng) = áp dụng cho một phím hoặc một lần nhấp chuột tiếp theo; chạm 2 lần (khóa) = giữ cho tới khi chạm lại. Ví dụ chọn nhiều file: chạm Ctrl 2 lần cho khóa lại, chạm vào từng file, xong chạm Ctrl thêm lần nữa để nhả.
- **Bàn phím**: bật bàn phím ảo ở đáy màn hình; ô nhập văn bản cho phép gõ tiếng Việt trên máy của bạn rồi gửi sang.
- Bàn phím cảm ứng của Windows, bảng emoji và bút viết tay đều gõ được sang máy kia. Khi đang bật Ctrl/Alt/Win dính, chạm một chữ trên bàn phím cảm ứng sẽ gửi tổ hợp phím (ví dụ Ctrl dính + c = Ctrl+C).

**Gõ tiếng Việt:** chỉ bật bộ gõ (Unikey, EVKey…) ở **một** trong hai máy. Bật ở máy của bạn thì chữ đã có dấu được gửi thẳng sang. Bật ở máy kia thì máy kia tự ghép dấu. Bật ở cả hai máy có thể làm dấu bị ghép hai lần.

## Kết nối qua Internet: dựng máy chủ trung gian

Hai máy khác mạng không tự tìm thấy nhau được (đều nằm sau modem), nên cần một máy có IP công cộng làm điểm hẹn. UltraViewer hay TeamViewer cũng vậy, chỉ là họ tự vận hành máy chủ. Máy chủ trung gian chỉ chuyển tiếp dữ liệu đã mã hóa, **không thể xem nội dung phiên** (mật khẩu không bao giờ được gửi qua mạng). Cần một **VPS** (hosting web PHP thông thường không chạy được), mở cổng **TCP 21800**. Không cần viết thêm code gì: máy chủ đã có sẵn trong `relay-go\`.

**Cài lên VPS Linux bằng một lệnh (chạy trên Windows, trong thư mục dự án):**

```powershell
powershell -ExecutionPolicy Bypass -File relay-go\deploy-relay.ps1 root@IP-VPS
```

Lệnh này chép máy chủ lên VPS qua SSH và cài nó thành dịch vụ: tự chạy lại khi VPS khởi động, tự mở cổng trong tường lửa ufw, firewalld hoặc iptables, rồi tự kiểm tra máy chủ đã trả lời được chưa. Nếu được hỏi, gõ `yes` rồi nhập mật khẩu VPS. Tài khoản không phải root sẽ được hỏi thêm mật khẩu sudo. Tùy chọn: `-Port 21800` (cổng relay), `-SshPort 22`. Mạng công ty hoặc trường học hay chặn cổng lạ; khi đó dùng `-Port 443` (cổng của web bảo mật, gần như luôn mở), miễn là trên VPS chưa có web server nào chiếm cổng 443.

Muốn điều khiển cả từ iPhone, iPad, Android: thêm `-Domain tên-miền` vào lệnh trên (xem phần tiếp theo). Khi đó cổng 443 dành cho giao diện web, nên để máy chủ trung gian ở cổng 21800.

**Hoặc cài thủ công:** chép `relay-go\install-relay.sh` và thư mục `relay-go\dist\` lên VPS (WinSCP, MobaXterm…), rồi trên VPS chạy:

```bash
sed -i 's/\r$//' install-relay.sh
sudo bash install-relay.sh 21800
```

Sau khi cài:

- Nếu trang quản lý VPS có tường lửa riêng (Firewall, Security Group), mở cổng TCP 21800 ở đó.
- Muốn dùng tên miền: ở trang quản lý tên miền, thêm bản ghi **A** tên `relay`, giá trị là IP của VPS. Nếu tên miền dùng Cloudflare, để biểu tượng **đám mây màu xám (DNS only)**, vì chế độ proxy của Cloudflare chỉ cho dữ liệu web đi qua. Không có tên miền thì dùng thẳng IP của VPS.
- Xem nhật ký: `journalctl -u remotedesk-relay -f`. Gỡ bỏ: `systemctl disable --now remotedesk-relay`.

Tham số của máy chủ: `-port` là cổng lắng nghe, mặc định 21800; `-bind` là địa chỉ IP lắng nghe, nhiều địa chỉ cách nhau bằng dấu phẩy, mặc định mọi địa chỉ IPv4 và IPv6. Có bản dựng sẵn cho Linux amd64 và arm64; script tự chọn đúng bản.

**Windows:** chạy `RemoteDesk.exe --relay 21800` (cửa sổ dòng lệnh), hoặc bật *Cài đặt → Kết nối → Chạy máy chủ trung gian trên máy này*; nhớ mở cổng 21800 trên tường lửa và chuyển tiếp cổng (port forwarding) trên modem.

Sau đó trên **mọi máy** dùng RemoteDesk: *Cài đặt → Kết nối → Máy chủ trung gian* = `IP-hoặc-tên-miền:21800` → **Kiểm tra** → **Lưu cài đặt**. Ô trạng thái ở góc trên chuyển sang chấm xanh **Trực tuyến** (khi chưa có máy chủ trung gian, ô này ghi "Chỉ trong mạng LAN"). Đỡ phải điền từng máy: build một lần bằng `build.bat IP-hoặc-tên-miền:21800` rồi phát file `RemoteDesk.exe` đó cho mọi người (xem phần Build).

## Điều khiển từ iPhone, iPad, Android (trình duyệt)

Máy chủ trung gian có thể kèm một giao diện web. Trên điện thoại chỉ cần mở `https://tên-miền-của-bạn`, nhập **ID** và **mật khẩu** của máy Windows là điều khiển được, không phải cài app từ App Store. Máy Windows không phải đổi gì: vẫn chạy `RemoteDesk.exe` như cũ và dùng cùng máy chủ trung gian.

Dữ liệu được mã hóa đầu-cuối ngay trong trình duyệt. Mật khẩu không được gửi qua mạng, VPS chỉ chuyển tiếp dữ liệu đã mã hóa.

### Cần có

- Một VPS Linux và một tên miền (hoặc tên miền con, ví dụ `relay.ten-mien-cua-ban.com`).
- Bản ghi **A** của tên miền đó trỏ về IP của VPS (VPS chỉ có IPv6 thì dùng bản ghi **AAAA**). Nếu dùng Cloudflare, để biểu tượng đám mây màu xám (DNS only).
- Mở cổng TCP **21800**, **80** và **443** trong tường lửa ở trang quản lý VPS (nếu có).
- iPhone, iPad chạy iOS 16.4 trở lên, hoặc Chrome, Edge, Safari bản mới trên thiết bị khác.

### Cài đặt

Chạy trên Windows, trong thư mục dự án:

```powershell
powershell -ExecutionPolicy Bypass -File relay-go\deploy-relay.ps1 root@IP-VPS -Domain relay.ten-mien-cua-ban.com
```

Hoặc cài thủ công: chép `relay-go\install-relay.sh`, thư mục `relay-go\dist\` và thư mục `relay-go\web\` lên cùng một chỗ trên VPS, rồi chạy:

```bash
sed -i 's/\r$//' install-relay.sh
sudo bash install-relay.sh 21800 relay.ten-mien-cua-ban.com
```

Script chép giao diện web, mở cổng, xin chứng chỉ HTTPS miễn phí của Let's Encrypt (tự gia hạn), rồi kiểm tra trang đã mở được chưa. Nếu tên miền chưa trỏ đúng hoặc cổng bị chặn, script nói rõ cần sửa gì. Sửa DNS xong không phải cài lại: máy chủ tự xin chứng chỉ trong khoảng 2 phút. Mở cổng xong thì mở lại trang trên điện thoại rồi đợi khoảng 1 phút.

**VPS đã có sẵn web server** (nginx, Apache, Caddy…) ở cổng 80 hoặc 443: script không đụng vào web server đó. Giao diện web chạy nội bộ ở `127.0.0.1:21880`, và script in sẵn đoạn cấu hình nginx hoặc Apache để bạn dán vào. Dán xong, chạy lại script để kiểm tra. Nếu không cần web server đó, script in lệnh để tắt nó, tắt xong chạy lại script là RemoteDesk tự lo HTTPS.

**Cập nhật:** chạy lại đúng lệnh cài ở trên, nhớ kèm tên miền. Nếu bỏ tên miền, giao diện web sẽ tắt và chỉ còn máy chủ trung gian. Các phiên đang mở bị ngắt vài giây rồi tự kết nối lại.

### Dùng trên điện thoại

1. Mở `https://relay.ten-mien-cua-ban.com` bằng **Safari**.
2. Bấm nút **Chia sẻ** (hình vuông có mũi tên lên), chọn **Thêm vào MH chính**, rồi bấm **Thêm**. Từ iOS 26, nút Chia sẻ nằm trong menu **•••** cạnh thanh địa chỉ và mục này tên là **Thêm vào Màn hình chính**.
3. Mở RemoteDesk từ biểu tượng mới trên màn hình chính: trang chạy toàn màn hình như một app.
4. Nhập ID và mật khẩu của máy Windows, bấm **Kết nối**.

Trên Android: mở bằng Chrome, bấm menu **⋮**, chọn **Thêm vào màn hình chính**.

### Giới hạn

- Chỉ kết nối qua máy chủ trung gian này. Máy Windows phải đang mở RemoteDesk và điền cùng máy chủ đó trong *Cài đặt → Kết nối*. Trình duyệt không tự tìm máy trong LAN và không nối thẳng bằng IP được.
- Phải mở bằng `https://` và đúng tên miền. Mở bằng IP hoặc `http://` thì trình duyệt không cho dùng phần mã hóa.
- iOS tạm dừng trang khi khóa máy hoặc chuyển sang app khác. Quá khoảng 30 giây thì phiên bị ngắt; khi mở lại, trang tự kết nối lại (nếu iOS đã đóng hẳn trang thì phải nhập lại).
- Khi mạng mất mà không báo (đổi Wi-Fi sang 4G, vào thang máy), sau 4–6 giây trang hiện **Mất tín hiệu** và tự nối lại khi có mạng. Phím hay nút chuột đang giữ trên máy Windows được nhả ra ngay khi nối lại.
- Mật khẩu chỉ được lưu trên điện thoại khi bạn bật **Ghi nhớ mật khẩu trên máy này**. Trình duyệt lưu nó không mã hóa, nên đừng bật trên điện thoại dùng chung.
- Trong phiên, trang giữ cho màn hình điện thoại không tự tắt. Riêng iOS 16.4 đến 18.3, tính năng này không chạy khi mở từ biểu tượng trên màn hình chính: vào *Cài đặt → Màn hình & Độ sáng → Tự động khóa* để tăng thời gian.
- Bản web không có truyền file và quay video. Clipboard không tự đồng bộ mà gửi, lấy bằng nút bấm, vì điện thoại chỉ cho trang web dùng clipboard khi bạn chạm. Cần những việc này thì dùng bản Windows.
- Trang web do VPS của bạn phát ra. Ai chiếm được VPS thì có thể sửa trang để lấy mật khẩu, nên hãy giữ VPS an toàn và chỉ nhập mật khẩu trên tên miền của chính bạn.
- Cùng lúc tối đa 500 phiên web. Nhiều điện thoại dùng chung một địa chỉ IP (mạng 4G, văn phòng) vẫn vào được: mỗi địa chỉ IP được khoảng 160 phiên cùng lúc và 120 lần kết nối mỗi phút. Mỗi máy Windows nhận tối đa 20 lần kết nối mỗi phút, tính chung cả web và bản Windows.

### Tham số của máy chủ trung gian

| Tham số | Ý nghĩa |
|---|---|
| `-web-domain tên-miền` | Phục vụ giao diện web bằng HTTPS ở cổng 443, tự xin và gia hạn chứng chỉ, chuyển cổng 80 sang `https://` |
| `-web-email email` | Email gửi cho Let's Encrypt (không bắt buộc) |
| `-web-cache thư-mục` | Nơi lưu chứng chỉ, mặc định `/var/lib/remotedesk-relay/certs` (trên Windows: thư mục `certs` cạnh file chạy) |
| `-web-listen địa-chỉ:cổng` | Phục vụ giao diện web bằng HTTP thường, để thử hoặc để chạy sau nginx, Apache, Caddy, ví dụ `127.0.0.1:8080` |
| `-web-dir thư-mục` | Thư mục giao diện web, mặc định `/usr/local/share/remotedesk-relay/web` (trên Windows: thư mục `web` cạnh file chạy) |
| `-trust-proxy` | Lấy IP người dùng từ `X-Forwarded-For` khi chạy sau web server ở cùng máy hoặc mạng nội bộ |
| `-lookup tên-miền` | Chỉ in các địa chỉ IP mà tên miền đang trỏ về rồi thoát (hỏi thẳng máy chủ DNS của tên miền) |

Thử ngay trên máy Windows, không cần VPS:

```bat
relay-go\dist\relay-windows-amd64.exe -bind 127.0.0.1 -port 21800 -web-listen 127.0.0.1:8080 -web-dir relay-go\web
```

rồi mở `http://127.0.0.1:8080` trong trình duyệt trên chính máy đó.

### Gặp sự cố

| Hiện tượng | Cách xử lý |
|---|---|
| Không mở được trang, hoặc báo kết nối không an toàn | Chứng chỉ chưa được cấp. Mở `http://tên-miền-của-bạn` (không có chữ s) để xem lý do, hoặc xem bằng `journalctl -u remotedesk-relay -n 50`. Không mở được cả trang đó thì tên miền chưa trỏ về VPS hoặc cổng 80, 443 bị chặn. Sửa xong mà muốn xin lại ngay: `systemctl restart remotedesk-relay`. |
| Trang ghi "Chưa có giao diện web" | Thiếu thư mục web trên VPS: chạy lại lệnh cài kèm tên miền. |
| Trang mở được nhưng không kết nối được máy nào | Máy Windows chưa mở RemoteDesk hoặc đang dùng máy chủ trung gian khác. Nếu tên miền dùng Cloudflare, để biểu tượng đám mây màu xám, vì đám mây màu cam không cho cổng 21800 đi qua. Nếu chạy sau nginx, kiểm tra cấu hình có hai dòng `Upgrade` và `Connection`. |
| Vừa cập nhật mà trang vẫn như cũ | Trang đang mở vẫn chạy bản cũ. Đóng hẳn trang (hoặc app trên màn hình chính) rồi mở lại là có bản mới. Riêng biểu tượng có thể giữ bản cũ tới một ngày. |

## Chế độ dịch vụ (truy cập không cần người trực)

*Cài đặt → Dịch vụ → Cài đặt dịch vụ* (cần quyền quản trị). RemoteDesk được cài vào `Program Files` và chạy nền dưới dạng dịch vụ Windows, nhờ đó:

- Máy luôn sẵn sàng sau khi khởi động, kể cả khi chưa ai đăng nhập.
- Điều khiển được hộp thoại UAC, màn hình khóa, màn hình đăng nhập; gửi được Ctrl+Alt+Del thật.

Dịch vụ chạy bằng quyền hệ thống, nhưng những việc làm trên file và chương trình đều được làm **dưới tên người đang đăng nhập** trên máy đó: truyền file, xem thư mục, chạy lệnh, mở chương trình, tắt tiến trình. Nhờ vậy người điều khiển không đọc được file mà chính người dùng máy đó không được phép đọc. Khi máy đang ở màn hình đăng nhập (chưa ai đăng nhập), vẫn điều khiển và khởi động lại máy được, còn truyền file và chạy chương trình sẽ báo "Chưa có người dùng nào đăng nhập trên máy kia"; đăng nhập xong là dùng được.

Nên bật **mật khẩu cố định** (*Cài đặt → Bảo mật*) trước khi dùng chế độ này. Gỡ bằng nút *Gỡ dịch vụ*.

Dịch vụ chạy bản sao riêng của RemoteDesk trong `Program Files`. Khi thay bằng bản exe mới (ví dụ bản vừa gắn sẵn máy chủ trung gian), mở bản mới rồi bấm *Cài đặt → Dịch vụ → Cài đặt lại dịch vụ* để dịch vụ dùng bản mới; trang Dịch vụ sẽ nhắc khi dịch vụ đang chạy một bản khác.

Máy chưa cài dịch vụ thì RemoteDesk không điều khiển được màn hình khóa và màn hình đăng nhập. Vì vậy, khi bạn khóa, đăng xuất, cho ngủ hay khởi động lại máy kia, RemoteDesk sẽ hỏi lại và nói rõ là sau đó cần người ở máy kia đăng nhập và mở lại RemoteDesk (hoặc bật *Khởi động cùng Windows*).

## Cổng mạng

| Cổng | Giao thức | Dùng cho |
|---|---|---|
| 21800 | TCP | Máy chủ trung gian (chỉ cần mở trên máy chạy relay) |
| 21801 | TCP | Kết nối trực tiếp / trong LAN tới máy được điều khiển |
| 21802 | UDP | Tìm máy trong LAN |
| 443, 80 | TCP | Giao diện web cho điện thoại và xin chứng chỉ HTTPS (chỉ trên VPS, khi cài kèm tên miền) |

Lần đầu chạy, Windows có thể hỏi cho phép RemoteDesk qua tường lửa — hãy chọn **Cho phép** (mạng riêng). Có thể mở sẵn bằng *Cài đặt → Kết nối → Mở tường lửa*.

## Gặp sự cố

| Hiện tượng | Cách xử lý |
|---|---|
| Ô trạng thái ghi "Chỉ trong mạng LAN" | Chưa điền máy chủ trung gian hoặc không tới được máy chủ đó: *Cài đặt → Kết nối*, bấm **Kiểm tra**. |
| Báo ID đang được dùng trên một máy khác | Hai máy trùng ID (hay gặp ở máy ghost dùng bản RemoteDesk cũ): *Cài đặt → Chung → Tạo ID mới* trên một máy. |
| Mở bản mới mà vẫn hiện bản cũ | Bản cũ còn chạy ngầm ở khay hệ thống: bấm chuột phải vào biểu tượng RemoteDesk ở góc phải thanh tác vụ, chọn **Thoát**, rồi mở lại bản mới. |
| Không tìm thấy máy có ID này | Máy kia phải đang mở RemoteDesk, và hai máy phải điền **cùng một** máy chủ trung gian. |
| Windows chặn file khi chạy lần đầu | Xem đoạn "Lần đầu chạy" ở phần Sử dụng nhanh. |
| Khóa hoặc khởi động lại máy kia xong không vào lại được | Cài chế độ dịch vụ trên máy kia (phần Chế độ dịch vụ). |
| Chữ tiếng Việt bị lặp dấu | Chỉ bật bộ gõ ở một trong hai máy. |

## Bảo mật

- Xác thực bằng SPAKE2 (nhóm MODP 2048-bit): mật khẩu không bao giờ đi qua mạng, kẻ nghe lén hay máy chủ trung gian không thể dò mật khẩu ngoại tuyến.
- Mỗi phiên có khóa riêng: AES-256-CTR + HMAC-SHA256 cho mọi gói tin, chống sửa đổi và phát lại.
- Khóa địa chỉ IP 5 phút sau 5 lần nhập sai trong 5 phút (IPv6 tính theo cả dải /64); nếu có từ 30 lần sai trong 10 phút từ mọi nơi, máy tạm ngừng nhận kết nối mới 2 phút. Mật khẩu tạm có thể tự đổi sau mỗi phiên.
- Mật khẩu cố định và mật khẩu lưu trong danh bạ được mã hóa bằng Windows DPAPI.

## Dòng lệnh

| Lệnh | Ý nghĩa |
|---|---|
| `RemoteDesk.exe` | Mở giao diện chính |
| `RemoteDesk.exe --minimized` | Khởi động thu nhỏ xuống khay hệ thống |
| `RemoteDesk.exe --relay [cổng]` | Chạy máy chủ trung gian (mở cửa sổ dòng lệnh, Ctrl+C để dừng) |
| `RemoteDesk.exe --add-firewall` | Thêm quy tắc tường lửa (cần quyền quản trị) |
| `RemoteDesk.exe --install-service` / `--uninstall-service` | Cài / gỡ dịch vụ Windows (cần quyền quản trị) |
| `RemoteDesk.exe --selftest [all\|net\|codec\|integration] [tệp-kết-quả]` | Tự kiểm tra; mặc định chạy tất cả và ghi kết quả vào `%TEMP%\RemoteDesk-selftest.txt` |
| `RemoteDesk.exe --selftest relay [tệp-kết-quả] [máy-chủ:cổng]` | Kiểm tra một máy chủ trung gian đang chạy |

## Cấu trúc mã nguồn

```
RemoteDesk.csproj, app.manifest, app.ico, build.bat
src/Foundation   giao thức, cấu hình, tiện ích, giao diện dùng chung, điểm khởi động
src/Net          kênh mã hóa SPAKE2/AES, relay, kết nối trực tiếp, tìm máy LAN, máy chủ trung gian
src/Capture      chụp màn hình DXGI/GDI, mã hóa/giải mã khung hình, con trỏ chuột
src/Host         phía máy được điều khiển: phiên, gửi hình, mô phỏng chuột/phím/cảm ứng, công cụ hệ thống
src/ViewerCore   khung hiển thị màn hình từ xa, cử chỉ cảm ứng, bắt phím hệ thống
src/ViewerUi     cửa sổ phiên điều khiển, thanh công cụ, menu phím tắt, bàn phím ảo
src/Files        truyền file
src/Features     clipboard, chat, thông tin hệ thống, tiến trình, ghi hình
src/MainUi       cửa sổ chính, cài đặt, xác nhận kết nối, bảng phiên đang mở
src/Service      dịch vụ Windows và tiến trình agent
src/Tests        bài tự kiểm tra ghép máy điều khiển với máy được điều khiển
relay-go         máy chủ trung gian viết bằng Go (Linux/Windows), bản dựng sẵn trong dist\,
                 install-relay.sh (cài trên VPS), deploy-relay.ps1 (chép và cài từ Windows),
                 build-relay.bat (build lại từ mã nguồn)
relay-go/web     giao diện web cho điện thoại: js/core (kết nối, mã hóa, giải mã hình), js/ui (màn hình, cử chỉ, phím tắt)
docs/images      ảnh minh họa trong README
```
