@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

if not exist "%~dp0android\gradlew.bat" (
    echo [HATA] android\gradlew.bat bulunamadi.
    pause
    exit /b 1
)

if not exist "%~dp0android\keystore\iptalker-release.jks" (
    echo [HATA] Release keystore bulunamadi:
    echo "%~dp0android\keystore\iptalker-release.jks"
    pause
    exit /b 1
)

set "CUR_VER="
for /f "tokens=3 delims= " %%A in ('findstr /C:"versionName = " ".\android\app\build.gradle.kts"') do set "CUR_VER=%%~A"
if "%CUR_VER%"=="" set "CUR_VER=1.2.0"

for /f "tokens=1,2,3 delims=." %%A in ("%CUR_VER%") do (
    set "V_MAJ=%%A"
    set "V_MIN=%%B"
    set /a "V_PAT=%%C+1"
)
set "NEXT_VER=%V_MAJ%.%V_MIN%.%V_PAT%"

echo.
echo Mevcut Android surumu: %CUR_VER%
set "VER_INPUT="
set /p "VER_INPUT=Surum artirilsin mi? [Enter=%CUR_VER% | E/%NEXT_VER% | ozel surum orn. 1.3.0]: "

set "NEW_VER=%CUR_VER%"
if /I "%VER_INPUT%"=="E" set "NEW_VER=%NEXT_VER%"
if /I "%VER_INPUT%"=="Y" set "NEW_VER=%NEXT_VER%"
if "%VER_INPUT%"=="+" set "NEW_VER=%NEXT_VER%"
if not "%VER_INPUT%"=="" if /I not "%VER_INPUT%"=="E" if /I not "%VER_INPUT%"=="Y" if not "%VER_INPUT%"=="+" set "NEW_VER=%VER_INPUT%"

if not "%NEW_VER%"=="%CUR_VER%" (
    echo Surum guncelleniyor: %CUR_VER% -^> %NEW_VER%
    powershell -NoProfile -ExecutionPolicy Bypass -Command ^
        "$p = '.\android\app\build.gradle.kts'; $c = Get-Content -LiteralPath $p -Raw; " ^
        "$c = [regex]::Replace($c, 'versionCode\s*=\s*(\d+)', { param($m) 'versionCode = ' + ([int]$m.Groups[1].Value + 1) }); " ^
        "$c = $c -replace 'versionName\s*=\s*\"[^\"]+\"', 'versionName = \"%NEW_VER%\"'; " ^
        "Set-Content -LiteralPath $p -Value $c -Encoding UTF8 -NoNewline"
    if errorlevel 1 (
        echo [HATA] build.gradle.kts surumu guncellenemedi.
        pause
        exit /b 1
    )
)

echo.
echo [1/2] Android Release APK derleniyor ^(v%NEW_VER%^)...
pushd "%~dp0android"
call gradlew.bat assembleRelease --console=plain
set "BUILD_ERR=%ERRORLEVEL%"
popd

if not "%BUILD_ERR%"=="0" (
    echo.
    echo [HATA] Release APK derlemesi basarisiz oldu.
    pause
    exit /b 1
)

set "SRC_APK=%~dp0android\app\build\outputs\apk\release\app-release.apk"
if not exist "%~dp0dist" mkdir "%~dp0dist"
set "DIST_APK=%~dp0dist\IPTalker_Android_%NEW_VER%.apk"
copy /Y "%SRC_APK%" "%DIST_APK%" >nul

echo.
echo [BASARILI] Release APK hazir:
echo   1^) "%SRC_APK%"
echo   2^) "%DIST_APK%"
echo.

if exist "%~dp0install_android.bat" (
    set "DO_INSTALL="
    set /p "DO_INSTALL=Bagli Android cihaza simdi yuklensin mi? [E/H]: "
    if /I "%DO_INSTALL%"=="E" (
        call "%~dp0install_android.bat"
        exit /b %ERRORLEVEL%
    )
)

pause
