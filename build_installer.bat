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

set "ISCC_EXE="
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC_EXE=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if "%ISCC_EXE%"=="" if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC_EXE=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if "%ISCC_EXE%"=="" if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC_EXE=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if "%ISCC_EXE%"=="" where iscc >nul 2>&1 && set "ISCC_EXE=iscc"

if "%ISCC_EXE%"=="" (
    echo [HATA] Inno Setup 6 ^(ISCC.exe^) bulunamadi.
    pause
    exit /b 1
)

echo Calisan IPTalker.exe varsa kapatiliyor...
taskkill /IM IPTalker.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul

echo.
echo [1/2] IPTalker derleniyor ve tek dosya olarak yayinlaniyor...
"%DOTNET_EXE%" publish -c Release -r win-x64 -o ".\publish" --no-restore
if errorlevel 1 (
    echo.
    echo [HATA] Derleme veya yayinlama basarisiz oldu.
    pause
    exit /b 1
)

echo.
echo [2/2] Kurulum paketi ^(Setup.exe^) olusturuluyor...
"%ISCC_EXE%" ".\installer\IPTalker.iss"
if errorlevel 1 (
    echo.
    echo [HATA] Kurulum paketi derlenemedi.
    pause
    exit /b 1
)

echo.
echo [BASARILI] Kurulum dosyasi hazir:
echo "%~dp0dist\IPTalker_Setup_1.2.0.exe"
echo.
pause
