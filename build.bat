@echo off
setlocal
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
  echo [RemoteDesk] Khong tim thay .NET SDK. Tai ve tai https://dotnet.microsoft.com/download
  exit /b 1
)

set "RELAY=%~1"
if defined RELAY goto withrelay
echo [RemoteDesk] Dang build RemoteDesk.exe ...
dotnet build RemoteDesk.csproj -c Release -nologo -v q -o dist -p:DefaultRelay=
goto built

:withrelay
echo [RemoteDesk] Dang build RemoteDesk.exe, gan san may chu trung gian %RELAY% ...
dotnet build RemoteDesk.csproj -c Release -nologo -v q -o dist "-p:DefaultRelay=%RELAY%"

:built
if errorlevel 1 (
  echo [RemoteDesk] Build that bai. Neu RemoteDesk dang chay tu thu muc dist thi thoat no roi build lai.
  exit /b 1
)

if not exist relay-go\dist\relay-linux-amd64 goto done
if not exist dist\relay mkdir dist\relay
copy /y relay-go\dist\relay-* dist\relay\ >nul
if errorlevel 1 goto relayfail
if not exist relay-go\web\index.html goto relaydone
if exist dist\relay\web rmdir /s /q dist\relay\web
xcopy /e /i /y /q relay-go\web dist\relay\web >nul
if errorlevel 1 goto relayfail

:relaydone
echo [RemoteDesk] Da chep may chu trung gian va giao dien web vao dist\relay.
goto done

:relayfail
echo [RemoteDesk] Khong chep duoc may chu trung gian vao dist\relay. Neu no dang chay tu thu muc do thi dung no roi build lai.
exit /b 1

:done
echo [RemoteDesk] Xong: dist\RemoteDesk.exe
if defined RELAY echo [RemoteDesk] May chu trung gian gan san trong exe: %RELAY%
endlocal
exit /b 0
