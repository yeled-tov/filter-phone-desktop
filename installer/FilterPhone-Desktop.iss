; FilterPhone Desktop installer (Inno Setup 6).
; Installs the protection service (LocalSystem), the user UI and, when missing, Google Chrome; records the
; administrator's informed consent, and configures service auto-start and recovery. There is no VPN: an upgrade from a
; version that had one removes it.
; Producing the installer never requires secrets; joining the service (or an activation code) happens at first run.

#ifndef AppVersion
  #define AppVersion "0.0.0"      ; CI passes the version of Directory.Build.props
#endif
#ifndef SourceDir
  #define SourceDir "..\build\publish"
#endif

#define AppName "FilterPhone Desktop"
#define AppPublisher "FilterPhone"
#define ServiceName "FilterPhoneService"
#define ServiceExe "FilterPhone.Service.exe"
#define AppExe "FilterPhone.exe"
#define ProductKey "SOFTWARE\FilterPhone Desktop"
#define ConsentKey "SOFTWARE\FilterPhone Desktop\Consent"

[Setup]
AppId={{3F7B9C2E-7A41-4D6E-9B2C-FE11A0C7D501}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\FilterPhone Desktop
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\FilterPhone.App\Assets\filterphone.ico
OutputDir=output
OutputBaseFilename=FilterPhone-Desktop-Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0.19041
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
SetupLogging=yes
; A real signing certificate is applied in CI via SignTool after this EXE is built; see .github/workflows.

[Languages]
Name: "hebrew"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
; The self-contained service and UI (published with the .NET runtime).
Source: "{#SourceDir}\service\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\sbom.cdx.json"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; A library only the VPN versions used.
Type: files; Name: "{app}\BouncyCastle.Cryptography.dll"

[Icons]
Name: "{group}\FilterPhone למחשב"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\FilterPhone למחשב"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "יצירת קיצור דרך על שולחן העבודה"; GroupDescription: "קיצורי דרך:"

[Run]
; 1. FilterPhone allows only Google Chrome: when the PC has none, download it from Google and install it (the
;    service checks Google's signature first). Without internet right now the service tries again later.
Filename: "{app}\{#ServiceExe}"; Parameters: "--install-chrome"; \
  StatusMsg: "מוריד ומתקין את Google Chrome (כמה דקות)…"; Check: ChromeNeeded; Flags: runhidden waituntilterminated
; 2. Register and start the FilterPhone protection service.
Filename: "{sys}\sc.exe"; Parameters: "create {#ServiceName} binPath= ""{app}\{#ServiceExe}"" start= auto DisplayName= ""FilterPhone Protection Service"""; \
  StatusMsg: "מתקין את שירות ההגנה…"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description {#ServiceName} ""שירות ההגנה של FilterPhone: מחזיק את הסינון ב-Google Chrome (תוסף הסינון, חוסם הפרסומות וה-DNS המסנן) ואת חסימת הדפדפנים האחרים והחנות."""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure {#ServiceName} reset= 86400 actions= restart/5000/restart/15000/restart/60000"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failureflag {#ServiceName} 1"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start {#ServiceName}"; BeforeInstall: RemoveOldVpn; Flags: runhidden waituntilterminated
; 3. Offer to open the app; on a new PC, so the user can join the service (or enter an activation code).
Filename: "{app}\{#AppExe}"; Description: "{code:OpenText}"; Flags: postinstall nowait skipifsilent

[UninstallRun]
; Stop and remove our service, then restore everything it changed. Order matters: stop the service (so it stops
; re-applying anything), then make browsing possible UNCONDITIONALLY (--remove-network-lock: the hold on browsing, and
; the network lock of the old VPN versions) — never gated by the removal code, so even if --cleanup fails afterwards the
; PC is not left without internet. --cleanup then removes everything: Chrome's settings and extensions, the browser
; restriction, the optional Windows blocks, secrets and state.
Filename: "{sys}\sc.exe"; Parameters: "stop {#ServiceName}"; RunOnceId: "StopSvc"; Flags: runhidden waituntilterminated
Filename: "{app}\{#ServiceExe}"; Parameters: "--remove-network-lock"; RunOnceId: "RestoreNet"; Flags: runhidden waituntilterminated
Filename: "{app}\{#ServiceExe}"; Parameters: "--cleanup"; RunOnceId: "Cleanup"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; RunOnceId: "DelSvc"; Flags: runhidden waituntilterminated

[Code]
var
  ConsentPage: TInputOptionWizardPage;
  EditionOk: Boolean;
  EditionName: String;
  Upgrade: Boolean;

function GetWindowsEdition(): String;
var
  Edition: String;
begin
  RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'EditionID', Edition);
  Result := Edition;
end;

function IsHomeEdition(): Boolean;
var
  Edition: String;
begin
  Edition := GetWindowsEdition();
  Result := (Pos('Core', Edition) = 1) or (Edition = 'Starter') or (Edition = 'CloudEdition');
end;

function PreviousChoice(Name: String): Boolean;
var
  Value: Cardinal;
begin
  Result := (not RegQueryDWordValue(HKLM, '{#ConsentKey}', Name, Value)) or (Value <> 0);
end;

function OpenText(Param: String): String;
begin
  if Upgrade then
    Result := 'פתיחת FilterPhone (ההרשמה וההגדרות נשמרו)'
  else
    Result := 'פתיחת FilterPhone והצטרפות לשירות';
end;

procedure InitializeWizard();
begin
  EditionName := GetWindowsEdition();
  EditionOk := not IsHomeEdition();
  Upgrade := RegValueExists(HKLM, '{#ProductKey}', 'Version');

  ConsentPage := CreateInputOptionPage(wpLicense,
    'מה FilterPhone עושה במחשב', 'הסינון פועל בתוך Google Chrome, בלי VPN',
    'אחרי ההפעלה מותקנים ב-Chrome שני תוספים שאי אפשר להסיר או לכבות: סינון התמונות של FilterPhone, וחוסם ' +
    'הפרסומות AdBlocker Ultimate (אפשר לכבות אותו באתר מסוים מתוך התוסף). האתרים נבדקים בשרת ה-DNS של FilterPhone. ' +
    'עד שסינון התמונות מותקן, Chrome לא פותח אתרים. Chrome שהופעל בלי הסינון נסגר. גלישה בסתר ומצב אורח כבויים.' + #13#10 +
    'הכול מתבטל בהסרת התוכנה. אחרי שהמחשב מופעל, ההסרה דורשת קוד שמתקבל מ-FilterPhone.',
    False, False);
  ConsentPage.Add(
    'הגבלת הדפדפנים ל-Google Chrome בלבד. Microsoft Edge ודפדפנים אחרים ייחסמו; ב-Windows Home דפדפן אחר שנפתח ' +
    'נסגר מיד. אם Chrome לא מותקן, הוא יורד מ-Google ומותקן לבד. בלי האישור הזה אפשר לגלוש בדפדפן אחר בלי סינון.');
  ConsentPage.Add(
    'חסימת חנות Microsoft (Microsoft Store), כדי שלא יותקנו ממנה דפדפנים, משחקים ואפליקציות. ' +
    'החנות נחסמת מראש ב-Windows Pro ומעלה, ובכל מהדורה היא נסגרת מיד אם נפתחת.');
  // An upgrade (also the silent automatic one) keeps what was chosen before.
  ConsentPage.Values[0] := PreviousChoice('ChromeOnly');
  ConsentPage.Values[1] := PreviousChoice('BlockStore');
end;

// ---------------------------------------------------------------- הסרה
// On an activated PC, removing FilterPhone needs a removal code that FilterPhone issues in its dashboard for
// this PC. The code is checked by the protection service; FilterPhone.Service.exe --cleanup refuses as well
// without it. Silent uninstall: unins000.exe /SILENT /REMOVALCODE=XXXXX-XXXXX

function RemovalStatus(): Integer;
var
  ResultCode: Integer;
begin
  // 0 = may proceed, 10 = a removal code is needed. If the service program cannot run, nothing protects the PC.
  if Exec(ExpandConstant('{app}\{#ServiceExe}'), '--removal-status', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode
  else
    Result := 0;
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
  Code: String;
begin
  Result := True;
  if RemovalStatus() <> 10 then
    exit;
  Code := ExpandConstant('{param:REMOVALCODE|}');
  if Code <> '' then
    Exec(ExpandConstant('{app}\{#ServiceExe}'), '--authorize-removal "' + Code + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else if not UninstallSilent() then
    Exec(ExpandConstant('{app}\{#AppExe}'), '--authorize-removal', '', SW_SHOW, ewWaitUntilTerminated, ResultCode);
  Result := RemovalStatus() <> 10;
  if (not Result) and (not UninstallSilent()) then
    MsgBox('FilterPhone לא הוסר: נדרש קוד הסרה מ-FilterPhone. ההגנה במחשב ממשיכה לפעול.', mbInformation, MB_OK);
end;

// Chrome installed for all users, as the service looks for it (ChromeOnlyEnforcer.FindChrome).
function ChromeInstalled(): Boolean;
var
  Path: String;
begin
  Result := RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe', '', Path)
    and FileExists(RemoveQuotes(Path));
  if not Result then
    Result := FileExists(ExpandConstant('{commonpf64}\Google\Chrome\Application\chrome.exe'))
      or FileExists(ExpandConstant('{commonpf32}\Google\Chrome\Application\chrome.exe'));
end;

function ChromeNeeded(): Boolean;
begin
  Result := ConsentPage.Values[0] and not ChromeInstalled();
end;

procedure WriteConsent();
begin
  // Recorded on every edition: on Windows Home the service cannot block browsers in advance (no AppLocker),
  // so it closes them the moment they open and reports that as a limitation.
  RegWriteDWordValue(HKLM, '{#ConsentKey}', 'ChromeOnly', Integer(ConsentPage.Values[0]));
  RegWriteDWordValue(HKLM, '{#ConsentKey}', 'BlockStore', Integer(ConsentPage.Values[1]));
  RegWriteStringValue(HKLM, '{#ProductKey}', 'Version', '{#AppVersion}');
  RegWriteStringValue(HKLM, '{#ProductKey}', 'InstallDir', ExpandConstant('{app}'));
end;

// ---------------------------------------------------------------- גרסאות קודמות (VPN)
// Versions up to 0.9 brought the WireGuard program and a network lock that blocks everything outside the VPN. Only they
// recorded a consent called NetworkLock, so without it nothing here runs and a WireGuard of the user's own is safe.

function HadVpn(): Boolean;
begin
  Result := RegValueExists(HKLM, '{#ConsentKey}', 'NetworkLock');
end;

// The user added a tunnel of their own to WireGuard (ours was never stored there).
function WireGuardHasOtherTunnels(): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\WireGuard\Data\Configurations\*.conf*'), FindRec);
  if Result then
    FindClose(FindRec);
end;

// Removes the WireGuard program if it came with us. False = it is still there and should be tried again.
function RemoveWireGuard(): Boolean;
var
  Root, Name, Publisher: String;
  Keys: TArrayOfString;
  Ours: Cardinal;
  I, ResultCode: Integer;
begin
  Result := True;
  if RegQueryDWordValue(HKLM, '{#ProductKey}', 'InstalledWireGuard', Ours) and (Ours = 0) then
    exit;
  if WireGuardHasOtherTunnels() then
    exit;
  Root := 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';
  if not RegGetSubkeyNames(HKLM, Root, Keys) then
    exit;
  for I := 0 to GetArrayLength(Keys) - 1 do
    if (Pos('{', Keys[I]) = 1)
      and RegQueryStringValue(HKLM, Root + '\' + Keys[I], 'DisplayName', Name) and (Name = 'WireGuard')
      and RegQueryStringValue(HKLM, Root + '\' + Keys[I], 'Publisher', Publisher) and (Pos('WireGuard', Publisher) = 1) then
      Exec(ExpandConstant('{sys}\msiexec.exe'), '/x ' + Keys[I] + ' /qn /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := not FileExists(ExpandConstant('{commonpf64}\WireGuard\wireguard.exe'));
end;

// Runs before our service starts. The network lock goes first: without it the PC is online whatever happens next. If it
// cannot be removed now, the VPN stays and the service, which also removes both, tries again.
procedure RemoveOldVpn();
var
  ResultCode: Integer;
begin
  if not HadVpn() then
    exit;
  if not Exec(ExpandConstant('{app}\{#ServiceExe}'), '--remove-network-lock', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
    or (ResultCode <> 0) then
  begin
    Log('The old network lock could not be removed: ' + IntToStr(ResultCode));
    exit;
  end;
  if not RemoveWireGuard() then
  begin
    Log('WireGuard could not be removed now');
    exit;
  end;
  RegDeleteValue(HKLM, '{#ProductKey}', 'InstalledWireGuard');
  RegDeleteValue(HKLM, '{#ConsentKey}', 'CertificateTrust');
  RegDeleteValue(HKLM, '{#ConsentKey}', 'NetworkLock');
end;

// Upgrade in place: the running service must be gone before its files are replaced (fresh install: a no-op). The [Run]
// section starts it again, so an upgrade needs no reboot.
procedure StopTheService();
var
  I, ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  for I := 1 to 60 do
  begin
    Sleep(500);
    if not Exec(ExpandConstant('{cmd}'), '/C sc query {#ServiceName} | findstr "RUNNING STOP_PENDING" >nul', '',
                SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      exit;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Session: Integer;
begin
  if CurStep = ssInstall then
  begin
    StopTheService();
    WriteConsent();
    // "Update now" in the program: it closed itself, and the service opens it again in this Windows session.
    Session := StrToIntDef(ExpandConstant('{param:REOPEN|0}'), 0);
    if Session > 0 then
      RegWriteDWordValue(HKLM, '{#ProductKey}', 'ReopenApp', Session);
    if (not EditionOk) and (not WizardSilent()) then      // the silent automatic upgrade must never wait for a click
      MsgBox('זוהתה מהדורת Windows Home. הסינון ב-Google Chrome (תמונות, אתרים ופרסומות) יפעל במלואו. ' +
             'במהדורה זו דפדפנים אחרים וחנות Microsoft לא נחסמים מראש, אלא נסגרים מיד כשהם נפתחים. ' +
             'התוכנה תציג זאת כמגבלה.',
             mbInformation, MB_OK);
  end;
end;

function ChromeIsOpen(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'), '/C tasklist /NH /FI "IMAGENAME eq chrome.exe" | find /I "chrome.exe" >nul', '',
                 SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // The service is gone by now ([UninstallRun]). Nothing of ours stays on the PC: our data folder (logs, downloaded
    // updates), our registry key, and a WireGuard of the VPN versions that an upgrade could not remove.
    if HadVpn() then
      RemoveWireGuard();
    DelTree(ExpandConstant('{commonappdata}\FilterPhone'), True, True, True);
    RegDeleteKeyIncludingSubkeys(HKLM, '{#ProductKey}');
    // An open Chrome keeps the settings it read when it started.
    if (not UninstallSilent()) and ChromeIsOpen() then
      MsgBox('הכול הוסר. כרום פתוח עכשיו, ועד שהוא נפתח מחדש הוא עדיין מציג את ההגדרות והתוספים של FilterPhone. ' +
             'סגרו את כל החלונות של כרום ופתחו אותו שוב.', mbInformation, MB_OK);
  end;
end;
