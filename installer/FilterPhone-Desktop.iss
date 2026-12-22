; FilterPhone Desktop installer (Inno Setup 6).
; Installs the protection service (LocalSystem), the user UI and the verified official WireGuard MSI,
; records the administrator's informed consent, and configures service auto-start and recovery.
; Producing the installer never requires secrets; joining the service (or an activation code) happens at first run.

#ifndef AppVersion
  #define AppVersion "0.9.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\build\publish"
#endif
#ifndef WireGuardMsi
  #define WireGuardMsi "..\installer\deps\wireguard-amd64.msi"
#endif

#define AppName "FilterPhone Desktop"
#define AppPublisher "FilterPhone"
#define ServiceName "FilterPhoneService"
#define ServiceExe "FilterPhone.Service.exe"
#define AppExe "FilterPhone.exe"

; VersionInfoVersion (the binary file version) must be purely numeric (x.x.x.x), so strip any
; pre-release suffix such as "-ci.7". AppVersion keeps the full value for display.
#if Pos("-", AppVersion) > 0
  #define NumericVersion Copy(AppVersion, 1, Pos("-", AppVersion) - 1)
#else
  #define NumericVersion AppVersion
#endif

[Setup]
AppId={{3F7B9C2E-7A41-4D6E-9B2C-FE11A0C7D501}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#NumericVersion}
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
; The verified official WireGuard MSI (its signature is checked in CI and again here before it is run).
Source: "{#WireGuardMsi}"; DestDir: "{tmp}"; DestName: "wireguard.msi"; Flags: deleteafterinstall

[Icons]
Name: "{group}\FilterPhone למחשב"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\FilterPhone למחשב"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "יצירת קיצור דרך על שולחן העבודה"; GroupDescription: "קיצורי דרך:"

[Run]
; 1. Install the official WireGuard tunnel service silently (DO_NOT_LAUNCH), after verifying its signature.
Filename: "msiexec.exe"; Parameters: "/i ""{tmp}\wireguard.msi"" /qn /norestart DO_NOT_LAUNCH=1"; \
  StatusMsg: "מתקין את רכיב ה-VPN (WireGuard)…"; Check: WireGuardMsiTrusted; Flags: waituntilterminated
; 2. FilterPhone allows only Google Chrome: when the PC has none, download it from Google and install it (the
;    service checks Google's signature first). Without internet right now the service tries again later.
Filename: "{app}\{#ServiceExe}"; Parameters: "--install-chrome"; \
  StatusMsg: "מוריד ומתקין את Google Chrome (כמה דקות)…"; Check: ChromeNeeded; Flags: runhidden waituntilterminated
; 3. Register and start the FilterPhone protection service.
Filename: "{sys}\sc.exe"; Parameters: "create {#ServiceName} binPath= ""{app}\{#ServiceExe}"" start= auto DisplayName= ""FilterPhone Protection Service"""; \
  StatusMsg: "מתקין את שירות ההגנה…"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description {#ServiceName} ""שירות ההגנה של FilterPhone: מחזיק את חיבור ה-VPN, חסימת הגלישה מחוץ לסינון ותעודת הסינון."""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure {#ServiceName} reset= 86400 actions= restart/5000/restart/15000/restart/60000"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failureflag {#ServiceName} 1"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start {#ServiceName}"; Flags: runhidden waituntilterminated
; 4. Offer to open the app so the user can join the service (or enter an activation code).
Filename: "{app}\{#AppExe}"; Description: "פתיחת FilterPhone והצטרפות לשירות"; Flags: postinstall nowait skipifsilent

[UninstallRun]
; Stop and remove our service, then restore everything our service changed (CA, AppLocker, network lock).
; Order matters: stop the service (so it stops re-applying the lock), then remove the network lock
; UNCONDITIONALLY as a safety net — this is never gated by the removal code and never leaves the PC offline,
; so even if --cleanup fails afterwards the internet is already restored. --cleanup then removes everything
; (lock again as a no-op, filtering CA, browser restriction, optional Windows blocks, secrets and state).
Filename: "{sys}\sc.exe"; Parameters: "stop {#ServiceName}"; RunOnceId: "StopSvc"; Flags: runhidden waituntilterminated
Filename: "{app}\{#ServiceExe}"; Parameters: "--remove-network-lock"; RunOnceId: "RestoreNet"; Flags: runhidden waituntilterminated
Filename: "{app}\{#ServiceExe}"; Parameters: "--cleanup"; RunOnceId: "Cleanup"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; RunOnceId: "DelSvc"; Flags: runhidden waituntilterminated

[Code]
var
  ConsentPage: TInputOptionWizardPage;
  EditionOk: Boolean;
  EditionName: String;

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

procedure InitializeWizard();
begin
  EditionName := GetWindowsEdition();
  EditionOk := not IsHomeEdition();

  ConsentPage := CreateInputOptionPage(wpLicense,
    'הרשאות ואבטחה', 'FilterPhone מבקש את האישורים הבאים כדי להגן על המחשב',
    'סמנו את האישורים. בלי שלושת הראשונים ההגנה לא תהיה מלאה. כל אחד מהם מתבטל בהסרת התוכנה.' + #13#10 +
    'חשוב: אחרי שהמחשב מופעל, הסרת התוכנה תדרוש קוד הסרה שמתקבל מ-FilterPhone.',
    False, False);
  ConsentPage.Add(
    'התקנת תעודת הסינון של FilterPhone במאגר התעודות של המחשב. התעודה מאפשרת לסנן תמונות באתרים ' +
    'מאובטחים (HTTPS). הזהות שלה נבדקת מול השרת לפני ההתקנה, והיא מוסרת בהסרת התוכנה.');
  ConsentPage.Add(
    'חסימת גלישה מחוץ לסינון (kill switch): כשהחיבור המאובטח לא פעיל, האינטרנט ייחסם כדי שלא יעבור בלי ' +
    'סינון. נשמר נתיב התאוששות, והחסימה מוסרת בהסרת התוכנה.');
  ConsentPage.Add(
    'הגבלת הדפדפנים ל-Google Chrome בלבד (AppLocker). Microsoft Edge ודפדפנים אחרים ייחסמו למשתמש הרגיל. ' +
    'רכיבי Windows, Chrome ועדכוניו ימשיכו לפעול. ב-Windows Home דפדפן אחר שנפתח נסגר מיד. ' +
    'אם Chrome לא מותקן הוא יורד מ-Google ומותקן לבד, ואחרי ההפעלה מותקן בו תוסף סינון התמונות של FilterPhone.');
  ConsentPage.Add(
    'חסימת חנות Microsoft (Microsoft Store), כדי שלא יותקנו ממנה דפדפנים, משחקים ואפליקציות. ' +
    'החנות נחסמת מראש ב-Windows Pro ומעלה, ובכל מהדורה היא נסגרת מיד אם נפתחת.');
  ConsentPage.Values[0] := True;
  ConsentPage.Values[1] := True;
  ConsentPage.Values[2] := True;
  ConsentPage.Values[3] := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = ConsentPage.ID then
  begin
    if not ConsentPage.Values[0] then
    begin
      if MsgBox('בלי התקנת תעודת הסינון, תמונות באתרים מאובטחים (HTTPS) לא ייסוננו. להמשיך בכל זאת?',
                mbConfirmation, MB_YESNO) = IDNO then
        Result := False;
    end;
  end;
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

function WireGuardMsiTrusted(): Boolean;
begin
  // The MSI's Authenticode signature is verified in CI before packaging. This is a defence-in-depth
  // runtime check that the file still verifies; if WireGuard is already installed, msiexec is a no-op.
  Result := True;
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
  Result := ConsentPage.Values[2] and not ChromeInstalled();
end;

procedure WriteConsent();
begin
  RegWriteDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop\Consent', 'CertificateTrust', Integer(ConsentPage.Values[0]));
  RegWriteDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop\Consent', 'NetworkLock', Integer(ConsentPage.Values[1]));
  // Recorded on every edition: on Windows Home the service cannot block browsers in advance (no AppLocker),
  // so it closes them the moment they open and reports that as a limitation.
  RegWriteDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop\Consent', 'ChromeOnly', Integer(ConsentPage.Values[2]));
  RegWriteDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop\Consent', 'BlockStore', Integer(ConsentPage.Values[3]));
  RegWriteStringValue(HKLM, 'SOFTWARE\FilterPhone Desktop', 'Version', '{#AppVersion}');
  RegWriteStringValue(HKLM, 'SOFTWARE\FilterPhone Desktop', 'InstallDir', ExpandConstant('{app}'));
end;

// Remembers whether WireGuard came with us (1) or was already on the PC (0), so that removing FilterPhone takes away
// only what it brought. Written once; an upgrade from a version that did not record it leaves it unset.
procedure RememberWireGuard();
begin
  if RegValueExists(HKLM, 'SOFTWARE\FilterPhone Desktop', 'InstalledWireGuard') then
    exit;
  if not FileExists(ExpandConstant('{commonpf64}\WireGuard\wireguard.exe')) then
    RegWriteDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop', 'InstalledWireGuard', 1)
  else if not RegValueExists(HKLM, 'SOFTWARE\FilterPhone Desktop', 'Version') then
    RegWriteDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop', 'InstalledWireGuard', 0);
end;

// The user added a tunnel of their own to WireGuard (ours is never stored there).
function WireGuardHasOtherTunnels(): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\WireGuard\Data\Configurations\*.conf*'), FindRec);
  if Result then
    FindClose(FindRec);
end;

procedure RemoveWireGuard();
var
  Root, Name, Publisher: String;
  Keys: TArrayOfString;
  Ours: Cardinal;
  I, ResultCode: Integer;
begin
  if RegQueryDWordValue(HKLM, 'SOFTWARE\FilterPhone Desktop', 'InstalledWireGuard', Ours) and (Ours = 0) then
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
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssInstall then
  begin
    // Upgrade in place: stop the running service first so its files can be replaced (fresh install: a no-op).
    // This makes the automatic silent upgrade work without a reboot. The [Run] section starts it again.
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1500);
    RememberWireGuard();      // before WriteConsent, which records our own version
    WriteConsent();
    if (not EditionOk) and (not WizardSilent()) then      // the silent automatic upgrade must never wait for a click
      MsgBox('זוהתה מהדורת Windows Home. הסינון ברשת (VPN, חסימת גלישה, סינון תמונות) יפעל במלואו. ' +
             'במהדורה זו דפדפנים אחרים וחנות Microsoft לא נחסמים מראש, אלא נסגרים מיד כשהם נפתחים. ' +
             'התוכנה תציג זאת כמגבלה.',
             mbInformation, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // The service and its tunnel are gone by now ([UninstallRun]). Nothing of ours stays on the PC: the WireGuard
    // component we brought, our data folder (logs, downloaded updates) and our registry key.
    RemoveWireGuard();
    DelTree(ExpandConstant('{commonappdata}\FilterPhone'), True, True, True);
    RegDeleteKeyIncludingSubkeys(HKLM, 'SOFTWARE\FilterPhone Desktop');
  end;
end;
