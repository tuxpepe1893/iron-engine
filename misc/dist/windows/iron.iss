#define MyAppName "Iron Engine"
#define MyAppVersion "0.2.0"
#define MyAppPublisher "Iron Engine contributors"
#define MyAppURL "https://github.com/tuxpepe1893/iron-engine"
#define MyAppExeName "iron-engine.exe"

[Setup]
AppId={{8520A419-20D7-480E-BEAE-4860FC2B7B0B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
; Don't add "version {version}" to the installed app name in the Add/Remove Programs
; dialog as it's redundant with the Version field in that same dialog.
AppVerName={#MyAppName}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppComments=Iron Engine editor
ChangesEnvironment=yes
DefaultDirName={localappdata}\Iron Engine
DefaultGroupName=Iron Engine
AllowNoIcons=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
#ifdef App32Bit
  OutputBaseFilename=iron-engine-setup-x86
#else
  OutputBaseFilename=iron-engine-setup-x86_64
  ArchitecturesAllowed=x64
  ArchitecturesInstallIn64BitMode=x64
#endif
Compression=lzma
SolidCompression=yes
PrivilegesRequired=lowest

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "modifypath"; Description: "Add Iron Engine to PATH environment variable"

[Files]
Source: "{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\..\LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\..\..\COPYRIGHT.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\..\..\AUTHORS.md"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\..\..\REDOT_AUTHORS.md"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\..\..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\..\..\thirdparty\LICENSE*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs
Source: "..\..\..\thirdparty\LICENCE*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs
Source: "..\..\..\thirdparty\COPYING*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs
Source: "..\..\..\thirdparty\COPYRIGHT*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs skipifsourcedoesntexist
Source: "..\..\..\thirdparty\NOTICE*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs skipifsourcedoesntexist
Source: "..\..\..\thirdparty\AUTHORS*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs
Source: "..\..\..\thirdparty\PATENTS*"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion recursesubdirs skipifsourcedoesntexist
Source: "..\..\..\thirdparty\README.md"; DestDir: "{app}\licenses\thirdparty"; Flags: ignoreversion
Source: "..\..\..\misc\iron\dependencies.json"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\..\..\thirdparty\libjpeg-turbo\README.ijg"; DestDir: "{app}\licenses\thirdparty\libjpeg-turbo"; Flags: ignoreversion
Source: "..\..\..\bin\GodotSharp\Tools\licenses\*"; DestDir: "{app}\licenses\dotnet"; Flags: ignoreversion recursesubdirs skipifsourcedoesntexist
Source: "modpath.pas"; DestDir: "{app}\licenses\modpath"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{commondesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
const
    ModPathName = 'modifypath';
    ModPathType = 'user';

function ModPathDir(): TArrayOfString;
begin
    setArrayLength(Result, 1);
    Result[0] := ExpandConstant('{app}');
end;

#include "modpath.pas"
