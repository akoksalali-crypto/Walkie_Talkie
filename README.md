# IPTalker

Windows için kurulum gerektirmeyen, sistem tepsisinde (System Tray) çalışan yerel ağ (LAN) Bas-Konuş (Push-to-Talk) telsiz, mesajlaşma ve dosya paylaşım uygulaması.

## Özellikler
- **Bas-Konuş (Push-to-Talk):** `NAudio` ile düşük gecikmeli (`16 kHz / 16-bit / Mono`, `40 ms`) ses akışı, çoklu konuşmacı karıştırma ve `WH_KEYBOARD_LL` global kısayol tuşu (varsayılan `F9`).
- **Otomatik Keşif & Çoklu/Grup İletim:** UDP `5000` üzerinden çoklu ağ kartı destekli cihaz keşfi, çoklu cihaz ve `groups.json` tabanlı grup seçimi, UDP `5001` unicast ses iletimi.
- **Çift Ağ Köprü / Hub Modu:** Eski router/NAT arkasındaki farklı alt ağların (`192.168.1.x` ↔ `192.168.3.x`) birbirini görmesi, sesleşmesi ve dosya paylaşması için dahili Hub/Relay modu.
- **Metin Mesajlaşması & Dosya Paylaşımı:** UDP `5001` üzerinden ACK/tekrar denemeli metin mesajları, TCP `5002` üzerinden doğrudan P2P veya Hub-relayed dosya aktarımı (`SHA-256` doğrulama, sürükle-bırak, kabul/ret kartları).
- **Offline Konuşmadan Metne (Whisper.net STT):** İnternet gerektirmeyen yerel GGML modellerle konuşma bitiminde otomatik metin oluşturma ve Mesajlar sekmesinde yalnızca dikte modu.
- **Güvenlik:** Opsiyonel Oda/Ekip Şifresi ile `AES-GCM` uçtan uca ses, metin ve dosya şifrelemesi.
- **Sistem Entegrasyonu:** Sağ alt tepsi açılır penceresi (Dark Mode), dinamik durum ikonları, odak çalmayan konuşmacı/mesaj bildirimi (Overlay HUD), tek UAC onayıyla güvenlik duvarı kuralı ekleme ve Windows başlangıç desteği.

## Derleme ve Paketleme
- **Tek dosya `.exe` üretmek için:** `build_publish.bat` (`publish\IPTalker.exe`)
- **Türkçe kurulum paketi (`Setup.exe`) üretmek için:** `build_installer.bat` (`dist\IPTalker_Setup_1.2.0.exe`, Inno Setup 6 gerektirir)
- **Uygulamayı başlatmak için:** `start.bat`

## Gereksinimler
- .NET 8.0 SDK (Windows x64)
- Kurulum paketi derlemek için Inno Setup 6 (opsiyonel)
