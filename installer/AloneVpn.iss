; AloneVpn setup for Windows (Inno Setup 6.1 or later).
; Build with scripts\build-setup.ps1, which publishes the programs first and
; passes SourceDir and AppVersion.
;
; What the other programs AloneVpn needs are, and why they are downloaded
; during setup instead of being packed into it:
;   - OpenVPN (community edition): the tunnel itself, plus its TAP driver.
;   - Windows Packet Filter: the network driver ProxiFyre works through. Its
;     licence allows free personal use but not redistribution, so it has to
;     come from its publisher.
;   - ProxiFyre: redirects the chosen programs' traffic into AloneVpn's proxy.
;   - Microsoft Visual C++ runtime: needed by ProxiFyre.
; Each download is checked against a SHA-256 pinned below (the Microsoft
; runtime, which has no stable versioned address, against its signature).
; Anything already installed is left alone.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\app-win-x64"
#endif

#define OpenVpnUrl "https://swupdate.openvpn.org/community/releases/OpenVPN-2.7.9-I002-amd64.msi"
#define OpenVpnSha "d050efadc6cabc4e304eb810dd7fedfc54b859d34730ab9cdcb22d61eb86ab7a"
#define PacketFilterUrl "https://github.com/wiresock/ndisapi/releases/download/v3.6.2/Windows.Packet.Filter.3.6.2.1.x64.msi"
#define PacketFilterSha "9c388c0b7f189f7fa98720bae2caecf7d64f30910838b80b438ecf8956b8502c"
#define ProxiFyreUrl "https://github.com/wiresock/proxifyre/releases/download/v2.7.0/ProxiFyre-2.7.0-win-x64.msi"
#define ProxiFyreSha "8238b1a14eab067bee1223440117b9245a8dbd052d59666f5a6af499aead76ac"
#define VcRuntimeUrl "https://aka.ms/vs/17/release/vc_redist.x64.exe"

[Setup]
AppId={{6E1B6C0F-3B0A-4E8E-9D5C-A1F0E5C7A2D4}
AppName=AloneVpn
AppVersion={#AppVersion}
AppPublisher=AloneVpn
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\AloneVpn
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=admin
; The drivers are native x64; Windows on ARM cannot use them.
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
OutputDir=..\artifacts\setup
OutputBaseFilename=AloneVpn-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\AloneVpn.App\Assets\alonevpn.ico
UninstallDisplayIcon={app}\AloneVpnApp.exe
UninstallDisplayName=AloneVpn
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
turkish.DesktopIcon=Masaüstüne kısayol ekle
english.DesktopIcon=Create a desktop shortcut
turkish.DownloadCaption=Gerekli bileşenler indiriliyor
english.DownloadCaption=Downloading required components
turkish.DownloadDescription=AloneVpn'in çalışması için gereken, bu bilgisayarda eksik olan programlar yayıncılarından indiriliyor.
english.DownloadDescription=The programs AloneVpn needs and this computer lacks are being downloaded from their publishers.
turkish.WillInstall=Bu bilgisayarda eksik olduğu için indirilip kurulacak:
english.WillInstall=Missing on this computer, will be downloaded and installed:
turkish.NothingMissing=Gerekli bileşenlerin hepsi zaten kurulu.
english.NothingMissing=All required components are already installed.
turkish.StatusOpenVpn=OpenVPN kuruluyor...
english.StatusOpenVpn=Installing OpenVPN...
turkish.StatusVcRuntime=Microsoft Visual C++ çalışma zamanı kuruluyor...
english.StatusVcRuntime=Installing the Microsoft Visual C++ runtime...
turkish.StatusPacketFilter=Windows Packet Filter sürücüsü kuruluyor...
english.StatusPacketFilter=Installing the Windows Packet Filter driver...
turkish.StatusProxiFyre=ProxiFyre kuruluyor...
english.StatusProxiFyre=Installing ProxiFyre...
turkish.StatusService=AloneVpn servisi kuruluyor...
english.StatusService=Installing the AloneVpn service...
turkish.SomeFailed=AloneVpn kuruldu, ancak şu bileşenler kurulamadı:%n%1%n%nBunlar olmadan bazı özellikler çalışmaz. Kurulumu yeniden çalıştırarak tekrar deneyebilirsiniz.
english.SomeFailed=AloneVpn was installed, but these components could not be installed:%n%1%n%nSome features will not work without them. Run setup again to retry.
turkish.OpenVpnElsewhere=OpenVPN bu bilgisayarda yarım ya da başka bir klasörde kurulu olabilir. Windows Ayarları > Uygulamalar'dan OpenVPN'i kaldırıp bu kurulumu yeniden çalıştırın.
english.OpenVpnElsewhere=OpenVPN may be incomplete or installed in another folder. Remove OpenVPN in Windows Settings > Apps and run this setup again.
turkish.BadSignature=İndirilen Microsoft Visual C++ çalışma zamanının imzası doğrulanamadı; kurulmadı.
english.BadSignature=The signature of the downloaded Microsoft Visual C++ runtime could not be verified; it was not installed.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\alonevpn.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\AloneVpnApp.exe"; DestDir: "{app}"; Flags: ignoreversion
; The licences of what the programs carry (THIRD-PARTY-NOTICES.md lists them).
Source: "..\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Registry]
; The app's own "start with Windows" entry (the app writes it, per user) is removed with the program.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "AloneVpn"; ValueType: none; Flags: dontcreatekey uninsdeletevalue

[Icons]
Name: "{autoprograms}\AloneVpn"; Filename: "{app}\AloneVpnApp.exe"
Name: "{autodesktop}\AloneVpn"; Filename: "{app}\AloneVpnApp.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AloneVpnApp.exe"; Description: "{cm:LaunchProgram,AloneVpn}"; Flags: nowait postinstall skipifsilent
; An update started from the app (setup /SILENT /RELAUNCH=1) shows no pages, so
; nobody is asked: the app closed itself for the update and is opened again,
; as the user who started it and not with setup's administrator rights.
Filename: "{app}\AloneVpnApp.exe"; Flags: nowait runasoriginaluser; Check: RelaunchRequested

[UninstallRun]
; The window first, so its file is not in use; then the service. Profiles and
; settings in ProgramData are kept, and so are the shared components.
Filename: "{sys}\taskkill.exe"; Parameters: "/im AloneVpnApp.exe /f"; Flags: runhidden; RunOnceId: "CloseApp"
Filename: "{app}\alonevpn.exe"; Parameters: "service uninstall"; Flags: runhidden; RunOnceId: "RemoveService"

[Code]
var
  DownloadPage: TDownloadWizardPage;
  NeedOpenVpn, NeedVcRuntime, NeedPacketFilter, NeedProxiFyre: Boolean;

function RelaunchRequested: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

function OpenVpnMissing: Boolean;
begin
  Result := not FileExists(ExpandConstant('{commonpf64}\OpenVPN\bin\openvpn.exe'));
end;

function ServiceMissing(const Name: String): Boolean;
begin
  Result := not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\' + Name);
end;

{ ProxiFyre needs the 14.44 runtime or newer. }
function VcRuntimeMissing: Boolean;
var
  Installed, Major, Minor: Cardinal;
begin
  Result := True;
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed)
    and (Installed = 1)
    and RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Major', Major)
    and RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Minor', Minor) then
    Result := (Major < 14) or ((Major = 14) and (Minor < 44));
end;

procedure DecideWhatIsNeeded;
begin
  NeedOpenVpn := OpenVpnMissing;
  NeedPacketFilter := ServiceMissing('ndisrd');
  NeedProxiFyre := ServiceMissing('ProxiFyreService');
  { Only ProxiFyre needs the runtime, so it is not fetched for its own sake. }
  NeedVcRuntime := NeedProxiFyre and VcRuntimeMissing;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(
    CustomMessage('DownloadCaption'), CustomMessage('DownloadDescription'), @OnDownloadProgress);
end;

{ Tell the user on the last page before installing what will be fetched. }
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  List: String;
begin
  DecideWhatIsNeeded;
  List := '';
  if NeedOpenVpn then List := List + Space + 'OpenVPN 2.7.9' + NewLine;
  if NeedVcRuntime then List := List + Space + 'Microsoft Visual C++ Redistributable' + NewLine;
  if NeedPacketFilter then List := List + Space + 'Windows Packet Filter 3.6.2' + NewLine;
  if NeedProxiFyre then List := List + Space + 'ProxiFyre 2.7.0' + NewLine;

  Result := MemoDirInfo + NewLine + NewLine;
  if List = '' then
    Result := Result + CustomMessage('NothingMissing')
  else
    Result := Result + CustomMessage('WillInstall') + NewLine + List;
  if MemoTasksInfo <> '' then
    Result := Result + NewLine + MemoTasksInfo;
end;

{ Downloads happen before anything is changed, so a failed download leaves the computer as it was. }
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID <> wpReady then
    Exit;

  DecideWhatIsNeeded;
  if not (NeedOpenVpn or NeedVcRuntime or NeedPacketFilter or NeedProxiFyre) then
    Exit;

  DownloadPage.Clear;
  if NeedOpenVpn then
    DownloadPage.Add('{#OpenVpnUrl}', 'openvpn.msi', '{#OpenVpnSha}');
  if NeedVcRuntime then
    DownloadPage.Add('{#VcRuntimeUrl}', 'vc_redist.x64.exe', '');
  if NeedPacketFilter then
    DownloadPage.Add('{#PacketFilterUrl}', 'packetfilter.msi', '{#PacketFilterSha}');
  if NeedProxiFyre then
    DownloadPage.Add('{#ProxiFyreUrl}', 'proxifyre.msi', '{#ProxiFyreSha}');

  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if not DownloadPage.AbortedByUser then
        SuppressibleMsgBox(AddPeriod(GetExceptionMessage), mbCriticalError, MB_OK, IDOK);
      Result := False;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

{ An update replaces both programs' files. The app may be running unseen beside
  the clock, where closing its window only hides it, so it is ended outright
  (it keeps nothing unsaved); the service has to stop as well. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/im AloneVpnApp.exe /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\net.exe'), 'stop AloneVpnService', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

function IsMicrosoftSigned(const FileName: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "$s = Get-AuthenticodeSignature -LiteralPath ''' + FileName + '''; ' +
    'if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ''O=Microsoft Corporation'') { exit 0 } else { exit 1 }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

{ 3010 = done, restart needed; 1638 = another version of this product is already installed. }
procedure RunStep(const Status, Name, FileName, Params: String; var Failed: String);
var
  Code: Integer;
begin
  WizardForm.StatusLabel.Caption := Status;
  WizardForm.Update;
  if not Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Failed := Failed + #13#10 + '- ' + Name
  else if (Code <> 0) and (Code <> 3010) and (Code <> 1638) then
    Failed := Failed + #13#10 + '- ' + Name + ' (' + IntToStr(Code) + ')';
end;

{ Windows Installer can report success and still leave no openvpn.exe: when it
  has the product on record (its files were deleted, or it is in another folder)
  it changes nothing, and 1638 above counts as done. So the file itself is what
  is checked, after one attempt to put missing files back. }
procedure InstallOpenVpn(const Package: String; var Failed: String);
var
  Problem: String;
begin
  Problem := '';
  { Only the tunnel engine and its TAP driver: no second tray program, no autostart. }
  RunStep(CustomMessage('StatusOpenVpn'), 'OpenVPN', ExpandConstant('{sys}\msiexec.exe'),
    '/i "' + Package + '" ADDLOCAL=OpenVPN,Drivers,Drivers.TAPWindows6 /qn /norestart', Problem);
  if (Problem = '') and OpenVpnMissing then
    RunStep(CustomMessage('StatusOpenVpn'), 'OpenVPN', ExpandConstant('{sys}\msiexec.exe'),
      '/i "' + Package + '" REINSTALL=ALL REINSTALLMODE=omus /qn /norestart', Problem);
  if OpenVpnMissing then
  begin
    if Problem = '' then
      Problem := #13#10 + '- OpenVPN';
    Problem := Problem + #13#10 + '  ' + CustomMessage('OpenVpnElsewhere');
  end;
  Failed := Failed + Problem;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Failed, Tmp: String;
begin
  if CurStep <> ssPostInstall then
    Exit;

  Failed := '';
  Tmp := ExpandConstant('{tmp}');

  if NeedOpenVpn then
    InstallOpenVpn(Tmp + '\openvpn.msi', Failed);

  if NeedVcRuntime then
  begin
    if IsMicrosoftSigned(Tmp + '\vc_redist.x64.exe') then
      RunStep(CustomMessage('StatusVcRuntime'), 'Microsoft Visual C++ Redistributable',
        Tmp + '\vc_redist.x64.exe', '/install /quiet /norestart', Failed)
    else
      Failed := Failed + #13#10 + '- ' + CustomMessage('BadSignature');
  end;

  if NeedPacketFilter then
    RunStep(CustomMessage('StatusPacketFilter'), 'Windows Packet Filter', ExpandConstant('{sys}\msiexec.exe'),
      '/i "' + Tmp + '\packetfilter.msi" /qn /norestart', Failed);

  { The two properties are what ProxiFyre's own setup passes to its MSI after
    checking the Visual C++ runtime itself, which is what was done above. The
    MSI's own file search for that runtime fails on some Windows builds. }
  if NeedProxiFyre then
    RunStep(CustomMessage('StatusProxiFyre'), 'ProxiFyre', ExpandConstant('{sys}\msiexec.exe'),
      '/i "' + Tmp + '\proxifyre.msi" BURNMSIINSTALL=1 PROXIFYRE_SETUP_CHAIN=1 /qn /norestart', Failed);

  RunStep(CustomMessage('StatusService'), 'AloneVpn service',
    ExpandConstant('{app}\alonevpn.exe'), 'service install', Failed);

  if Failed <> '' then
    SuppressibleMsgBox(FmtMessage(CustomMessage('SomeFailed'), [Failed]), mbError, MB_OK, IDOK);
end;
