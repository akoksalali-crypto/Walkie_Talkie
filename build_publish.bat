@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

set "DOTNET_EXE="
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET_EXE=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
if "%DOTNET_EXE%"=="" where dotnet >nul 2>&1 && set "DOTNET_EXE=dotnet"

if "%DOTNET_EXE%"=="" (
    echo [HATA] .NET 8 SDK bulunamadi.
    echo Beklenen konum: %LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe
    pause
    exit /b 1
)

echo Calisan IPTalker.exe varsa kapatiliyor...
taskkill /IM IPTalker.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul

echo.
echo IPTalker derleniyor ve tek dosya olarak yayinlaniyor...
echo SDK: "%DOTNET_EXE%"
echo.

"%DOTNET_EXE%" publish -c Release -r win-x64 -o ".\publish" --no-restore
if errorlevel 1 (
    echo.
    echo [HATA] Derleme veya yayinlama basarisiz oldu.
    pause
    exit /b 1
)

echo.
echo [BASARILI] Tek dosya cikti hazir:
echo "%~dp0publish\IPTalker.exe"
echo.
pause
