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

set "CUR_VER="
for /f "tokens=3 delims= " %%A in ('findstr /B /C:"#define MyAppVersion " ".\installer\IPTalker.iss"') do set "CUR_VER=%%~A"
if "%CUR_VER%"=="" set "CUR_VER=1.2.0"

for /f "tokens=1,2,3 delims=." %%A in ("%CUR_VER%") do (
    set "V_MAJ=%%A"
    set "V_MIN=%%B"
    set /a "V_PAT=%%C+1"
)
set "NEXT_VER=%V_MAJ%.%V_MIN%.%V_PAT%"

echo.
echo Mevcut surum: %CUR_VER%
set "VER_INPUT="
set /p "VER_INPUT=Surum artirilsin mi? [Enter=%CUR_VER% | E/%NEXT_VER% | ozel surum orn. 1.3.0]: "

set "NEW_VER=%CUR_VER%"
if /I "%VER_INPUT%"=="E" set "NEW_VER=%NEXT_VER%"
if /I "%VER_INPUT%"=="Y" set "NEW_VER=%NEXT_VER%"
if "%VER_INPUT%"=="+" set "NEW_VER=%NEXT_VER%"
if not "%VER_INPUT%"=="" if /I not "%VER_INPUT%"=="E" if /I not "%VER_INPUT%"=="Y" if not "%VER_INPUT%"=="+" set "NEW_VER=%VER_INPUT%"

if not "%NEW_VER%"=="%CUR_VER%" (
    echo Surum guncelleniyor: %CUR_VER% -^> %NEW_VER%
    powershell -NoProfile -ExecutionPolicy Bypass -Command "(Get-Content -LiteralPath '.\installer\IPTalker.iss' -Raw) -replace '#define MyAppVersion \"[^\"]+\"', '#define MyAppVersion \"%NEW_VER%\"' | Set-Content -LiteralPath '.\installer\IPTalker.iss' -Encoding UTF8 -NoNewline"
    if errorlevel 1 (
        echo [HATA] IPTalker.iss surumu guncellenemedi.
        pause
        exit /b 1
    )
)

echo.
echo Calisan IPTalker.exe varsa kapatiliyor...
taskkill /IM IPTalker.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul

echo.
echo [1/2] IPTalker derleniyor ve tek dosya olarak yayinlaniyor ^(v%NEW_VER%^)...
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
echo "%~dp0dist\IPTalker_Setup_%NEW_VER%.exe"
echo.
pause
