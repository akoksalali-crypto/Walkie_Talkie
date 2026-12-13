# IPTalker

Windows, iOS ve Android için yerel ağ (LAN) ve çapraz alt ağ (Hub/Relay) destekli Bas-Konuş (Push-to-Talk) telsiz, mesajlaşma ve dosya paylaşım uygulaması.

## Proje Yapısı
- **IPTalker (`net8.0-windows`):** Sistem tepsisi uygulaması, global `F9` bas-konuş, `NAudio` ses motoru ve `Whisper.net` offline konuşmadan metne (STT).
- **IPTalker.Core (`net8.0`):** Platformdan bağımsız ağ keşfi (`UDP 5000`), ses/kontrol taşıması (`UDP 5001`), dosya aktarımı (`TCP 5002`), `AES-GCM` şifreleme ve mesajlaşma katmanı.
- **IPTalker.Mobile (`.NET 8 MAUI`):** Koyu tema iOS (`AVAudioEngine`) ve Android (`AudioRecord`/`AudioTrack`) mobil istemcisi.

## Masaüstü Derleme ve Paketleme (Windows)
- **Tek dosya `.exe`:** `build_publish.bat` (`publish\IPTalker.exe`)
- **Türkçe kurulum (`Setup.exe`):** `build_installer.bat` (`dist\IPTalker_Setup_1.2.0.exe`, Inno Setup 6 gerektirir)
- **Başlatma:** `start.bat`

## Mobil Derleme (GitHub Actions — Mac Gerektirmez)
1. GitHub deposundaki **Actions → Build Mobile (iOS & Android)** iş akışı her mobil değişiklikte (veya manuel **Run workflow** ile) otomatik çalışır:
   - **`IPTalker-iOS-unsigned-ipa`:** `macos-14` üzerinde derlenen imzasız `.ipa`.
   - **`IPTalker-Android-apk`:** `ubuntu-latest` üzerinde derlenen `.apk`.
2. **Ücretsiz Apple ID ile iPhone'a Yükleme:**
   - GitHub Actions çıktısından `IPTalker-iOS-unsigned.ipa` dosyasını indir.
   - Windows PC'nde **Sideloadly** ile ücretsiz Apple ID kullanarak iPhone'a yükle.
   - Uygulama içindeki **Ayarlar → Köprü (Hub) IP Adresi** alanına Windows Hub bilgisayarının IP adresini yazarak tüm LAN ve router alt ağlarıyla haberleş.
