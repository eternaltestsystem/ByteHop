; The installer for Windows: a small wizard around the Setup.exe that Velopack builds.
; Pages: language, folder, progress, finish with "Launch ByteHop" and "Shortcut on the desktop".
; The actual installation is done by Velopack's Setup.exe (silent, into the chosen folder), so updates and
; uninstalling work exactly as with Velopack alone: updates through Velopack inside ByteHop, uninstalling
; in the Windows settings under "Apps". This wizard itself installs nothing else and needs no uninstaller.
;
; Built by publish.ps1 with the Inno Setup compiler from the NuGet package Tools.InnoSetup, so nothing has
; to be installed on the computer that builds the release:
;   ISCC.exe /DAppVersion=1.2.0 /DVelopackSetup=<path to Velopack's Setup.exe> /DArchitectures=x64compatible
;            /O<output folder> /F<file name without .exe> installer\windows\ByteHop.iss

#ifndef AppVersion
  #error Pass the version: /DAppVersion=1.2.0
#endif
#ifndef VelopackSetup
  #error Pass Velopack's Setup.exe: /DVelopackSetup=...
#endif
#ifndef Architectures
  #define Architectures ""
#endif

; Velopack installs under this ID (--packId in publish.ps1) and registers the uninstaller under it.
#define PackId "ByteHop.Desktop"
#define MainExe "ByteHop.Desktop.exe"
#define VelopackSetupName ExtractFileName(VelopackSetup)

[Setup]
AppId=ByteHop.Installer
AppName=ByteHop
AppVersion={#AppVersion}
AppVerName=ByteHop {#AppVersion}
AppPublisher=eternaltestsystem
AppPublisherURL=https://github.com/eternaltestsystem/ByteHop
VersionInfoVersion={#AppVersion}
VersionInfoProductName=ByteHop
VersionInfoDescription=ByteHop Setup
; For the current user only, like Velopack: no administrator rights, and updates can replace the files.
PrivilegesRequired=lowest
DefaultDirName={code:DefaultInstallDir}
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
DirExistsWarning=no
UsedUserAreasWarning=no
; Velopack registers its own uninstaller; a second one from this wizard would only confuse.
Uninstallable=no
CreateUninstallRegKey=no
; .NET 10 needs Windows 10 or later.
MinVersion=10.0
#if Architectures != ""
ArchitecturesAllowed={#Architectures}
#endif
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage
WizardStyle=modern dynamic windows11
WizardImageFile=images\large-164.bmp,images\large-205.bmp,images\large-246.bmp,images\large-328.bmp
WizardSmallImageFile=images\small-55.bmp,images\small-69.bmp,images\small-83.bmp,images\small-110.bmp,images\small-138.bmp
; The same pictures in dark mode; without these Setup shows its built-in box there.
WizardImageFileDynamicDark=images\large-164.bmp,images\large-205.bmp,images\large-246.bmp,images\large-328.bmp
WizardSmallImageFileDynamicDark=images\small-55.bmp,images\small-69.bmp,images\small-83.bmp,images\small-110.bmp,images\small-138.bmp
WizardImageAlphaFormat=defined
SetupIconFile=..\..\ByteHop\Assets\ByteHop.ico
; Velopack's Setup.exe is already compressed.
Compression=lzma2/fast
SolidCompression=no

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
de.Installing=ByteHop wird installiert …
en.Installing=Installing ByteHop …
de.DesktopShortcut=Verknüpfung auf dem Desktop
en.DesktopShortcut=Shortcut on the desktop
de.FolderNotEmpty=Der Ordner ist nicht leer. Bitte einen leeren oder neuen Ordner wählen.
en.FolderNotEmpty=The folder is not empty. Please choose an empty or a new folder.
de.FolderNotWritable=In diesen Ordner kann nicht geschrieben werden. Bitte einen Ordner im eigenen Benutzerordner wählen.
en.FolderNotWritable=This folder cannot be written to. Please choose a folder inside your own user folder.
de.Failed=Die Installation hat nicht geklappt (Code %1). Einzelheiten stehen in:%n%2
en.Failed=The installation did not work (code %1). Details are in:%n%2
de.FailedFinish=ByteHop wurde nicht installiert.
en.FailedFinish=ByteHop was not installed.

[Files]
; Only unpacked for the installation, see InstallWithVelopack.
Source: "{#VelopackSetup}"; Flags: dontcopy

[Run]
Filename: "{app}\current\{#MainExe}"; WorkingDir: "{app}\current"; Description: "{cm:LaunchProgram,ByteHop}"; \
  Flags: postinstall nowait skipifsilent; Check: InstallSucceeded

[Code]
var
  DesktopCheck: TNewCheckBox;
  InstallOk: Boolean;

{ Where Velopack installed ByteHop before, so running the wizard again updates or repairs that copy;
  otherwise the usual place for programs of one user. }
function DefaultInstallDir(Param: String): String;
var
  Location: String;
begin
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#PackId}',
       'InstallLocation', Location) and (Location <> '') then
    Result := RemoveBackslashUnlessRoot(Location)
  else
    Result := ExpandConstant('{localappdata}\Programs\ByteHop');
end;

function IsByteHopFolder(Dir: String): Boolean;
begin
  Result := FileExists(AddBackslash(Dir) + 'Update.exe') and
            FileExists(AddBackslash(Dir) + 'current\{#MainExe}');
end;

function IsEmptyFolder(Dir: String): Boolean;
var
  Found: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Dir) + '*', Found) then
  try
    repeat
      if (Found.Name <> '.') and (Found.Name <> '..') then
      begin
        Result := False;
        Break;
      end;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

function CanWriteTo(Dir: String): Boolean;
var
  Created: Boolean;
  Probe: String;
begin
  Created := not DirExists(Dir);
  Result := ForceDirectories(Dir);
  if Result then
  begin
    Probe := AddBackslash(Dir) + '.bytehop-write-test';
    Result := SaveStringToFile(Probe, '', False);
    DeleteFile(Probe);
  end;
  if Created then
    RemoveDir(Dir);
end;

{ Velopack empties the target folder before it installs. So only an empty or new folder, or one that already
  holds ByteHop, may be chosen: never a folder with other files in it. }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Dir := RemoveBackslashUnlessRoot(WizardDirValue);
    if DirExists(Dir) and not IsEmptyFolder(Dir) and not IsByteHopFolder(Dir) then
    begin
      MsgBox(CustomMessage('FolderNotEmpty'), mbError, MB_OK);
      Result := False;
    end
    else if not CanWriteTo(Dir) then
    begin
      MsgBox(CustomMessage('FolderNotWritable'), mbError, MB_OK);
      Result := False;
    end;
  end;
end;

function InstallSucceeded: Boolean;
begin
  Result := InstallOk;
end;

{ Runs Velopack's Setup.exe without its own window; the progress page shows a moving bar meanwhile. }
procedure InstallWithVelopack;
var
  Dir, LogFile: String;
  Code: Integer;
begin
  Dir := RemoveBackslashUnlessRoot(WizardDirValue);
  LogFile := ExpandConstant('{%TEMP}\ByteHop-Setup.log');
  WizardForm.StatusLabel.Caption := CustomMessage('Installing');
  WizardForm.FilenameLabel.Caption := Dir;
  WizardForm.ProgressGauge.Style := npbstMarquee;
  try
    ExtractTemporaryFile('{#VelopackSetupName}');
    InstallOk := Exec(ExpandConstant('{tmp}\{#VelopackSetupName}'),
      '--silent --installto "' + Dir + '" --log "' + LogFile + '"', '', SW_HIDE, ewWaitUntilTerminated, Code)
      and (Code = 0) and IsByteHopFolder(Dir);
  finally
    WizardForm.ProgressGauge.Style := npbstNormal;
  end;
  if not InstallOk then
    MsgBox(FmtMessage(CustomMessage('Failed'), [IntToStr(Code), LogFile]), mbError, MB_OK);
end;

procedure InitializeWizard;
begin
  DesktopCheck := TNewCheckBox.Create(WizardForm);
  DesktopCheck.Parent := WizardForm.FinishedPage;
  DesktopCheck.Caption := CustomMessage('DesktopShortcut');
  DesktopCheck.Checked := True;
  DesktopCheck.Height := ScaleY(17);
  DesktopCheck.Visible := False;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    InstallWithVelopack
  else if (CurStep = ssDone) and InstallOk and DesktopCheck.Checked then
    { Velopack keeps this shortcut up to date with every update and removes it when uninstalling, like
      every shortcut that points into the installation folder. }
    CreateShellLink(ExpandConstant('{userdesktop}\ByteHop.lnk'), 'ByteHop',
      ExpandConstant('{app}\current\{#MainExe}'), '', ExpandConstant('{app}\current'),
      ExpandConstant('{app}\current\{#MainExe}'), 0, SW_SHOWNORMAL);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID <> wpFinished then
    Exit;
  if not InstallOk then
  begin
    WizardForm.FinishedLabel.Caption := CustomMessage('FailedFinish');
    Exit;
  end;
  { Right below "Launch ByteHop", like a second entry of that list. The list reaches down to the bottom of the
    page, so it is cut to its entries first (Setup gives each entry at least 22 pixels, see
    TWizardForm.Create). }
  DesktopCheck.Left := WizardForm.RunList.Left + ScaleX(2);
  DesktopCheck.Width := WizardForm.RunList.Width - ScaleX(2);
  if WizardForm.RunList.Visible then
  begin
    WizardForm.RunList.Height := WizardForm.RunList.Items.Count * ScaleY(22) + ScaleY(2);
    DesktopCheck.Top := WizardForm.RunList.Top + WizardForm.RunList.Height + ScaleY(2);
  end
  else
    DesktopCheck.Top := WizardForm.RunList.Top;
  DesktopCheck.Visible := True;
  DesktopCheck.BringToFront;
end;
