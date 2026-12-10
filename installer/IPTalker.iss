#define MyAppName "IPTalker"
#define MyAppVersion "1.2.0"
#define MyAppPublisher "IPTalker"
#define MyAppExeName "IPTalker.exe"

[Setup]
AppId={{7B6E8C2F-9F1A-4D8E-9C35-2F7E41A9D102}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=IPTalker_Setup_{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\IPTalker_SingleInstance_Mutex
CloseApplications=force
SetupIconFile=..\Assets\iptalker.ico
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; GroupDescription: "Ek görevler:"
Name: "startup"; Description: "Windows başlangıcında otomatik çalıştır"; GroupDescription: "Ek görevler:"; Flags: unchecked
Name: "firewall"; Description: "Windows Güvenlik Duvarı kurallarını ekle (UDP 5000/5001 & TCP 5002)"; GroupDescription: "Ek görevler:"

[Files]
Source: "..\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\bin\Release\net8.0-windows\win-x64\runtimes\win-x64\*.dll"; DestDir: "{app}\runtimes\win-x64"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName} Kaldır"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Discovery In (UDP 5000)"""; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""IPTalker Discovery In (UDP 5000)"" dir=in action=allow protocol=UDP localport=5000"; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Discovery Out (UDP 5000)"""; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""IPTalker Discovery Out (UDP 5000)"" dir=out action=allow protocol=UDP localport=5000"; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Audio In (UDP 5001)"""; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""IPTalker Audio In (UDP 5001)"" dir=in action=allow protocol=UDP localport=5001"; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Audio Out (UDP 5001)"""; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""IPTalker Audio Out (UDP 5001)"" dir=out action=allow protocol=UDP localport=5001"; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker File In (TCP 5002)"""; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""IPTalker File In (TCP 5002)"" dir=in action=allow protocol=TCP localport=5002"; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker File Out (TCP 5002)"""; Flags: runhidden; Tasks: firewall
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""IPTalker File Out (TCP 5002)"" dir=out action=allow protocol=TCP localport=5002"; Flags: runhidden; Tasks: firewall
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName}'ı şimdi başlat"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/IM {#MyAppExeName} /F"; Flags: runhidden; RunOnceId: "KillIPTalker"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Discovery In (UDP 5000)"""; Flags: runhidden; RunOnceId: "DelFw5000In"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Discovery Out (UDP 5000)"""; Flags: runhidden; RunOnceId: "DelFw5000Out"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Audio In (UDP 5001)"""; Flags: runhidden; RunOnceId: "DelFw5001In"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker Audio Out (UDP 5001)"""; Flags: runhidden; RunOnceId: "DelFw5001Out"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker File In (TCP 5002)"""; Flags: runhidden; RunOnceId: "DelFw5002In"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""IPTalker File Out (TCP 5002)"""; Flags: runhidden; RunOnceId: "DelFw5002Out"
