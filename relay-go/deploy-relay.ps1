param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Server,
    [int]$Port = 21800,
    [int]$SshPort = 22,
    [string]$Domain = ""
)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

function Write-Step([string]$text) { Write-Host "[RemoteDesk] $text" -ForegroundColor Cyan }
function Stop-Deploy([string]$text) { Write-Host "[RemoteDesk] Lỗi: $text" -ForegroundColor Red; exit 1 }

foreach ($tool in @("ssh.exe", "tar.exe")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        Stop-Deploy "Không tìm thấy $tool. Windows 10 (1803 trở lên) và Windows 11 có sẵn; nếu thiếu, bật OpenSSH Client trong Cài đặt > Ứng dụng > Tính năng tùy chọn."
    }
}
if ($Port -lt 1 -or $Port -gt 65535) { Stop-Deploy "Cổng không hợp lệ: $Port" }
if ($SshPort -lt 1 -or $SshPort -gt 65535) { Stop-Deploy "Cổng SSH không hợp lệ: $SshPort" }
if ($Server -notmatch '^([A-Za-z0-9._-]+@)?[A-Za-z0-9._:-]+$') { Stop-Deploy "Địa chỉ VPS không hợp lệ: $Server (ví dụ: root@203.0.113.10)" }
$Domain = ($Domain.Trim().ToLowerInvariant() -replace '^https?://', '' -replace '/.*$', '').TrimEnd('.')
if ($Domain) {
    if ($Domain.Length -gt 253 -or $Domain -cnotmatch '^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,61}[a-z0-9]$') { Stop-Deploy "Tên miền không hợp lệ: $Domain (ví dụ: relay.example.com; tên miền có dấu thì nhập dạng xn--...)" }
    if ($Port -eq 80 -or $Port -eq 443) { Stop-Deploy "Cổng $Port dành cho giao diện web. Hãy chọn cổng khác cho máy chủ trung gian, ví dụ 21800." }
}

$files = @("install-relay.sh", "dist/relay-linux-amd64", "dist/relay-linux-arm64")
$needed = $files
if ($Domain) {
    $files += "web"
    $needed += "web/index.html"
}
foreach ($file in $needed) {
    if (-not (Test-Path -LiteralPath (Join-Path $here $file))) { Stop-Deploy "Thiếu file $file trong $here" }
}

$target = "/tmp/remotedesk-relay"
$unpack = "rm -rf $target && mkdir -p $target && tar --no-same-owner -xf - -C $target"
$options = "$Port"
if ($Domain) { $options = "$Port $Domain" }
$install = ('f={0}/install-relay.sh && sed -i ''s/\r$//'' $f && if [ $(id -u) -eq 0 ]; then bash $f {1}; else sudo bash $f {1}; fi' -f $target, $options)
$asRoot = $Server -like "root@*"

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("@echo off")
if ($asRoot) {
    $lines.Add("tar --format ustar -cf - $($files -join ' ') | ssh -p $SshPort $Server ""$unpack && $install""")
} else {
    $lines.Add("tar --format ustar -cf - $($files -join ' ') | ssh -p $SshPort $Server ""$unpack""")
    $lines.Add("if errorlevel 1 exit /b 1")
    $lines.Add("ssh -t -p $SshPort $Server ""$install""")
}
$lines.Add("exit /b %errorlevel%")

$batch = Join-Path ([IO.Path]::GetTempPath()) ("remotedesk-deploy-" + [Guid]::NewGuid().ToString("N") + ".cmd")
[IO.File]::WriteAllLines($batch, $lines, (New-Object Text.ASCIIEncoding))

if ($Domain) {
    Write-Step "Đang chép máy chủ trung gian và giao diện web lên $Server rồi cài đặt (cổng $Port, tên miền $Domain)."
} else {
    Write-Step "Đang chép máy chủ trung gian lên $Server và cài đặt (cổng $Port)."
}
if ($asRoot) {
    Write-Step "Nếu được hỏi, hãy gõ yes rồi nhập mật khẩu VPS."
} else {
    Write-Step "Có thể phải nhập mật khẩu VPS hai lần, và mật khẩu sudo."
}

Push-Location -LiteralPath $here
try {
    & $batch
    $code = $LASTEXITCODE
} finally {
    Pop-Location
    Remove-Item -LiteralPath $batch -Force -ErrorAction SilentlyContinue
}

if ($code -ne 0) { Stop-Deploy "Cài đặt chưa thành công (mã lỗi $code). Xem thông báo ở trên." }

if ($Domain) {
    Write-Step "Hoàn tất. Trong RemoteDesk, điền máy chủ trung gian là ${Domain}:$Port."
    Write-Step "Điều khiển từ iPhone: khi phần trên báo giao diện web đã chạy, mở https://$Domain bằng Safari, bấm nút Chia sẻ rồi chọn Thêm vào MH chính. Từ iOS 26: menu ••• cạnh thanh địa chỉ, Chia sẻ, Thêm vào Màn hình chính."
    Write-Step "Muốn gắn sẵn địa chỉ này vào RemoteDesk.exe: chạy build.bat ${Domain}:$Port trong thư mục mã nguồn."
    exit 0
}

$hostPart = ($Server -replace '^.*@', '')
if ($hostPart.Contains(':')) { $hostPart = "[" + $hostPart + "]" }
if ($hostPart -notmatch '[.:\[]') { $hostPart = "IP-VPS" }
Write-Step "Hoàn tất. Trong RemoteDesk, điền máy chủ trung gian là ${hostPart}:$Port (hoặc tên miền trỏ về VPS, ví dụ relay.ten-mien-cua-ban.com:$Port)."
Write-Step "Hoặc gắn sẵn địa chỉ này vào RemoteDesk.exe để máy nào chạy cũng tự dùng, không phải cài đặt: chạy build.bat ${hostPart}:$Port trong thư mục mã nguồn."
