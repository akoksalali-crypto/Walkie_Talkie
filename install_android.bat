@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

set "ADB_EXE="
if exist "%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe" set "ADB_EXE=%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe"
if "%ADB_EXE%"=="" if defined ANDROID_HOME if exist "%ANDROID_HOME%\platform-tools\adb.exe" set "ADB_EXE=%ANDROID_HOME%\platform-tools\adb.exe"
if "%ADB_EXE%"=="" where adb >nul 2>&1 && set "ADB_EXE=adb"

if "%ADB_EXE%"=="" (
    echo [HATA] adb.exe bulunamadi.
    echo Beklenen konum: %LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe
    pause
    exit /b 1
)

set "APK_PATH=%~dp0android\app\build\outputs\apk\release\app-release.apk"
if not exist "%APK_PATH%" (
    set "APK_PATH=%~dp0android\app\build\outputs\apk\debug\app-debug.apk"
)

if not exist "%APK_PATH%" (
    echo [HATA] APK dosyasi bulunamadi.
    echo Once android klasorunde "gradlew.bat assembleRelease" calistirin.
    pause
    exit /b 1
)

echo Bagli Android cihazlar kontrol ediliyor...
"%ADB_EXE%" devices -l
echo.

"%ADB_EXE%" get-state >nul 2>&1
if errorlevel 1 (
    echo [HATA] Bagli ve yetkili bir Android cihaz bulunamadi.
    echo USB Hata Ayiklama ^(USB Debugging^) acik oldugundan emin olun.
    pause
    exit /b 1
)

echo Yuklenen APK: "%APK_PATH%"
echo.
"%ADB_EXE%" install -r -g "%APK_PATH%"
if errorlevel 1 (
    echo.
    echo [UYARI] Kurulum basarisiz oldu ^(eski debug/farkli imza cakismasi olabilir^).
    set /p "REINSTALL=Mevcut uygulamayi kaldirip yeniden yuklemek ister misiniz? [E/H]: "
    if /I "%REINSTALL%"=="E" (
        "%ADB_EXE%" uninstall com.iptalker.android >nul 2>&1
        "%ADB_EXE%" install -r -g "%APK_PATH%"
        if errorlevel 1 (
            echo [HATA] Yeniden yukleme basarisiz oldu.
            pause
            exit /b 1
        )
    ) else (
        pause
        exit /b 1
    )
)

echo.
echo Uygulama baslatiliyor...
"%ADB_EXE%" shell am start -n com.iptalker.android/.MainActivity >nul 2>&1

echo.
echo [BASARILI] IPTalker Android cihaza yuklendi ve baslatildi.
echo.
pause
