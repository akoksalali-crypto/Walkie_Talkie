@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

if exist "%~dp0publish\IPTalker.exe" (
    start "" "%~dp0publish\IPTalker.exe"
    exit /b 0
)

if exist "%~dp0bin\Release\net8.0-windows\win-x64\IPTalker.exe" (
    start "" "%~dp0bin\Release\net8.0-windows\win-x64\IPTalker.exe"
    exit /b 0
)

echo [BILGI] IPTalker.exe bulunamadi.
echo Lutfen once "build_publish.bat" dosyasini calistirin.
pause
exit /b 1
