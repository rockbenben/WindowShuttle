#ifndef AppVersion
  #error AppVersion must come from the release tag
#endif

[Setup]
#include "setup-x64.isi"
AppId={{32EE3AEE-32A0-43E4-9D9D-7FD74122C75D}
AppName=WindowShuttle
AppVersion={#AppVersion}
AppPublisher=rockbenben
AppPublisherURL=https://github.com/rockbenben/WindowShuttle
AppUpdatesURL=https://github.com/rockbenben/WindowShuttle/releases/latest
SourceDir=..\..
DefaultDirName={localappdata}\Programs\WindowShuttle
PrivilegesRequired=lowest
MinVersion=10.0
ShowLanguageDialog=no
SetupIconFile=assets\branding\windowshuttle.ico
UninstallDisplayName=WindowShuttle
UninstallDisplayIcon={app}\WindowShuttle.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "src\WindowShuttle.App\bin\Release\publish-x64\WindowShuttle.exe"; DestDir: "{app}"; Flags: ignoreversion

Source: "tools\installer\installed.mode"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\WindowShuttle"; Filename: "{app}\WindowShuttle.exe"

[Code]
#define CleanupExe "WindowShuttle.exe"
#define CleanupArgs "--prepare-uninstall"
#include "per-user-uninstall.isi"
