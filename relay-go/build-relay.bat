@echo off
setlocal
cd /d "%~dp0"

where go >nul 2>nul
if errorlevel 1 (
  echo [RemoteDesk] Khong tim thay Go. Tai ve tai https://go.dev/dl/
  exit /b 1
)

set CGO_ENABLED=0
if not defined GOTOOLCHAIN set GOTOOLCHAIN=go1.27.5
echo [RemoteDesk] Dung Go %GOTOOLCHAIN%. Lan dau co the phai tai ve, can Internet.
call :one linux amd64 relay-linux-amd64 || exit /b 1
call :one linux arm64 relay-linux-arm64 || exit /b 1
call :one windows amd64 relay-windows-amd64.exe || exit /b 1
echo [RemoteDesk] Xong: cac file trong relay-go\dist. Chay build.bat de chep sang dist\relay.
endlocal
exit /b 0

:one
set GOOS=%1
set GOARCH=%2
echo [RemoteDesk] Dang build %3 ...
go build -trimpath -ldflags "-s -w" -o dist\%3 .
if errorlevel 1 (
  echo [RemoteDesk] Build %3 that bai.
  exit /b 1
)
exit /b 0
