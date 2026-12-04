#define MyAppName "TweakHub"
#define MyAppVersion GetStringFileInfo("..\publish-standalone\TweakHub.exe", "ProductVersion")
#define MyAppPublisher "PrimeBuild-pc"
#define MyAppExeName "TweakHub.exe"

[Setup]
AppId={{9A5F5DA6-6E2B-4D45-9B6E-5B1F7B2E2C2F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputDir=Output
OutputBaseFilename={#MyAppName}-Setup-{#MyAppVersion}
Compression=lzma
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

SetupIconFile=..\ico.ico
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"

[CustomMessages]
english.CreateDesktopIcon=Create a &desktop icon
english.AdditionalIcons=Additional icons:
english.LaunchApp=Launch {#MyAppName}
english.RemoveData=Uninstalling TweakHub deletes this account's settings, playbooks, and local undo backups. Restore any Windows changes you want to undo, and export anything you want to keep before continuing.
russian.CreateDesktopIcon=Создать значок на &рабочем столе
russian.AdditionalIcons=Дополнительные значки:
russian.LaunchApp=Запустить {#MyAppName}
russian.RemoveData=При удалении TweakHub будут удалены настройки, сценарии и локальные резервные копии этой учётной записи. Сначала отмените нужные изменения Windows и экспортируйте данные, которые хотите сохранить.
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式(&D)
chinesesimplified.AdditionalIcons=附加图标：
chinesesimplified.LaunchApp=启动 {#MyAppName}
chinesesimplified.RemoveData=卸载 TweakHub 将删除此帐户的设置、操作手册和本地撤销备份。继续之前，请还原需要撤销的 Windows 更改并导出要保留的数据。
spanish.CreateDesktopIcon=Crear un icono en el &escritorio
spanish.AdditionalIcons=Iconos adicionales:
spanish.LaunchApp=Iniciar {#MyAppName}
spanish.RemoveData=Al desinstalar TweakHub se eliminarán los ajustes, los planes de acciones y las copias locales de esta cuenta. Antes de continuar, revierte los cambios de Windows que quieras deshacer y exporta los datos que quieras conservar.
italian.CreateDesktopIcon=Crea un'icona sul &desktop
italian.AdditionalIcons=Icone aggiuntive:
italian.LaunchApp=Avvia {#MyAppName}
italian.RemoveData=La disinstallazione di TweakHub elimina impostazioni, playbook e backup di ripristino locali di questo account. Prima di continuare, ripristina le modifiche a Windows che vuoi annullare ed esporta i dati che vuoi conservare.
japanese.CreateDesktopIcon=デスクトップ アイコンを作成(&D)
japanese.AdditionalIcons=追加アイコン:
japanese.LaunchApp={#MyAppName} を起動
japanese.RemoveData=TweakHub をアンインストールすると、このアカウントの設定、プレイブック、復元用のローカルバックアップが削除されます。続行する前に、元に戻したい Windows の変更を復元し、残しておきたいデータをエクスポートしてください。
polish.CreateDesktopIcon=Utwórz ikonę na &pulpicie
polish.AdditionalIcons=Dodatkowe ikony:
polish.LaunchApp=Uruchom {#MyAppName}
polish.RemoveData=Odinstalowanie TweakHub usuwa ustawienia, playbooki i lokalne kopie zapasowe do przywracania zmian dla tego konta. Przed kontynuowaniem przywróć zmiany w systemie Windows, które chcesz cofnąć, i wyeksportuj dane, które chcesz zachować.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish-standalone\*"; DestDir: "{app}"; Excludes: "portable.flag,Data\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Apps"
Type: files; Name: "{win}\Temp\TweakHub-Installed-????????????????????????????????.ps1"
Type: files; Name: "{win}\Temp\TweakHub-Installed-????????????????????????????????.cmd"

[Code]
function InitializeUninstall(): Boolean;
begin
  Result := True;
  if not UninstallSilent() then
    Result := MsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_OKCANCEL or MB_DEFBUTTON2) = IDOK;
end;

// [UninstallDelete] expands {userappdata} and {localappdata} at install time, so it would clean the account
// that installed TweakHub. Expanding them here cleans the account that runs the uninstaller instead.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Local: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  DelTree(ExpandConstant('{userappdata}\TweakHub'), True, True, True);
  Local := ExpandConstant('{localappdata}\TweakHub');
  DelTree(Local + '\Temp', True, True, True);
  DelTree(Local + '\pending-restarts.json*', False, True, False);
  DelTree(Local + '\usb-connectors.json*', False, True, False);
  DeleteFile(Local + '\crash.log');
  RemoveDir(Local);
end;
