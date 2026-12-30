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
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "hebrew"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "hungarian"; MessagesFile: "compiler:Languages\Hungarian.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"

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
french.CreateDesktopIcon=Créer une icône sur le &Bureau
french.AdditionalIcons=Icônes supplémentaires :
french.LaunchApp=Lancer {#MyAppName}
french.RemoveData=La désinstallation de TweakHub supprime les paramètres, les playbooks et les sauvegardes d’annulation locales de ce compte. Avant de continuer, restaurez les modifications de Windows que vous voulez annuler et exportez les données à conserver.
german.CreateDesktopIcon=&Desktopsymbol erstellen
german.AdditionalIcons=Zusätzliche Symbole:
german.LaunchApp={#MyAppName} starten
german.RemoveData=Beim Deinstallieren von TweakHub werden die Einstellungen, Playbooks und lokalen Rückgängig-Sicherungen dieses Kontos gelöscht. Machen Sie vorher die Windows-Änderungen rückgängig, die Sie zurücknehmen möchten, und exportieren Sie alles, was Sie behalten wollen.
hebrew.CreateDesktopIcon=צור סמל ב&שולחן העבודה
hebrew.AdditionalIcons=סמלים נוספים:
hebrew.LaunchApp=הפעל את {#MyAppName}
hebrew.RemoveData=הסרת TweakHub מוחקת את ההגדרות, ספרי הפעולות וגיבויי הביטול המקומיים של חשבון זה. לפני שתמשיך, שחזר את השינויים ב-Windows שברצונך לבטל וייצא את הנתונים שברצונך לשמור.
korean.CreateDesktopIcon=바탕 화면 아이콘 만들기(&D)
korean.AdditionalIcons=추가 아이콘:
korean.LaunchApp={#MyAppName} 실행
korean.RemoveData=TweakHub를 제거하면 이 계정의 설정, 플레이북, 로컬 실행 취소 백업이 삭제됩니다. 계속하기 전에 되돌리려는 Windows 변경 사항을 복원하고 보관할 데이터를 내보내세요.
brazilianportuguese.CreateDesktopIcon=Criar um ícone na &área de trabalho
brazilianportuguese.AdditionalIcons=Ícones adicionais:
brazilianportuguese.LaunchApp=Iniciar {#MyAppName}
brazilianportuguese.RemoveData=Desinstalar o TweakHub exclui as configurações, os playbooks e os backups locais de reversão desta conta. Antes de continuar, reverta as alterações do Windows que quiser desfazer e exporte os dados que quiser manter.
turkish.CreateDesktopIcon=&Masaüstü simgesi oluştur
turkish.AdditionalIcons=Ek simgeler:
turkish.LaunchApp={#MyAppName} uygulamasını başlat
turkish.RemoveData=TweakHub kaldırıldığında bu hesabın ayarları, playbook’ları ve yerel geri alma yedekleri silinir. Devam etmeden önce geri almak istediğiniz Windows değişikliklerini geri yükleyin ve saklamak istediğiniz verileri dışa aktarın.
arabic.CreateDesktopIcon=إنشاء أيقونة على &سطح المكتب
arabic.AdditionalIcons=أيقونات إضافية:
arabic.LaunchApp=تشغيل {#MyAppName}
arabic.RemoveData=يؤدي إلغاء تثبيت TweakHub إلى حذف إعدادات هذا الحساب وأدلة الإجراءات ونسخ التراجع الاحتياطية المحلية. قبل المتابعة، استعد تغييرات Windows التي تريد التراجع عنها وصدّر البيانات التي تريد الاحتفاظ بها.
hungarian.CreateDesktopIcon=Parancsikon létrehozása az &Asztalon
hungarian.AdditionalIcons=További ikonok:
hungarian.LaunchApp={#MyAppName} indítása
hungarian.RemoveData=A TweakHub eltávolítása törli a fiók beállításait, forgatókönyveit és helyi visszavonási mentéseit. A folytatás előtt állítsa vissza a visszavonni kívánt Windows-módosításokat, és exportálja a megtartandó adatokat.
ukrainian.CreateDesktopIcon=Створити значок на &робочому столі
ukrainian.AdditionalIcons=Додаткові значки:
ukrainian.LaunchApp=Запустити {#MyAppName}
ukrainian.RemoveData=Видалення TweakHub стирає налаштування, плейбуки та локальні резервні копії для скасування змін цього облікового запису. Перш ніж продовжити, відновіть зміни Windows, які хочете скасувати, і експортуйте дані, які хочете зберегти.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish-standalone\*"; DestDir: "{app}"; Excludes: "portable.flag,Data\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent
; The in-app updater installs silently, which skips the entry above. It passes /RESTARTAPPLICATIONS, so reopen the app then and only then.
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent runasoriginaluser; Check: RestartRequested

[UninstallRun]
; Removes the HP charge limit task and lets the battery charge normally again. Same argument as App.UninstallCleanupArgument.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--uninstall-cleanup"; Flags: runhidden waituntilterminated; RunOnceId: "Cleanup"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Apps"
Type: files; Name: "{win}\Temp\TweakHub-Installed-????????????????????????????????.ps1"
Type: files; Name: "{win}\Temp\TweakHub-Installed-????????????????????????????????.cmd"

[Code]
function RestartRequested(): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/RESTARTAPPLICATIONS') = 0 then Result := True;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  if not UninstallSilent() then
    Result := MsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_OKCANCEL or MB_DEFBUTTON2) = IDOK;
end;

// "Open without the UAC prompt" registers one task per account. Same prefix as ElevatedLaunch.TaskPrefix.
procedure RemoveLaunchTasks();
var
  Service, Folder, Tasks: Variant;
  Name: String;
  I: Integer;
begin
  try
    Service := CreateOleObject('Schedule.Service');
    Service.Connect();
    Folder := Service.GetFolder('\');
    Tasks := Folder.GetTasks(1); // 1: hidden tasks too
    for I := Tasks.Count downto 1 do
    begin
      Name := Tasks.Item(I).Name;
      if Pos('TweakHub_Launch_', Name) = 1 then
        Folder.DeleteTask(Name, 0);
    end;
  except
    Log('Launch tasks not removed: ' + GetExceptionMessage);
  end;
end;

// Battery reminders, one task per account. They would start a TweakHub that is no longer there.
procedure RemoveReminderTasks();
var
  Service, Folder, Tasks: Variant;
  Name: String;
  I: Integer;
begin
  try
    Service := CreateOleObject('Schedule.Service');
    Service.Connect();
    Folder := Service.GetFolder('\TweakHub');
    Tasks := Folder.GetTasks(1);
    for I := Tasks.Count downto 1 do
    begin
      Name := Tasks.Item(I).Name;
      if Pos('BatteryReminder-', Name) = 1 then
        Folder.DeleteTask(Name, 0);
    end;
    if (Folder.GetTasks(1).Count = 0) and (Folder.GetFolders(0).Count = 0) then
      Service.GetFolder('\').DeleteFolder('TweakHub', 0);
  except
    Log('Reminder tasks not removed: ' + GetExceptionMessage);
  end;
end;

// [UninstallDelete] expands {userappdata} and {localappdata} at install time, so it would clean the account
// that installed TweakHub. Expanding them here cleans the account that runs the uninstaller instead.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Local: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RemoveLaunchTasks();
    RemoveReminderTasks();
  end;
  if CurUninstallStep <> usPostUninstall then Exit;
  DelTree(ExpandConstant('{userappdata}\TweakHub'), True, True, True);
  Local := ExpandConstant('{localappdata}\TweakHub');
  DelTree(Local + '\Temp', True, True, True);
  DelTree(Local + '\pending-restarts.json*', False, True, False);
  DelTree(Local + '\usb-connectors.json*', False, True, False);
  DelTree(Local + '\machine-script-history.json*', False, True, False);
  DeleteFile(Local + '\crash.log');
  // Only the torlink copies TweakHub installed: anything else in Tools stays.
  DelTree(Local + '\Tools\torlnk@*', False, True, True);
  RemoveDir(Local + '\Tools');
  RemoveDir(Local);
end;
