; Loopscape installer (Inno Setup 6). Per-user: no administrator prompt (except Rainmeter's own installer,
; if the user ticks it). Build: .\build\stage.ps1, then  iscc /DAppVersion=1.1.0 installer\Loopscape.iss
; With /DUpdateOnly it builds Loopscape-Update-<version>.exe instead: the same program and widgets without the
; videos, stills and Rainmeter's installer, which an upgrade never replaces anyway. It only installs over an
; existing Loopscape; Update Loopscape (wallpaper\Loopscape\InstallerUpdate.cs) downloads it when a release has it.
;
; What it changes (README "What it changes on your PC"):
;   %LOCALAPPDATA%\Programs\Loopscape     the program (Loopscape.exe, mpv, styles.json, the live renderer)
;   %USERPROFILE%\Loopscape                 videos, stills, Loopscape.ini (kept on upgrade)
;   Documents\Rainmeter\Skins\Loopscape        the widgets, only with Rainmeter (Settings.inc and the widget
;                                              layouts in @Resources\Layout kept on upgrade). A copy of them, and
;                                              Rainmeter's installer, stay in the program folder (widgets, redist)
;                                              for the settings window's Get widgets
;   HKCU\...\CurrentVersion\Run "Loopscape" only with "Start with Windows" (also a tray menu toggle)
;   Start menu: "Loopscape" and "Loopscape settings" (removed by the uninstaller)
;   Settings > Apps entry with an uninstaller

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
; The file's version resource takes only numbers, so a suffix such as "-dev" or "-rc1" is cut off there
#define FileVersion Pos("-", AppVersion) > 0 ? Copy(AppVersion, 1, Pos("-", AppVersion) - 1) : AppVersion
#define Stage "..\build\stage"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
; the setup program's Settings > Apps entry: AppId below plus "_is1"
#define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B3E2F1C-8A4D-4E57-9C1B-2D7F4A9E0C53}_is1"
#ifndef UpdateOnly
  #ifexist Stage + "\redist\Rainmeter-setup.exe"
    #define BundleRainmeter
  #endif
#endif

[Setup]
AppId={{6B3E2F1C-8A4D-4E57-9C1B-2D7F4A9E0C53}
AppName=Loopscape
AppVersion={#AppVersion}
AppVerName=Loopscape {#AppVersion}
AppPublisher=choco-mazapan
AppPublisherURL=https://github.com/choco-mazapan/loopscape
AppSupportURL=https://github.com/choco-mazapan/loopscape/issues
VersionInfoVersion={#FileVersion}
PrivilegesRequired=lowest
DefaultDirName={autopf}\Loopscape
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
OutputDir=..\build
#ifdef UpdateOnly
OutputBaseFilename=Loopscape-Update-{#AppVersion}
#else
OutputBaseFilename=Loopscape-Setup-{#AppVersion}
#endif
SetupIconFile=..\rainmeter\Loopscape.ico
UninstallDisplayIcon={app}\Loopscape.exe
UninstallDisplayName=Loopscape
WizardStyle=modern
; the videos are already compressed
Compression=lzma2/fast
SolidCompression=no
; File times are stored as UTC and installed as the same moment. Without this setting the 1.2.0 release, built on
; a runner whose clock is UTC, installed each file with that clock's time read as local time: six hours in the future
; at UTC-6, so sync.ps1 then skipped rebuilding Loopscape.exe.
TimeStampsInUTC=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Loopscape is asked to quit (Loopscape.exe --quit) instead of Restart Manager closing it
CloseApplications=no

[Messages]
WizardSelectComponents=Wallpaper styles
SelectComponentsDesc=Which other styles should Loopscape download?
SelectComponentsLabel2=Riso, Shore, Pixel clouds and Aurora are included. Loopscape can download the others in the background after setup. Untick any you don't want; you can still pick them later and they download then.

[Types]
Name: all; Description: "All styles: download the other 27 after setup (about 460 MB)"
Name: included; Description: "Only the 4 included styles (others download when you pick them)"
Name: custom; Description: "Choose which styles to download"; Flags: iscustom

; Riso, Shore, Pixel clouds and Aurora come with the installer. These are downloaded by Loopscape after setup, in the
; background, from this project's GitHub release (each checked against styles.json). Unticked ones can still be
; picked later; they download then. Sizes match installer\styles.json.
[Components]
Name: dl; Description: "Download these styles after setup"; Types: all
Name: dl\spectrum;    Description: "Orbit";          ExtraDiskSpaceRequired: 8544125; Types: all
Name: dl\halftone;    Description: "Halftone ripples";ExtraDiskSpaceRequired: 29561182; Types: all
Name: dl\spectrumglow; Description: "Spectrum";       ExtraDiskSpaceRequired: 18436846; Types: all
Name: dl\halftoneglow; Description: "Halftone";       ExtraDiskSpaceRequired: 10207919; Types: all
Name: dl\risowaves;   Description: "Riso waves";     ExtraDiskSpaceRequired: 31507268; Types: all
Name: dl\tealclouds;  Description: "Teal pixel clouds"; ExtraDiskSpaceRequired: 14020901; Types: all
Name: dl\bluesky;     Description: "Blue sky";       ExtraDiskSpaceRequired: 11762283; Types: all
Name: dl\sunset;      Description: "Sunset strata";  ExtraDiskSpaceRequired: 24502708; Types: all
Name: dl\dunes;       Description: "Dunes";          ExtraDiskSpaceRequired: 14028793; Types: all
Name: dl\lake;        Description: "Lake";           ExtraDiskSpaceRequired: 12409947; Types: all
Name: dl\pastel;      Description: "Pastel aurora";  ExtraDiskSpaceRequired: 24144228; Types: all
Name: dl\crt;         Description: "CRT test card";  ExtraDiskSpaceRequired: 9094359; Types: all
Name: dl\hills;       Description: "Misty hills";           ExtraDiskSpaceRequired: 11134141; Types: all
Name: dl\city;        Description: "Riso city";             ExtraDiskSpaceRequired: 14663164; Types: all
Name: dl\balloons;    Description: "Riso balloons";         ExtraDiskSpaceRequired: 33769496; Types: all
Name: dl\nightclouds; Description: "Night clouds (night)";  ExtraDiskSpaceRequired: 8785132;  Types: all
Name: dl\nebula;      Description: "Nebula (night)";        ExtraDiskSpaceRequired: 23030997; Types: all
Name: dl\moon;        Description: "Halftone moon (night)"; ExtraDiskSpaceRequired: 21168169; Types: all
Name: dl\embers;      Description: "Embers (night)";        ExtraDiskSpaceRequired: 27144401; Types: all
Name: dl\deepsea;     Description: "Deep sea (night)";      ExtraDiskSpaceRequired: 16241883; Types: all
Name: dl\rain;        Description: "Rainy window (night)";  ExtraDiskSpaceRequired: 38429511; Types: all
Name: dl\bounce;      Description: "Bouncing logo (night)"; ExtraDiskSpaceRequired: 13732567; Types: all
Name: dl\rings;       Description: "Ringed planet (night)"; ExtraDiskSpaceRequired: 5394942; Types: all
Name: dl\eclipse;     Description: "Eclipse (night)";       ExtraDiskSpaceRequired: 7454664; Types: all
Name: dl\pond;        Description: "Pond rain (night)";     ExtraDiskSpaceRequired: 13615382; Types: all
Name: dl\radar;       Description: "Radar (night)";         ExtraDiskSpaceRequired: 9948297; Types: all
Name: dl\street;      Description: "Rainy street (night)";  ExtraDiskSpaceRequired: 22136937; Types: all

[Tasks]
Name: autostart; Description: "Start Loopscape when I sign in to Windows"
#ifdef BundleRainmeter
Name: rainmeter; Description: "Install Rainmeter (free and open source; runs the clock and network widgets). Windows will ask for permission."; Check: not RainmeterInstalled
#endif

[Files]
; program
Source: "{#Stage}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; data: settings, videos and stills only if missing, and left in place on uninstall unless the user says otherwise.
; An upgrade doesn't put the bundled videos back: the user may have replaced loop.mp4, and Loopscape may have
; downloaded a style again in another video format (StyleDownloads.cs), which it would then download once more.
; The update installer leaves them out; Loopscape.ini, the one file there an upgrade could need, is created by
; "Loopscape.exe --merge-settings" if it's missing.
#ifndef UpdateOnly
Source: "{#Stage}\data\*"; DestDir: "{%USERPROFILE}\Loopscape"; Flags: onlyifdoesntexist recursesubdirs createallsubdirs uninsneveruninstall
#endif
; widgets, only where Rainmeter is (or is being installed: WidgetsWanted): Settings.inc and the layout files only
; if missing (they hold the user's choices and where each widget is); fonts only if missing (Rainmeter locks them)
Source: "{#Stage}\skin\@Resources\Settings.inc"; DestDir: "{userdocs}\Rainmeter\Skins\Loopscape\@Resources"; Flags: onlyifdoesntexist uninsneveruninstall; Check: WidgetsWanted
Source: "{#Stage}\skin\@Resources\Layout\*"; DestDir: "{userdocs}\Rainmeter\Skins\Loopscape\@Resources\Layout"; Flags: onlyifdoesntexist uninsneveruninstall; Check: WidgetsWanted
Source: "{#Stage}\skin\@Resources\Fonts\*"; DestDir: "{userdocs}\Rainmeter\Skins\Loopscape\@Resources\Fonts"; Flags: onlyifdoesntexist; Check: WidgetsWanted
Source: "{#Stage}\skin\*"; Excludes: "\@Resources\Settings.inc,\@Resources\Layout\*,\@Resources\Fonts\*"; DestDir: "{userdocs}\Rainmeter\Skins\Loopscape"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: WidgetsWanted
; the same files in the program folder, for the settings window's Get widgets (LoopscapeSettings: GetWidgets.cs)
Source: "{#Stage}\skin\*"; DestDir: "{app}\widgets"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef BundleRainmeter
Source: "{#Stage}\redist\Rainmeter-setup.exe"; DestDir: "{app}\redist"; Flags: ignoreversion
#endif

; Start menu (this user's, as setup is per-user). "Loopscape" starts the wallpaper after it was quit from the tray; it
; does nothing while Loopscape is already running (one copy per Windows session), so the settings window has its own
; item. The update installer adds them too, for installs from before 1.3.0.
[Icons]
Name: "{autoprograms}\Loopscape"; Filename: "{app}\Loopscape.exe"; Comment: "Start the Loopscape wallpaper"
Name: "{autoprograms}\Loopscape settings"; Filename: "{app}\LoopscapeSettings.exe"; Comment: "Change Loopscape's wallpaper, colors and widgets"

[UninstallDelete]
; files the program writes next to itself
Type: files; Name: "{app}\*.log"

[Code]
var
  CityPage: TInputQueryWizardPage;
  UseWindowsLocation: TNewCheckBox;
  // set by PrepareToInstall and MigrateLaptopInfo, read by DeinitializeSetup
  StoppedLoopscape, StoppedRainmeter, UpgradeDone: Boolean;

function SkinDir: String;
begin
  Result := ExpandConstant('{userdocs}\Rainmeter\Skins\Loopscape');
end;

function SettingsInc: String;
begin
  Result := ExpandConstant('{userdocs}\Rainmeter\Skins\Loopscape\@Resources\Settings.inc');
end;

function RainmeterInstalled: Boolean; forward;

// The widgets go into Rainmeter's folder only where Rainmeter is, or is being installed. Without it the settings
// window offers Get widgets instead, from the copy in the program folder.
function WidgetsWanted: Boolean;
begin
  Result := RainmeterInstalled;
#ifdef BundleRainmeter
  if WizardIsTaskSelected('rainmeter') then Result := True;
#endif
end;

// The widgets are in place (installed now or before)
function WidgetsHere: Boolean;
begin
  Result := FileExists(SettingsInc) and FileExists(SkinDir + '\Clock\Clock.ini');
end;

function RainmeterExe: String;
var
  dir: String;
begin
  Result := '';
  if RegQueryStringValue(HKLM64, 'SOFTWARE\Rainmeter', '', dir) and FileExists(AddBackslash(dir) + 'Rainmeter.exe') then
    Result := AddBackslash(dir) + 'Rainmeter.exe'
  else if FileExists(ExpandConstant('{commonpf64}\Rainmeter\Rainmeter.exe')) then
    Result := ExpandConstant('{commonpf64}\Rainmeter\Rainmeter.exe')
  else if FileExists(ExpandConstant('{commonpf32}\Rainmeter\Rainmeter.exe')) then
    Result := ExpandConstant('{commonpf32}\Rainmeter\Rainmeter.exe');
end;

function RainmeterInstalled: Boolean;
begin
  Result := RainmeterExe <> '';
end;

function RainmeterRunning: Boolean;
begin
  Result := FindWindowByClassName('DummyRainWClass') <> 0;
end;

function GetCurrentProcessId: Cardinal; external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Integer; external 'ProcessIdToSessionId@kernel32.dll stdcall';

// Asks a running Loopscape to stop, then makes sure it's gone. Loopscape runs once per Windows session, and "--quit"
// reaches only this session's copy, so the fallback is limited to this session too: another signed-in user's
// Loopscape keeps running.
procedure StopLoopscape;
var
  rc: Integer;
  session: Cardinal;
begin
  if FileExists(ExpandConstant('{app}\Loopscape.exe')) then
    Exec(ExpandConstant('{app}\Loopscape.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, rc);
  // in case it didn't exit
  if ProcessIdToSessionId(GetCurrentProcessId, session) <> 0 then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Loopscape.exe /FI "SESSION eq ' + IntToStr(session) + '"', '',
         SW_HIDE, ewWaitUntilTerminated, rc);
    // the settings window too, or LoopscapeSettings.exe can't be replaced. It saves every change as it's made, so
    // closing it loses nothing.
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM LoopscapeSettings.exe /FI "SESSION eq ' + IntToStr(session) + '"', '',
         SW_HIDE, ewWaitUntilTerminated, rc);
  end
  else
    Log('Couldn''t read this Windows session''s number; not force-stopping Loopscape');
end;

procedure InitializeWizard;
var
  city: String;
begin
  CityPage := CreateInputQueryPage(wpSelectTasks, 'Weather', 'Which city should the weather widget show?',
    'Type your city, for example "Paris" or "Paris, France". The widget gets the weather for it from Open-Meteo ' +
    '(free, no account). You can change it later: right-click a widget > Settings... > Widgets.');
  CityPage.Add('City:', False);
  city := '';
  if FileExists(SettingsInc) then city := GetIniString('Variables', 'WeatherCity', '', SettingsInc);
  CityPage.Values[0] := city;

  UseWindowsLocation := TNewCheckBox.Create(CityPage);
  UseWindowsLocation.Parent := CityPage.Surface;
  UseWindowsLocation.Top := CityPage.Edits[0].Top + CityPage.Edits[0].Height + ScaleY(16);
  UseWindowsLocation.Width := CityPage.SurfaceWidth;
  UseWindowsLocation.Height := ScaleY(17);
  UseWindowsLocation.Caption := 'Use my Windows location instead (Windows asks for permission)';
  UseWindowsLocation.Checked := FileExists(SettingsInc) and
    (CompareText(GetIniString('Variables', 'WeatherLocation', 'city', SettingsInc), 'windows') = 0);
end;

function RainmeterIni: String;
begin
  Result := ExpandConstant('{userappdata}\Rainmeter\Rainmeter.ini');
end;

// The widgets (config = folder = ini name) and whether each is on when Settings.inc doesn't say (the newer ones
// start hidden; the settings window turns them on)
function Widgets: TArrayOfString;
begin
  Result := ['Clock', 'WiFi', 'NowShowing', 'SunMoon', 'Rain', 'System', 'Calendar'];
end;

function WidgetDefault(name: String): String;
begin
  if (name = 'Clock') or (name = 'WiFi') or (name = 'NowShowing') then Result := '1' else Result := '0';
end;

// Shown unless the settings window hid it
function WidgetShown(name: String): Boolean;
begin
  Result := GetIniString('Variables', 'Show' + name, WidgetDefault(name), SettingsInc) <> '0';
end;

// Versions 1.1 and older saved each widget's view and place in the widget's own
// .ini, which this setup replaces. Copy them from the skin folder fromDir (Skins\Loopscape, or Skins\LaptopInfo before
// 1.1) to the widget's layout file in Skins\Loopscape, unless it already has one.
procedure MigrateLayouts(fromDir: String);
var
  names, keys: TArrayOfString;
  i, j: Integer;
  ini, layout: String;
begin
  names := Widgets;
  keys := ['View', 'SnapAttach', 'SnapPlace', 'SnapSize'];
  for i := 0 to GetArrayLength(names) - 1 do
  begin
    ini := fromDir + '\' + names[i] + '\' + names[i] + '.ini';
    layout := SkinDir + '\@Resources\Layout\' + names[i] + '.inc';
    if FileExists(ini) and not FileExists(layout) then
    begin
      ForceDirectories(ExtractFileDir(layout));
      SaveStringToFile(layout, '; Where this widget is and how it looks, saved as you change it. Updates never replace this file.' + #13#10 +
                               '[Variables]' + #13#10, False);
      for j := 0 to GetArrayLength(keys) - 1 do
        if IniKeyExists('Variables', keys[j], ini) then
          SetIniString('Variables', keys[j], GetIniString('Variables', keys[j], '', ini), layout);
    end;
  end;
end;

// Before anything is migrated or replaced, a copy of what holds the user's choices and layout, in
// %LOCALAPPDATA%\Loopscape\upgrade-backup (the previous one is replaced). Settings.inc and the layout files are never
// replaced by setup; this is for a migration that goes wrong (README: "If an update goes wrong").
procedure CopyIfExists(src, dst: String);
begin
  if FileExists(src) then
  begin
    ForceDirectories(ExtractFileDir(dst));
    if not FileCopy(src, dst, False) then Log('Backup: couldn''t copy ' + src);
  end;
end;

// The weather question is for the widgets
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = CityPage.ID) and not WidgetsWanted;
end;

procedure BackupUserFiles;
var
  backup, skins: String;
  names: TArrayOfString;
  i: Integer;
  f: TFindRec;
begin
  backup := ExpandConstant('{localappdata}\Loopscape\upgrade-backup');
  skins := ExpandConstant('{userdocs}\Rainmeter\Skins');
  DelTree(backup, True, True, True);
  ForceDirectories(backup);
  CopyIfExists(ExpandConstant('{%USERPROFILE}\Loopscape\Loopscape.ini'), backup + '\Loopscape.ini');
  CopyIfExists(ExpandConstant('{%USERPROFILE}\Loopscape\Wallpaper.ini'), backup + '\Wallpaper.ini');
  CopyIfExists(ExpandConstant('{%USERPROFILE}\Loopscape\ColorSets.txt'), backup + '\ColorSets.txt');
  CopyIfExists(RainmeterIni, backup + '\Rainmeter.ini');
  CopyIfExists(SkinDir + '\@Resources\Settings.inc', backup + '\Skins\Loopscape\@Resources\Settings.inc');
  CopyIfExists(skins + '\LaptopInfo\@Resources\Settings.inc', backup + '\Skins\LaptopInfo\@Resources\Settings.inc');
  if FindFirst(SkinDir + '\@Resources\Layout\*.inc', f) then
  try
    repeat
      CopyIfExists(SkinDir + '\@Resources\Layout\' + f.Name, backup + '\Skins\Loopscape\@Resources\Layout\' + f.Name);
    until not FindNext(f);
  finally
    FindClose(f);
  end;
  names := Widgets;
  SetArrayLength(names, GetArrayLength(names) + 1);
  names[GetArrayLength(names) - 1] := 'Settings';
  for i := 0 to GetArrayLength(names) - 1 do
  begin
    CopyIfExists(SkinDir + '\' + names[i] + '\' + names[i] + '.ini', backup + '\Skins\Loopscape\' + names[i] + '\' + names[i] + '.ini');
    CopyIfExists(skins + '\LaptopInfo\' + names[i] + '\' + names[i] + '.ini', backup + '\Skins\LaptopInfo\' + names[i] + '\' + names[i] + '.ini');
  end;
end;

// Versions before 1.1 kept the widgets in Skins\LaptopInfo. Move the user's choices (Settings.inc) and each
// widget's place (its Rainmeter.ini section) to Skins\Loopscape, then remove the old folder so Rainmeter doesn't
// list both.
procedure MigrateLaptopInfo;
var
  configs, keys: TArrayOfString;
  i, j, rc: Integer;
  skins, oldDir, newDir, ini, rm, v: String;
begin
  skins := ExpandConstant('{userdocs}\Rainmeter\Skins');
  oldDir := skins + '\LaptopInfo';
  newDir := skins + '\Loopscape';
  if not DirExists(oldDir) or DirExists(newDir) then Exit;

  configs := ['Clock', 'WiFi', 'NowShowing', 'SnapGuides', 'ViewMenu'];
  // Rainmeter's per-skin keys
  keys := ['Active', 'WindowX', 'WindowY', 'AnchorX', 'AnchorY', 'ClickThrough', 'Draggable', 'SnapEdges',
           'KeepOnScreen', 'AutoSelectScreen', 'SavePosition', 'AlwaysOnTop', 'AlphaValue', 'FadeDuration',
           'HideOnMouseOver', 'LoadOrder', 'Group', 'Favorite'];
  ini := RainmeterIni;
  rm := RainmeterExe;

  // Rainmeter has to be closed: a running one keeps the old sections in memory and writes them back. (Setup starts
  // it again at the end, see CurStepChanged.)
  if (rm <> '') and RainmeterRunning then
  begin
    Exec(rm, '!Quit', '', SW_HIDE, ewWaitUntilTerminated, rc);
    for i := 1 to 50 do
      if RainmeterRunning then Sleep(200);
    StoppedRainmeter := True;
  end;

  // Nothing is deleted unless the user's choices arrived in the new folder (a copy is in upgrade-backup too)
  ForceDirectories(newDir + '\@Resources');
  if FileExists(oldDir + '\@Resources\Settings.inc') and
     not FileCopy(oldDir + '\@Resources\Settings.inc', newDir + '\@Resources\Settings.inc', False) then
  begin
    Log('LaptopInfo: couldn''t copy Settings.inc; leaving the old folder in place');
    Exit;
  end;
  MigrateLayouts(oldDir);

  if FileExists(ini) then
    for i := 0 to GetArrayLength(configs) - 1 do
      if IniKeyExists('LaptopInfo\' + configs[i], 'WindowX', ini) or IniKeyExists('LaptopInfo\' + configs[i], 'Active', ini) then
      begin
        for j := 0 to GetArrayLength(keys) - 1 do
          if IniKeyExists('LaptopInfo\' + configs[i], keys[j], ini) then
          begin
            v := GetIniString('LaptopInfo\' + configs[i], keys[j], '', ini);
            SetIniString('Loopscape\' + configs[i], keys[j], v, ini);
          end;
        DeleteIniSection('LaptopInfo\' + configs[i], ini);
      end;
  // the old settings panel isn't installed any more (RemoveOldSettingsPanel)
  if FileExists(ini) then DeleteIniSection('LaptopInfo\Settings', ini);

  DelTree(oldDir, True, True, True);
end;

function FindWindowW(className, title: String): HWND; external 'FindWindowW@user32.dll stdcall';

// The old panel's window: Rainmeter titles a skin's window with the path of its .ini, and versions 1.2 to 1.3.0 of
// Loopscape renamed this one "Loopscape Settings". Checked as well as Rainmeter.ini, which may be another file.
function OldPanelWindowOpen: Boolean;
begin
  Result := (FindWindowW('RainmeterMeterWindow', SkinDir + '\Settings\Settings.ini') <> 0) or
            (FindWindowW('RainmeterMeterWindow', 'Loopscape Settings') <> 0);
end;

function OldPanelActiveInIni: Boolean;
begin
  Result := FileExists(RainmeterIni) and (GetIniString('Loopscape\Settings', 'Active', '0', RainmeterIni) <> '0');
end;

// Versions before 1.3.1 installed the old settings panel (Skins\Loopscape\Settings, a Rainmeter skin), which the
// settings window replaced in 1.2. Remove it, once Rainmeter has it closed: an open panel could write old values over
// new ones, and deleting a skin Rainmeter has open makes it complain at its next refresh. Runs after the new files are
// in place (a failed update rolls back to a version that still has the panel) and before Rainmeter is refreshed.
procedure RemoveOldSettingsPanel;
var
  i, rc: Integer;
  ini, rm, dir: String;
  closed: Boolean;
begin
  ini := RainmeterIni;
  rm := RainmeterExe;
  dir := SkinDir + '\Settings';
  closed := True;
  if RainmeterRunning then
  begin
    // a running Rainmeter writes Active=0 to Rainmeter.ini once it has closed the panel, and its window goes
    if OldPanelActiveInIni or OldPanelWindowOpen then
    begin
      closed := False;
      if rm <> '' then
      begin
        Exec(rm, '!DeactivateConfig "Loopscape\Settings"', '', SW_HIDE, ewWaitUntilTerminated, rc);
        for i := 1 to 25 do
        begin
          if not OldPanelActiveInIni and not OldPanelWindowOpen then
          begin
            closed := True;
            Break;
          end;
          Sleep(200);
        end;
      end;
    end;
  end
  else if FileExists(ini) then
    DeleteIniSection('Loopscape\Settings', ini);   // so Rainmeter doesn't try to open it at its next start
  if not closed then
  begin
    Log('The old settings panel is still open; leaving it for the next update');
    Exit;
  end;
  // only the files it shipped with: anything else someone put there stays (and keeps the folder)
  DeleteFile(dir + '\Settings.ini');
  DeleteFile(dir + '\settings.lua');
  if DirExists(dir) and not RemoveDir(dir) then Log('Kept the old settings panel''s folder, which holds other files: ' + dir);
  DeleteFile(SkinDir + '\@Resources\Layout\Settings.inc');
end;

#ifdef UpdateOnly
// The update installer has no videos or stills, so it refuses to run where Loopscape isn't installed yet
function InitializeSetup: Boolean;
var
  where: String;
begin
  Result := RegQueryStringValue(HKCU, '{#UninstallKey}', 'InstallLocation', where) and
            FileExists(AddBackslash(where) + 'Loopscape.exe');
  if not Result then
    SuppressibleMsgBox('This installer updates Loopscape, which isn''t installed on this PC yet. Download ' +
      'Loopscape-Setup-{#AppVersion}.exe from the same release to install it.', mbError, MB_OK, IDOK);
end;

#endif
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  BackupUserFiles;
  StoppedLoopscape := FileExists(ExpandConstant('{app}\Loopscape.exe'));
  StopLoopscape;
  MigrateLaptopInfo;
  MigrateLayouts(SkinDir);
  Result := '';
end;

// Setup ends: if it stopped Loopscape (or Rainmeter) for an upgrade that didn't finish (an error, or Update
// Loopscape's silent run failing), start them again. Setup has rolled the program files back by then, so the
// version that was running comes back instead of leaving the desktop without its wallpaper until the next sign-in.
procedure DeinitializeSetup;
var
  rc: Integer;
  rm: String;
begin
  if UpgradeDone then Exit;
  if StoppedLoopscape and FileExists(ExpandConstant('{app}\Loopscape.exe')) then
  begin
    Log('Setup didn''t finish: starting the Loopscape that was running again');
    ExecAsOriginalUser(ExpandConstant('{app}\Loopscape.exe'), '', '', SW_SHOWNORMAL, ewNoWait, rc);
  end;
  rm := RainmeterExe;
  if StoppedRainmeter and (rm <> '') and not RainmeterRunning then
    ExecAsOriginalUser(rm, '', '', SW_SHOWNORMAL, ewNoWait, rc);
end;

// Rainmeter.ini: the widgets the settings window has on, active. Written before Rainmeter first runs, so a fresh
// Rainmeter starts with these widgets instead of its sample skins.
procedure ActivateWidgetsInIni;
var
  ini: String;
  names: TArrayOfString;
  i: Integer;
begin
  ini := RainmeterIni;
  if not FileExists(ini) then
  begin
    ForceDirectories(ExtractFileDir(ini));
    SaveStringToFile(ini, '[Rainmeter]' + #13#10 + #13#10, False);
  end;
  names := Widgets;
  for i := 0 to GetArrayLength(names) - 1 do
    if WidgetShown(names[i]) then SetIniString('Loopscape\' + names[i], 'Active', '1', ini);
end;

procedure WriteDownloadList;
var
  names: TArrayOfString;
  i: Integer;
  list, path: String;
begin
  names := ['spectrum', 'halftone', 'bluesky', 'sunset', 'dunes', 'lake', 'pastel', 'crt',
            'hills', 'city', 'balloons', 'spectrumglow', 'halftoneglow', 'risowaves', 'tealclouds',
            'nightclouds', 'nebula', 'moon', 'embers', 'deepsea', 'rain', 'bounce',
            'rings', 'eclipse', 'pond', 'radar', 'street'];
  list := '';
  for i := 0 to GetArrayLength(names) - 1 do
    if WizardIsComponentSelected('dl\' + names[i]) then list := list + names[i] + #13#10;
  path := ExpandConstant('{%USERPROFILE}\Loopscape\download-styles.txt');
  if list <> '' then SaveStringToFile(path, list, False)
  else DeleteFile(path);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  rc, i: Integer;
  city, rm: String;
  names: TArrayOfString;
begin
  if CurStep <> ssPostInstall then Exit;
  UpgradeDone := True;   // the files are in place; this step starts Loopscape and Rainmeter itself
  // Loopscape.ini and Settings.inc kept from an older version: add the settings this version introduced, keeping
  // the user's values (wallpaper\Loopscape\DefaultSettings.cs; the same code runs when Loopscape starts)
  Exec(ExpandConstant('{app}\Loopscape.exe'), '--merge-settings', '', SW_HIDE, ewWaitUntilTerminated, rc);

  // weather city (letters, digits, spaces and , . ' - are all WeatherFetch uses)
  // (only with the widgets: a page skipped for them would write its empty answer)
  if WidgetsHere and WidgetsWanted then
  begin
    city := Trim(CityPage.Values[0]);
    if city <> '' then SetIniString('Variables', 'WeatherCity', city, SettingsInc);
    if UseWindowsLocation.Checked then SetIniString('Variables', 'WeatherLocation', 'windows', SettingsInc)
    else SetIniString('Variables', 'WeatherLocation', 'city', SettingsInc);
  end;

  // start with Windows. A silent run is Update Loopscape installing a new version (wallpaper\Loopscape\InstallerUpdate.cs): the tray
  // menu's Start with Windows may have changed since the first setup, so leave it as it is
  if not WizardSilent then
  begin
    if WizardIsTaskSelected('autostart') then
      RegWriteStringValue(HKCU, '{#RunKey}', 'Loopscape', '"' + ExpandConstant('{app}\Loopscape.exe') + '"')
    else
      RegDeleteValue(HKCU, '{#RunKey}', 'Loopscape');
  end;

  // widgets
  if WidgetsHere and not RainmeterRunning then ActivateWidgetsInIni;
#ifdef BundleRainmeter
  if WizardIsTaskSelected('rainmeter') then
  begin
    WizardForm.StatusLabel.Caption := 'Installing Rainmeter...';
    // Rainmeter's official installer, silent, starting with Windows; it asks for administrator permission itself
    if not ShellExec('', ExpandConstant('{app}\redist\Rainmeter-setup.exe'), '/S /AUTOSTARTUP=1', '', SW_SHOW, ewWaitUntilTerminated, rc) then
      MsgBox('Rainmeter could not be installed (' + SysErrorMessage(rc) + '). The wallpaper works without it; ' +
             'get Rainmeter from rainmeter.net for the widgets.', mbInformation, MB_OK);
  end;
#endif
  RemoveOldSettingsPanel;
  rm := RainmeterExe;
  if (rm <> '') and WidgetsHere then
  begin
    if RainmeterRunning then
    begin
      // a running Rainmeter only knows the skin folders it found at start: rescan so it sees new widgets
      Exec(rm, '!RefreshApp', '', SW_HIDE, ewWaitUntilTerminated, rc);
      Sleep(1500);
      names := Widgets;
      for i := 0 to GetArrayLength(names) - 1 do
        if WidgetShown(names[i]) then
          Exec(rm, '!ActivateConfig "Loopscape\' + names[i] + '" "' + names[i] + '.ini"', '', SW_HIDE, ewWaitUntilTerminated, rc);
    end
    else
    begin
      ActivateWidgetsInIni;   // again: Rainmeter's installer may have written its own
      ExecAsOriginalUser(rm, '', '', SW_SHOWNORMAL, ewNoWait, rc);
    end;
  end;

  // styles to download (Loopscape reads download-styles.txt when it starts and deletes it once they're all on disk).
  // Not on a silent update: the styles picked or skipped since then stay as they are.
  if not WizardSilent then WriteDownloadList;

  // the wallpaper
  ExecAsOriginalUser(ExpandConstant('{app}\Loopscape.exe'), '', '', SW_SHOWNORMAL, ewNoWait, rc);
end;

function InitializeUninstall: Boolean;
var
  rc, i: Integer;
  rm, ini: String;
  names: TArrayOfString;
begin
  StopLoopscape;
  rm := RainmeterExe;
  names := Widgets;
  SetArrayLength(names, GetArrayLength(names) + 3);
  names[GetArrayLength(names) - 3] := 'Settings';
  names[GetArrayLength(names) - 2] := 'SnapGuides';
  names[GetArrayLength(names) - 1] := 'ViewMenu';
  if (rm <> '') and RainmeterRunning then
  begin
    for i := 0 to GetArrayLength(names) - 1 do
      Exec(rm, '!DeactivateConfig "Loopscape\' + names[i] + '"', '', SW_HIDE, ewWaitUntilTerminated, rc);
    Sleep(1000);   // let Rainmeter release the skin's fonts
  end
  else
  begin
    ini := RainmeterIni;
    if FileExists(ini) then
      for i := 0 to GetArrayLength(names) - 1 do
        if IniKeyExists('Loopscape\' + names[i], 'Active', ini) then
          SetIniString('Loopscape\' + names[i], 'Active', '0', ini);
  end;
  RegDeleteValue(HKCU, '{#RunKey}', 'Loopscape');
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  // what Loopscape and the widgets share while they run (%LOCALAPPDATA%\Loopscape): nothing to keep
  DelTree(ExpandConstant('{localappdata}\Loopscape'), True, True, True);
  if SuppressibleMsgBox('Also delete your wallpaper videos and widget settings?' + #13#10 + #13#10 +
       ExpandConstant('{%USERPROFILE}\Loopscape') + #13#10 + ExpandConstant('{userdocs}\Rainmeter\Skins\Loopscape') + #13#10 + #13#10 +
       'Choose No to keep them for a later reinstall.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
  begin
    DelTree(ExpandConstant('{%USERPROFILE}\Loopscape'), True, True, True);
    DelTree(ExpandConstant('{userdocs}\Rainmeter\Skins\Loopscape'), True, True, True);
  end;
  // Rainmeter itself stays installed (it may run other skins); remove it from Settings > Apps if you like
end;
