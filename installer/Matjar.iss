; PKG-03b: the setup program of Matjar. Built by build.ps1 (which passes Version, Files and, for a test copy, Test).
; The AppId below must never change: it is how an upgrade finds the installed Matjar.
; Owner's decisions (2026-12-24): one shared shop for every Windows user of the computer; removing Matjar keeps the data and says where it is.

#ifdef Test
  #define Product Test
  #define DataName Test
  #define Id Test
#else
  #define Product "Matjar"
  #define DataName "Matjar"
  #define Id "{{E3142A36-049D-4565-A9D8-D8E6765F63ED}"
#endif

[Setup]
AppId={#Id}
AppName={#Product}
AppVersion={#Version}
AppVerName={#Product} {#Version}
AppPublisher=Matjar
VersionInfoVersion={#Version}
VersionInfoDescription={#Product} setup
DefaultDirName={autopf}\{#Product}
; Always in Program Files: only an administrator can change what every Windows user of the shop starts.
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
#ifdef Test
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
ShowLanguageDialog=yes
UsePreviousLanguage=yes
; Matjar is never closed for the shop: a sale could be open. Setup asks to close it (IsOpen below).
CloseApplications=no
RestartApplications=no
SetupIconFile=..\branding\matjar.ico
UninstallDisplayIcon={app}\Matjar.exe
UninstallDisplayName={#Product}
OutputBaseFilename={#Product}-setup-{#Version}
Compression=lzma2/max
; .NET is in the application and in the launcher: a window this large finds it twice and packs it once.
LZMADictionarySize=262144
SolidCompression=yes
WizardStyle=modern
WizardImageFile=setup-side.png
WizardSmallImageFile=..\branding\matjar-icon-256.png

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[Messages]
en.ConfirmUninstall=Remove Matjar from this computer?%n%nYour shop's data (products, sales, customers and backups) is kept.
ar.ConfirmUninstall=هل تريد إزالة متجر من هذا الجهاز؟%n%nستبقى بيانات متجرك (المنتجات والمبيعات والعملاء والنسخ الاحتياطية) محفوظة.

[CustomMessages]
en.ShortcutName=Matjar
ar.ShortcutName=متجر
en.IsOpen=Matjar is open on this computer.%n%nClose it first, for every Windows user who has it open, then try again.
ar.IsOpen=متجر مفتوح على هذا الجهاز.%n%nأغلقه أولًا لدى كل مستخدمي ويندوز الذين فتحوه، ثم حاول مرة أخرى.
en.NewerInstalled=A newer version of Matjar (%1) is already installed. This one is %2.%n%nNothing was changed.
ar.NewerInstalled=توجد نسخة أحدث من متجر (%1) مثبّتة بالفعل. هذه النسخة هي %2.%n%nلم يتغيّر أي شيء.
en.DataKept=Matjar was removed. Your shop's data was kept in:%n%n%1%n%nInstall Matjar again on this computer and your shop is there again.
ar.DataKept=أُزيل متجر. بقيت بيانات متجرك محفوظة في:%n%n%1%n%nثبّت متجر مرة أخرى على هذا الجهاز لتجد متجرك كما كان.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"

[Dirs]
; The shop's folder: every Windows user of the computer may change it. Never removed.
Name: "{commonappdata}\{#DataName}"; Permissions: users-modify; Flags: uninsneveruninstall

[InstallDelete]
; An upgrade leaves no file of the version before it.
Type: filesandordirs; Name: "{app}\app"

[Files]
Source: "{#Files}\launcher\GenericPOS.exe"; DestDir: "{app}"; DestName: "Matjar.exe"; Flags: ignoreversion
Source: "{#Files}\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
#ifdef Test
Name: "{autoprograms}\{#Product}"; Filename: "{app}\Matjar.exe"
Name: "{autodesktop}\{#Product}"; Filename: "{app}\Matjar.exe"; Tasks: desktopicon
#else
Name: "{autoprograms}\{cm:ShortcutName}"; Filename: "{app}\Matjar.exe"
Name: "{autodesktop}\{cm:ShortcutName}"; Filename: "{app}\Matjar.exe"; Tasks: desktopicon
#endif

[Run]
Filename: "{app}\Matjar.exe"; Description: "{cm:LaunchProgram,{cm:ShortcutName}}"; Flags: nowait postinstall skipifsilent

[Code]
function DataFolder: String;
begin
  Result := ExpandConstant('{commonappdata}\{#DataName}');
end;

{ The open copy keeps this file locked for writing, whichever Windows user started it (PKG-03a). }
function IsOpen: Boolean;
var
  LockFile: String;
  Stream: TFileStream;
begin
  Result := False;
  LockFile := DataFolder + '\matjar.open';
  if not FileExists(LockFile) then Exit;
  try
    Stream := TFileStream.Create(LockFile, fmOpenReadWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := True;
  end;
end;

function InstalledVersion: String;
var
  Key: String;
begin
  Result := '';
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#emit SetupSetting("AppId")}') + '_is1';
  if not RegQueryStringValue(HKA, Key, 'DisplayVersion', Result) then Result := '';
end;

function InitializeSetup: Boolean;
var
  Installed: String;
  InstalledNumber, ThisNumber: Int64;
begin
  Result := True;
  Installed := InstalledVersion;
  if StrToVersion(Installed, InstalledNumber) and StrToVersion('{#Version}', ThisNumber) and (ComparePackedVersion(InstalledNumber, ThisNumber) > 0) then
  begin
    SuppressibleMsgBox(FmtMessage(CustomMessage('NewerInstalled'), [Installed, '{#Version}']), mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if IsOpen then Result := CustomMessage('IsOpen');
end;

{ A new shop starts in the language chosen here; the language of a shop that exists is never changed. }
procedure SetFirstLanguage;
var
  Settings: String;
begin
  Settings := DataFolder + '\local-settings.json';
  if FileExists(Settings) or FileExists(DataFolder + '\genericpos.db') then Exit;
  if not SaveStringToFile(Settings, '{ "Ui": { "Culture": "' + ActiveLanguage + '" } }', False) then
    Log('The language of the shop could not be written.');
end;

{ What only an administrator may do for the application (the till's Saudi signing key). A failure does not stop the installation: the part
  concerned says so when it is needed. }
procedure PrepareComputer;
var
  ExitCode: Integer;
begin
  if not Exec(ExpandConstant('{app}\app\Client.Desktop.exe'), '--prepare-computer', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    Log('The computer was not prepared: ' + SysErrorMessage(ExitCode))
  else
    Log('Prepare the computer: exit code ' + IntToStr(ExitCode));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    SetFirstLanguage;
    PrepareComputer;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  while IsOpen do
    if SuppressibleMsgBox(CustomMessage('IsOpen'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
end;

function IsLink(Folder: String): Boolean;
var
  Found: TFindRec;
begin
  Result := True;   { when in doubt nothing is deleted }
  if FindFirst(Folder, Found) then
  begin
    Result := (Found.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0;
    FindClose(Found);
  end;
end;

{ The copies each Windows user ran updates from. A user could have put a link there: links are left alone, an administrator deletes here. }
procedure RemoveCopies(LocalData: String);
var
  Folder: String;
begin
  Folder := LocalData + '\{#DataName}';
  if DirExists(Folder + '\Runs') and not IsLink(Folder) and not IsLink(Folder + '\Runs') then
  begin
    DelTree(Folder + '\Runs', True, True, True);
    RemoveDir(Folder);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Profiles: TArrayOfString;
  Key, Profile: String;
  I: Integer;
begin
  if CurUninstallStep <> usPostUninstall then Exit;

  RemoveCopies(ExpandConstant('{localappdata}'));
  Key := 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList';
  if IsAdmin and RegGetSubkeyNames(HKLM, Key, Profiles) then
    for I := 0 to GetArrayLength(Profiles) - 1 do
      if RegQueryStringValue(HKLM, Key + '\' + Profiles[I], 'ProfileImagePath', Profile) then
        RemoveCopies(Profile + '\AppData\Local');

  if DirExists(DataFolder) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('DataKept'), [DataFolder]), mbInformation, MB_OK, IDOK);
end;
