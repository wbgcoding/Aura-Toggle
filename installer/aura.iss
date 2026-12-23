; Inno Setup script for Aura Toggle.
;
; Built through build.bat, which publishes the x64 exe and packs it into the installer:
;
;   build.bat installer
;
; The installed build is framework dependent, so it needs the .NET 10 Desktop Runtime. Rather
; than carrying a copy of the runtime in every download - which is what made this setup 63 MB -
; it checks for it and offers to fetch it from Microsoft, once, on the machines that lack it.

#ifndef AppVersion
  #define AppVersion "1.7.3"
#endif

#define AppName "Aura Toggle"
#define AppExe "AuraToggle.exe"
#define AppPublisher "BGCoding"
#define AppUrl "https://github.com/wbgcoding/Aura-Toggle"
#define SetupName "AuraToggle-Setup-" + AppVersion

[Setup]
AppId={{8E5C1F42-6A1D-4A0B-9C3F-2B7E4D9A1C55}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppCopyright=© 2026 BGCoding
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename={#SetupName}
SetupIconFile=..\assets\aura.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

; Per machine into Program Files by default, but the user may choose "just for me" instead,
; which installs into the profile and needs no elevation at all.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
; The strongest setting Inno offers. Measured: this is saturated - lzma2/max produces a file
; within a dozen bytes of it. What is left of the download is the Inno engine itself, not the
; program.
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern

; Windows 10 and newer only.
MinVersion=10.0

; Both checkboxes on the tasks page start off, every time, and "start with Windows" in
; particular. Setup remembers which tasks were ticked last time and re-ticks them by default,
; which measured out as a box that stays checked on every later install once it was ticked once -
; the value it reads back sits under "Inno Setup: Selected Tasks" in the uninstall key. Turning
; that memory off is what makes the [Tasks] flags below mean what they say. Someone re-running the
; setup to update ticks it again if they want it; nobody gets it switched on without noticing.
UsePreviousTasks=no

; Offers to close a running copy instead of failing, and restores it afterwards.
CloseApplications=yes
RestartApplications=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; Setup's own "Select Setup Language" dialog is off, and the language follows the Windows display
; language instead. Not a preference: that dialog is put on screen by the setup engine before any
; line of the [Code] section below runs, so nothing here can raise it - and it was the window that
; came up behind whatever the user was looking at, which made the whole setup look like it never
; started. Measured on the test VM: the dialog sat third in the z-order while the window that
; launched it kept the foreground. With the dialog gone the wizard is the first window Setup shows,
; and InitializeWizard raises that one. A different language than the system's is still available
; through /LANG=<code> - documented in the README next to the silent-install switches.
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage

[Languages]
; The same ten languages the application itself speaks, in the same order. Codes match the ones in
; Strings.cs, so the setup and the program it installs come up in the same language.
;
; The licence page carries a plain-language preamble in front of the MIT text: what the licence
; allows, what the tool does to the board and who the trademarks belong to. The MIT text alone
; answers none of the questions somebody actually has at that point in a setup. That preamble is
; written and reviewed in English and German only - a legal text is worth nothing if nobody can
; vouch for the wording - so the other eight languages get the English licence file. Their setup
; is translated; the licence page is not.
;
; Simplified Chinese is the one language Inno Setup ships no translation for, so the message file
; for it belongs to this project and sits next to this script rather than under "compiler:". It
; follows Default.isl key for key; anything missing there falls back to English.
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "license-en.txt"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"; LicenseFile: "license-de.txt"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"; LicenseFile: "license-en.txt"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"; LicenseFile: "license-en.txt"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"; LicenseFile: "license-en.txt"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"; LicenseFile: "license-en.txt"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"; LicenseFile: "license-en.txt"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"; LicenseFile: "license-en.txt"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"; LicenseFile: "license-en.txt"
Name: "zh"; MessagesFile: "ChineseSimplified.isl"; LicenseFile: "license-en.txt"

[CustomMessages]
en.AutoStart=Start Aura Toggle when Windows starts
en.CloseAppFirst=Aura Toggle is still running. Close it (right-click the icon in the notification area, Exit) and click OK to continue.
en.DesktopIcon=Create a desktop shortcut
en.OtherInstall=Aura Toggle is already installed in another folder:%n%1%n%nUninstall that copy before installing here? Your settings and presets are kept.%n%nYes: uninstall it%nNo: keep both copies%nCancel: go back
en.OtherUninstallFailed=The copy in %1 could not be uninstalled. Setup continues; you can remove it later in the Windows settings.
en.RemoveSettings=Also delete your settings, presets and channel names? (%1)
en.RuntimeAsk=Aura Toggle needs the Microsoft .NET 10 Desktop Runtime, which this PC does not have yet.%n%nDownload it from Microsoft and install it now? It is about 60 MB and takes a minute.
en.RuntimeDownloading=Downloading the .NET 10 Desktop Runtime... %1%%
en.RuntimeInstalling=Installing the .NET 10 Desktop Runtime...
en.RuntimeDeclined=Aura Toggle cannot run without the .NET 10 Desktop Runtime, so nothing was installed.
en.RuntimeFailed=The .NET 10 Desktop Runtime could not be installed. Install it by hand from https://dotnet.microsoft.com/download/dotnet/10.0 and run this setup again.
de.AutoStart=Aura Toggle mit Windows starten
de.CloseAppFirst=Aura Toggle läuft noch. Beende es (Rechtsklick auf das Symbol im Infobereich, Beenden) und klicke auf OK, um fortzufahren.
de.DesktopIcon=Verknüpfung auf dem Desktop anlegen
de.OtherInstall=Aura Toggle ist bereits in einem anderen Ordner installiert:%n%1%n%nDiese Installation vorher deinstallieren? Deine Einstellungen und Presets bleiben erhalten.%n%nJa: deinstallieren%nNein: beide behalten%nAbbrechen: zurück
de.OtherUninstallFailed=Die Installation in %1 konnte nicht deinstalliert werden. Das Setup macht trotzdem weiter; du kannst sie später in den Windows-Einstellungen entfernen.
de.RemoveSettings=Auch deine Einstellungen, Presets und Kanalnamen löschen? (%1)
de.RuntimeAsk=Aura Toggle benötigt die Microsoft .NET 10 Desktop Runtime, die auf diesem PC noch fehlt.%n%nJetzt von Microsoft herunterladen und installieren? Das sind etwa 60 MB und dauert eine Minute.
de.RuntimeDownloading=.NET 10 Desktop Runtime wird heruntergeladen... %1%%
de.RuntimeInstalling=.NET 10 Desktop Runtime wird installiert...
de.RuntimeDeclined=Ohne die .NET 10 Desktop Runtime kann Aura Toggle nicht laufen, es wurde nichts installiert.
de.RuntimeFailed=Die .NET 10 Desktop Runtime konnte nicht installiert werden. Installiere sie von Hand über https://dotnet.microsoft.com/download/dotnet/10.0 und starte dieses Setup erneut.
es.AutoStart=Iniciar Aura Toggle al iniciar Windows
es.CloseAppFirst=Aura Toggle sigue en ejecución. Ciérrelo (clic derecho en el icono del área de notificación, Salir) y haga clic en Aceptar para continuar.
es.DesktopIcon=Crear un acceso directo en el escritorio
es.OtherInstall=Aura Toggle ya está instalado en otra carpeta:%n%1%n%n¿Desinstalar esa copia antes de instalar aquí? La configuración y los preajustes se conservan.%n%nSí: desinstalarla%nNo: conservar ambas%nCancelar: volver
es.OtherUninstallFailed=No se pudo desinstalar la copia de %1. La instalación continúa; puede quitarla más tarde desde la configuración de Windows.
es.RemoveSettings=¿Eliminar también la configuración, los preajustes y los nombres de canal? (%1)
es.RuntimeAsk=Aura Toggle necesita Microsoft .NET 10 Desktop Runtime, que este equipo aún no tiene.%n%n¿Desea descargarlo de Microsoft e instalarlo ahora? Ocupa unos 60 MB y tarda un minuto.
es.RuntimeDownloading=Descargando .NET 10 Desktop Runtime... %1%%
es.RuntimeInstalling=Instalando .NET 10 Desktop Runtime...
es.RuntimeDeclined=Aura Toggle no puede ejecutarse sin .NET 10 Desktop Runtime, por lo que no se instaló nada.
es.RuntimeFailed=No se pudo instalar .NET 10 Desktop Runtime. Instálelo manualmente desde https://dotnet.microsoft.com/download/dotnet/10.0 y ejecute de nuevo este instalador.
pt.AutoStart=Iniciar o Aura Toggle com o Windows
pt.CloseAppFirst=O Aura Toggle ainda está em execução. Feche-o (clique com o botão direito no ícone da área de notificação, Sair) e clique em OK para continuar.
pt.DesktopIcon=Criar atalho na área de trabalho
pt.OtherInstall=O Aura Toggle já está instalado em outra pasta:%n%1%n%nDesinstalar essa cópia antes de instalar aqui? Suas configurações e predefinições são mantidas.%n%nSim: desinstalar%nNão: manter as duas%nCancelar: voltar
pt.OtherUninstallFailed=Não foi possível desinstalar a cópia em %1. A instalação continua; você pode removê-la depois nas configurações do Windows.
pt.RemoveSettings=Também excluir configurações, predefinições e nomes de canais? (%1)
pt.RuntimeAsk=O Aura Toggle precisa do Microsoft .NET 10 Desktop Runtime, que este PC ainda não tem.%n%nDeseja baixá-lo da Microsoft e instalá-lo agora? Ele tem cerca de 60 MB e leva um minuto.
pt.RuntimeDownloading=Baixando o .NET 10 Desktop Runtime... %1%%
pt.RuntimeInstalling=Instalando o .NET 10 Desktop Runtime...
pt.RuntimeDeclined=O Aura Toggle não pode ser executado sem o .NET 10 Desktop Runtime, portanto nada foi instalado.
pt.RuntimeFailed=Não foi possível instalar o .NET 10 Desktop Runtime. Instale-o manualmente em https://dotnet.microsoft.com/download/dotnet/10.0 e execute esta instalação novamente.
it.AutoStart=Avvia Aura Toggle all'avvio di Windows
it.CloseAppFirst=Aura Toggle è ancora in esecuzione. Chiuderlo (clic destro sull'icona nell'area di notifica, Esci) e fare clic su OK per continuare.
it.DesktopIcon=Crea un collegamento sul desktop
it.OtherInstall=Aura Toggle è già installato in un'altra cartella:%n%1%n%nDisinstallare quella copia prima di installare qui? Impostazioni e preimpostazioni vengono mantenute.%n%nSì: disinstallarla%nNo: mantenerle entrambe%nAnnulla: tornare indietro
it.OtherUninstallFailed=Impossibile disinstallare la copia in %1. L'installazione prosegue; è possibile rimuoverla in seguito dalle impostazioni di Windows.
it.RemoveSettings=Eliminare anche impostazioni, preimpostazioni e nomi dei canali? (%1)
it.RuntimeAsk=Aura Toggle richiede Microsoft .NET 10 Desktop Runtime, che non è ancora presente in questo PC.%n%nScaricarlo da Microsoft e installarlo ora? Occupa circa 60 MB e richiede un minuto.
it.RuntimeDownloading=Download di .NET 10 Desktop Runtime in corso... %1%%
it.RuntimeInstalling=Installazione di .NET 10 Desktop Runtime in corso...
it.RuntimeDeclined=Aura Toggle non può essere eseguito senza .NET 10 Desktop Runtime, quindi non è stato installato nulla.
it.RuntimeFailed=Impossibile installare .NET 10 Desktop Runtime. Installarlo manualmente da https://dotnet.microsoft.com/download/dotnet/10.0 ed eseguire nuovamente questo programma di installazione.
nl.AutoStart=Aura Toggle starten wanneer Windows wordt gestart
nl.CloseAppFirst=Aura Toggle wordt nog uitgevoerd. Sluit het af (klik met de rechtermuisknop op het pictogram in het systeemvak, Afsluiten) en klik op OK om door te gaan.
nl.DesktopIcon=Een snelkoppeling op het bureaublad maken
nl.OtherInstall=Aura Toggle is al in een andere map geïnstalleerd:%n%1%n%nDie kopie eerst verwijderen voordat hier wordt geïnstalleerd? Je instellingen en voorinstellingen blijven behouden.%n%nJa: verwijderen%nNee: beide houden%nAnnuleren: terug
nl.OtherUninstallFailed=De kopie in %1 kon niet worden verwijderd. De installatie gaat verder; je kunt deze later via de Windows-instellingen verwijderen.
nl.RemoveSettings=Ook instellingen, voorinstellingen en kanaalnamen verwijderen? (%1)
nl.RuntimeAsk=Aura Toggle heeft Microsoft .NET 10 Desktop Runtime nodig, maar deze pc beschikt daar nog niet over.%n%nNu downloaden van Microsoft en installeren? Dit is ongeveer 60 MB en duurt een minuut.
nl.RuntimeDownloading=.NET 10 Desktop Runtime wordt gedownload... %1%%
nl.RuntimeInstalling=.NET 10 Desktop Runtime wordt geïnstalleerd...
nl.RuntimeDeclined=Aura Toggle kan niet worden uitgevoerd zonder .NET 10 Desktop Runtime, dus er is niets geïnstalleerd.
nl.RuntimeFailed=De .NET 10 Desktop Runtime kon niet worden geïnstalleerd. Installeer deze handmatig via https://dotnet.microsoft.com/download/dotnet/10.0 en voer deze installatie opnieuw uit.
pl.AutoStart=Uruchamiaj Aura Toggle razem z Windows
pl.CloseAppFirst=Aura Toggle nadal działa. Zamknij go (kliknij prawym przyciskiem ikonę w obszarze powiadomień, Zakończ) i kliknij OK, aby kontynuować.
pl.DesktopIcon=Utwórz skrót na pulpicie
pl.OtherInstall=Aura Toggle jest już zainstalowany w innym folderze:%n%1%n%nOdinstalować tę kopię przed instalacją tutaj? Ustawienia i presety zostaną zachowane.%n%nTak: odinstaluj%nNie: zachowaj obie%nAnuluj: wróć
pl.OtherUninstallFailed=Nie udało się odinstalować kopii w %1. Instalacja jest kontynuowana; możesz ją później usunąć w ustawieniach Windows.
pl.RemoveSettings=Usunąć też ustawienia, presety i nazwy kanałów? (%1)
pl.RuntimeAsk=Aura Toggle wymaga składnika Microsoft .NET 10 Desktop Runtime, którego nie ma jeszcze na tym komputerze.%n%nPobrać go z Microsoft i zainstalować teraz? Ma około 60 MB, a instalacja zajmuje minutę.
pl.RuntimeDownloading=Pobieranie .NET 10 Desktop Runtime... %1%%
pl.RuntimeInstalling=Instalowanie .NET 10 Desktop Runtime...
pl.RuntimeDeclined=Aura Toggle nie może działać bez .NET 10 Desktop Runtime, więc nic nie zostało zainstalowane.
pl.RuntimeFailed=Nie udało się zainstalować .NET 10 Desktop Runtime. Zainstaluj go ręcznie ze strony https://dotnet.microsoft.com/download/dotnet/10.0, a następnie uruchom ten instalator ponownie.
tr.AutoStart=Windows başladığında Aura Toggle'ı başlat
tr.CloseAppFirst=Aura Toggle hâlâ çalışıyor. Kapatın (bildirim alanındaki simgeye sağ tıklayın, Çıkış) ve devam etmek için Tamam'a tıklayın.
tr.DesktopIcon=Masaüstünde kısayol oluştur
tr.OtherInstall=Aura Toggle zaten başka bir klasörde yüklü:%n%1%n%nBuraya yüklemeden önce o kopya kaldırılsın mı? Ayarlarınız ve ön ayarlarınız korunur.%n%nEvet: kaldır%nHayır: ikisini de tut%nİptal: geri dön
tr.OtherUninstallFailed=%1 içindeki kopya kaldırılamadı. Kurulum devam ediyor; onu daha sonra Windows ayarlarından kaldırabilirsiniz.
tr.RemoveSettings=Ayarlar, ön ayarlar ve kanal adları da silinsin mi? (%1)
tr.RuntimeAsk=Aura Toggle, bu bilgisayarda henüz bulunmayan Microsoft .NET 10 Desktop Runtime'a ihtiyaç duyar.%n%nMicrosoft'tan indirip şimdi yüklemek ister misiniz? Yaklaşık 60 MB'tır ve bir dakika sürer.
tr.RuntimeDownloading=.NET 10 Desktop Runtime indiriliyor... %%%1
tr.RuntimeInstalling=.NET 10 Desktop Runtime yükleniyor...
tr.RuntimeDeclined=Aura Toggle, .NET 10 Desktop Runtime olmadan çalışamaz; bu nedenle hiçbir şey yüklenmedi.
tr.RuntimeFailed=.NET 10 Desktop Runtime yüklenemedi. https://dotnet.microsoft.com/download/dotnet/10.0 adresinden elle yükleyin ve bu kurulumu yeniden çalıştırın.
ja.AutoStart=Windows の起動時に Aura Toggle を起動する
ja.CloseAppFirst=Aura Toggle はまだ実行中です。通知領域のアイコンを右クリックして［終了］を選び、閉じてから［OK］をクリックして続行してください。
ja.DesktopIcon=デスクトップにショートカットを作成する
ja.OtherInstall=Aura Toggle は既に別のフォルダーにインストールされています:%n%1%n%nここにインストールする前に、そのコピーをアンインストールしますか？ 設定とプリセットは保持されます。%n%n［はい］: アンインストールする%n［いいえ］: 両方残す%n［キャンセル］: 戻る
ja.OtherUninstallFailed=%1 のコピーをアンインストールできませんでした。セットアップは続行します。後で Windows の設定から削除できます。
ja.RemoveSettings=設定、プリセット、チャンネル名も削除しますか？（%1）
ja.RuntimeAsk=Aura Toggle には、この PC にはまだインストールされていない Microsoft .NET 10 Desktop Runtime が必要です。%n%nMicrosoft からダウンロードして今すぐインストールしますか？ 約 60 MB で、1 分ほどかかります。
ja.RuntimeDownloading=.NET 10 Desktop Runtime をダウンロードしています... %1%%
ja.RuntimeInstalling=.NET 10 Desktop Runtime をインストールしています...
ja.RuntimeDeclined=Aura Toggle は .NET 10 Desktop Runtime がないと実行できないため、何もインストールされませんでした。
ja.RuntimeFailed=.NET 10 Desktop Runtime をインストールできませんでした。https://dotnet.microsoft.com/download/dotnet/10.0 から手動でインストールして、このセットアップをもう一度実行してください。
zh.AutoStart=Windows 启动时启动 Aura Toggle
zh.CloseAppFirst=Aura Toggle 仍在运行。请先将其关闭（右键单击通知区域图标，选择“退出”），然后单击“确定”继续。
zh.DesktopIcon=创建桌面快捷方式
zh.OtherInstall=Aura Toggle 已安装在另一个文件夹中：%n%1%n%n在此处安装之前，是否先卸载该副本？您的设置和预设将会保留。%n%n“是”：卸载%n“否”：保留两者%n“取消”：返回
zh.OtherUninstallFailed=无法卸载 %1 中的副本。安装将继续；您可以稍后在 Windows 设置中将其删除。
zh.RemoveSettings=同时删除设置、预设和通道名称吗？（%1）
zh.RuntimeAsk=Aura Toggle 需要此电脑尚未安装的 Microsoft .NET 10 Desktop Runtime。%n%n是否要从 Microsoft 下载并立即安装？它约为 60 MB，只需一分钟。
zh.RuntimeDownloading=正在下载 .NET 10 Desktop Runtime... %1%%
zh.RuntimeInstalling=正在安装 .NET 10 Desktop Runtime...
zh.RuntimeDeclined=Aura Toggle 无法在没有 .NET 10 Desktop Runtime 的情况下运行，因此未安装任何内容。
zh.RuntimeFailed=无法安装 .NET 10 Desktop Runtime。请从 https://dotnet.microsoft.com/download/dotnet/10.0 手动安装，然后再次运行此安装程序。

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutoStart}"; Flags: unchecked

[Files]
Source: "..\dist\{#AppExe}"; DestDir: "{app}"; DestName: "{#AppExe}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
; Never installed to the target machine - only extracted to {tmp} on demand, to check the
; downloaded .NET runtime installer's signature before PrepareToInstall runs it elevated.
Source: "verify-signature.ps1"; DestDir: "{tmp}"; Flags: dontcopy

[InstallDelete]
; Upgrading from 1.0.0, which installed the executable as "aura.exe" and put three entries in the
; Start menu. Without this the old binary stays behind next to the new one - and a Run entry
; written by that version still points at it, so Windows would go on starting the old build at
; logon. The two extra shortcuts were dropped on purpose (see [Icons] below) and have to go with it.
Type: files; Name: "{app}\aura.exe"
Type: files; Name: "{group}\Aura An.lnk"
Type: files; Name: "{group}\Aura Aus.lnk"
; Early 1.0 builds named it "Aura Toggle.exe". The same trap: that build stays behind, a Run
; entry it wrote keeps starting it at logon, and it knows neither custom presets nor "apply and
; close", so the start lighting the user picked in the current version never happens.
Type: files; Name: "{app}\Aura Toggle.exe"

[Icons]
; The application and nothing else: three Start menu entries for a tool whose whole point is one
; switch would be noise - anyone who wants on/off shortcuts can make them from the documented
; -on/-off arguments.
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Per user autostart, matching the switch inside the application itself. Correct for the common
; case (elevating as yourself, same HKCU). If the setup was instead elevated with a *different*
; administrator's credentials, HKCU here is that admin's hive, not the one the app actually runs
; under - the [Run] entry below repeats the same write as the original user to cover that case too.
; No uninsdeletevalue on either entry: a portable copy uses the same value name, and by the time
; of the uninstall it may own the entry. CurUninstallStepChanged removes both only while the entry
; still starts this install.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "AuraToggle"; ValueData: """{app}\{#AppExe}"" -autostart"; Tasks: autostart
; A "disabled" mark Task Manager once left for this value would keep Windows from starting it
; although the box above was ticked, so it goes along with the write.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueType: none; \
    ValueName: "AuraToggle"; Flags: deletevalue; Tasks: autostart

[Run]
; runasoriginaluser: without it the app inherits the installer's elevation and writes its
; state, settings and autostart entry into the administrator's profile instead of the user's,
; so the next normal start would find none of it.
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; \
    Flags: nowait postinstall skipifsilent runasoriginaluser
; Same reasoning as above, aimed at the [Registry] entry's blind spot: reg.exe run as the
; original user writes the value into the profile that will actually start the app.
Filename: "reg.exe"; Parameters: "add ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v AuraToggle /d ""\""{app}\{#AppExe}\"" -autostart"" /f"; \
    Flags: runasoriginaluser runhidden; Tasks: autostart
Filename: "reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"" /v AuraToggle /f"; \
    Flags: runasoriginaluser runhidden; Tasks: autostart

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
{ ---------------------------------------------------------------------------------------------
  The .NET 10 Desktop Runtime. The application is framework dependent, so it has to be there -
  but carrying it in the download would mean shipping 60 MB to every machine that already has
  it. Instead: look for it, ask once, fetch it from Microsoft's own short link and install it
  silently. The aka.ms link always points at the newest 10.0 patch, so nothing here goes stale.
  --------------------------------------------------------------------------------------------- }
const
  RuntimeUrlX64 = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';
  RuntimeFile = 'windowsdesktop-runtime.exe';
  RestartRequired = 3010;

{ ASFW_ANY: passed instead of a specific process id to hand the foreground-activation right to
  whichever process asks for it next, rather than one this script would have to track down. }
  AnyProcess = $FFFFFFFF;

{ SetWindowPos: the two z-order positions and the flags that leave everything else alone. }
  TopMost = -1;
  NoTopMost = -2;
  KeepPlace = $0053; { SWP_NOSIZE or SWP_NOMOVE or SWP_NOACTIVATE or SWP_SHOWWINDOW }

function AllowSetForegroundWindow(dwProcessId: LongWord): Boolean;
  external 'AllowSetForegroundWindow@user32.dll stdcall';

function SetForegroundWindow(hWnd: HWND): Boolean;
  external 'SetForegroundWindow@user32.dll stdcall';

function SetWindowPos(hWnd: HWND; hWndInsertAfter: Integer; X, Y, cx, cy: Integer;
  uFlags: LongWord): Boolean; external 'SetWindowPos@user32.dll stdcall';

function GetForegroundWindow(): HWND; external 'GetForegroundWindow@user32.dll stdcall';

{ Setup itself can come up behind whatever the user was looking at: the elevated process that
  actually runs the wizard is started by the elevation service, not by the window that had the
  foreground, so Windows does not hand it the foreground automatically. Asking for it is the
  polite half; raising the window to the top of the z-order and straight back off topmost is the
  half that works when the request is refused. Same two steps, and the same reason, as
  ForegroundWindow.Claim in the application - keep both here too. }
var
  WizardRaised: Boolean;

procedure BringWizardToFront;
begin
  AllowSetForegroundWindow(AnyProcess);
  SetForegroundWindow(WizardForm.Handle);
  SetWindowPos(WizardForm.Handle, TopMost, 0, 0, 0, 0, KeepPlace);
  SetWindowPos(WizardForm.Handle, NoTopMost, 0, 0, 0, 0, KeepPlace);
end;

{ Runs in the un-elevated instance as well, before it hands over to the elevated one. Windows only
  lets a process take the foreground if the process that currently has it says so first, and after
  elevation the wizard belongs to a *different* process than the one that was started - without
  this the request from over there is refused and only the z-order half below still works. }
function InitializeSetup(): Boolean;
begin
  AllowSetForegroundWindow(AnyProcess);
  Result := True;
end;

procedure InitializeWizard;
begin
  BringWizardToFront;
end;

{ Again on every page until it has actually worked: InitializeWizard runs before the wizard is on
  screen, and a window that is not visible yet cannot be raised above anything. One attempt on the
  first page is not enough either - the request can be refused outright while another process holds
  the foreground lock. Checking instead of assuming also means a wizard that came up in front by
  itself is left alone, so this never yanks focus back from an application the user switched to on
  purpose: it can only run while the wizard is not the window they are working in. }
procedure CurPageChanged(CurPageID: Integer);
begin
  if WizardRaised then
    Exit;

  if GetForegroundWindow = WizardForm.Handle then
    WizardRaised := True
  else
    BringWizardToFront;
end;

{ Checks one candidate ".dotnet root\shared\Microsoft.WindowsDesktop.App" for any 10.x - a
  framework dependent build rolls forward to the newest one present, so the exact patch does
  not matter. A directory name match alone does not prove the runtime is actually usable there
  though - a failed uninstall or an interrupted install can leave an empty or stripped folder
  behind with the right name. System.Windows.Forms.dll is the one assembly this application
  itself needs, so its presence is what "usable" means here, not just a matching folder name. }
function HasDesktopRuntimeAt(const DotnetRoot: String): Boolean;
var
  Found: TFindRec;
begin
  Result := False;
  if (DotnetRoot = '') or
     not FindFirst(DotnetRoot + '\shared\Microsoft.WindowsDesktop.App\10.*', Found) then
    Exit;

  try
    repeat
      if ((Found.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
         { A preview build ("10.0.0-rc.2...") is not what this release runs on - its folder name
           carries a '-' where a final one has none. }
         (Pos('-', Found.Name) = 0) and
         FileExists(DotnetRoot + '\shared\Microsoft.WindowsDesktop.App\' + Found.Name +
           '\System.Windows.Forms.dll') then
      begin
        Result := True;
        Break;
      end;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

{ The two places the exe itself looks: Program Files, where the official installer puts the
  runtime, and a custom DOTNET_ROOT. A runtime under the user's own profile, where
  `dotnet-install` puts it, does not count without DOTNET_ROOT: the exe never looks there and
  would not start. }
function DesktopRuntimeInstalled: Boolean;
begin
  Result :=
    HasDesktopRuntimeAt(ExpandConstant('{commonpf}\dotnet')) or
    HasDesktopRuntimeAt(GetEnv('DOTNET_ROOT'));
end;

function OnRuntimeProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if ProgressMax > 0 then
    WizardForm.PreparingLabel.Caption :=
      FmtMessage(CustomMessage('RuntimeDownloading'), [IntToStr((Progress * 100) div ProgressMax)]);

  Result := True;
end;

{ ---------------------------------------------------------------------------------------------
  DownloadTemporaryFile takes an expected SHA-256, but the aka.ms link always points at whatever
  the newest 10.0 patch is, so there is no fixed hash to pin here. This is the check that stands
  in for it: the same Authenticode verification Windows itself runs when a user double-clicks a
  downloaded .exe and picks "Run" - a tampered, corrupted or unsigned file fails it.

  The natural way to run that check from Inno Setup is WinVerifyTrust, called directly - but
  Pascal Script's "@" operator only yields addresses of procedures (needed for the callback
  DownloadTemporaryFile already takes above), not of plain variables, and WinVerifyTrust needs
  the address of a local WINTRUST_FILE_INFO/WINTRUST_DATA record to point its union member at.
  Confirmed by compiling a minimal test script against ISCC rather than assumed: "@" on a data
  variable is rejected with "Unknown identifier", so there is no way to marshal those structs by
  hand here. PowerShell's own Get-AuthenticodeSignature is the same check without that problem -
  it ships on every supported version of Windows, so this shells out to it instead of adding a
  third-party Inno Setup plugin DLL for one boolean answer.
  --------------------------------------------------------------------------------------------- }
function IsAuthenticodeSigned(const FileName: String): Boolean;
var
  ScriptPath: String;
  Params: String;
  ExitCode: Integer;
begin
  ExtractTemporaryFile('verify-signature.ps1');
  ScriptPath := ExpandConstant('{tmp}\verify-signature.ps1');

  { -ExecutionPolicy Bypass applies only to this one process, not any lasting machine setting -
    without it, a script FILE (unlike an inline -Command) refuses to run at all on a machine
    whose policy is still the Windows default of Restricted. }
  Params := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ScriptPath + '" "' +
    FileName + '"';

  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params, '',
    SW_HIDE, ewWaitUntilTerminated, ExitCode) and (ExitCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  Result := '';
  if DesktopRuntimeInstalled then
    Exit;

  if SuppressibleMsgBox(CustomMessage('RuntimeAsk'), mbConfirmation, MB_YESNO, IDYES) <> IDYES then
  begin
    { Returning a message aborts the install and shows it, which beats installing an
      application that would then refuse to start. }
    Result := CustomMessage('RuntimeDeclined');
    Exit;
  end;

  try
    DownloadTemporaryFile(RuntimeUrlX64, RuntimeFile, '', @OnRuntimeProgress);
  except
    Result := CustomMessage('RuntimeFailed');
    Exit;
  end;

  if not IsAuthenticodeSigned(ExpandConstant('{tmp}\' + RuntimeFile)) then
  begin
    { Refused rather than run elevated - a broken or missing signature is exactly what a
      tampered or substituted download looks like. }
    Result := CustomMessage('RuntimeFailed');
    Exit;
  end;

  WizardForm.PreparingLabel.Caption := CustomMessage('RuntimeInstalling');

  { Its own installer asks for elevation when this setup is running per user, which is the one
    place a "just for me" install still shows a UAC prompt. }
  if not Exec(ExpandConstant('{tmp}\' + RuntimeFile), '/install /quiet /norestart', '',
              SW_SHOW, ewWaitUntilTerminated, ExitCode) then
  begin
    Result := CustomMessage('RuntimeFailed');
    Exit;
  end;

  if ExitCode = RestartRequired then
    NeedsRestart := True
  else if ExitCode <> 0 then
    Result := CustomMessage('RuntimeFailed');
end;

{ ---------------------------------------------------------------------------------------------
  1.0.0 wrote its autostart entry pointing at "aura.exe" (early 1.0 builds "Aura Toggle.exe"), and the switch inside the application
  writes the same value name - so an entry left from that version survives an upgrade while the
  file it names has just been deleted above, and autostart silently stops working for someone who
  had deliberately turned it on. Repointed rather than removed, because the user's choice was
  "start with Windows" and that is still what they want; entries that already name the current
  executable are left untouched. Run as the original user for the same reason the [Run] section
  is: elevated as a different administrator, HKCU here is that admin's hive, not the real user's.
  --------------------------------------------------------------------------------------------- }
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';

{ Writes the autostart entry, in this hive and in the original user's. }
procedure WriteRunValue(const Wanted: String);
var
  Escaped: String;
  ResultCode: Integer;
begin
  RegWriteStringValue(HKEY_CURRENT_USER, RunKey, 'AuraToggle', Wanted);

  { Same blind spot the [Run] section works around: elevated as a different administrator, the
    write above lands in that account's hive rather than the one the app actually starts under.
    Best-effort: ExecAsOriginalUser raises rather than just failing when this process was never
    elevated to begin with - the common case for a per-user install - so caught here the same way
    an ordinary failure would be, instead of crashing the rest of CurStepChanged over it. The
    quotes inside the value are escaped for reg.exe, as in the [Run] section. }
  Escaped := Wanted;
  StringChangeEx(Escaped, '"', '\"', True);
  try
    ExecAsOriginalUser('reg.exe',
      'add "HKCU\' + RunKey + '" /v AuraToggle /d "' + Escaped + '" /f',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  except
  end;
end;

{ Points the autostart entry at the executable just installed. }
procedure WriteAutoStart;
begin
  WriteRunValue('"' + ExpandConstant('{app}\{#AppExe}') + '" -autostart');
end;

procedure RepointLegacyAutoStart;
var
  Current: String;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'AuraToggle', Current) then
    Exit;

  { Only the entry the old version wrote. Anything already naming the current executable - or
    something the user pointed elsewhere themselves - is none of this installer's business. }
  if (Pos(Lowercase(ExpandConstant('{app}\aura.exe')), Lowercase(Current)) = 0) and
     (Pos(Lowercase(ExpandConstant('{app}\Aura Toggle.exe')), Lowercase(Current)) = 0) then
    Exit;

  WriteAutoStart;
end;

{ ---------------------------------------------------------------------------------------------
  The same AppId installed in a second folder: a per-machine and a per-user install side by side,
  or a folder changed on the directory page. Both copies then show up in the app list, the older
  one keeps its own files and possibly the autostart entry, and which build Windows starts at
  logon becomes a matter of luck. Found through the uninstall keys Inno writes for this AppId,
  in every place one can be, and offered for removal before anything is copied.
  --------------------------------------------------------------------------------------------- }
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E5C1F42-6A1D-4A0B-9C3F-2B7E4D9A1C55}_is1';

var
  { The other copy's uninstaller removes the autostart entry, which the user had switched on for
    this tool, not for that folder - so it is put back pointing at the new one. }
  RestoreAutoStart: Boolean;

function OtherInstall(Root: Integer; var Dir, Uninstaller: String): Boolean;
begin
  Result := False;
  if not RegQueryStringValue(Root, UninstallKey, 'InstallLocation', Dir) or
     not RegQueryStringValue(Root, UninstallKey, 'UninstallString', Uninstaller) then
    Exit;

  Dir := RemoveBackslashUnlessRoot(Dir);
  Uninstaller := RemoveQuotes(Uninstaller);

  { A key whose uninstaller is gone has nothing left to remove, and the folder chosen now is
    just an ordinary upgrade in place. }
  Result := FileExists(Uninstaller) and
    (CompareText(Dir, RemoveBackslashUnlessRoot(WizardDirValue)) <> 0);
end;

{ Runs the other copy's own uninstaller, silently, and waits for it to finish. ShellExec rather
  than Exec, so a per-machine uninstaller started from a per-user setup can still ask for its
  elevation; declining that prompt fails the call, and there is nothing to wait for. The first
  phase of an Inno uninstaller hands over to a copy of itself, so the process ending says
  nothing: done is when its key is gone and its own exe, the last thing it removes after its
  final step, is gone too. Every version of the uninstaller answers its "delete settings too?"
  question with No when it runs silently. }
function UninstallOther(Root: Integer; const Uninstaller: String): Boolean;
var
  ResultCode: Integer;
  Waited: Integer;
begin
  Result := False;
  if not ShellExec('', Uninstaller, '/SILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_SHOW,
    ewWaitUntilTerminated, ResultCode) then
    Exit;

  Waited := 0;
  while (RegKeyExists(Root, UninstallKey) or FileExists(Uninstaller)) and (Waited < 60000) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;

  Result := not RegKeyExists(Root, UninstallKey);
end;

{ False sends the user back instead of installing. }
function CheckOtherInstall(Root: Integer): Boolean;
var
  Dir: String;
  Uninstaller: String;
  Current: String;
  Foreign: String;
  ForeignApproved: AnsiString;
  HadForeignApproved: Boolean;
  OtherVersion: String;
  Packed: Int64;
  Waited: Integer;
begin
  Result := True;
  Foreign := '';
  HadForeignApproved := False;
  if not OtherInstall(Root, Dir, Uninstaller) then
    Exit;
  if not RegQueryStringValue(Root, UninstallKey, 'DisplayVersion', OtherVersion) then
    OtherVersion := '';

  case SuppressibleMsgBox(FmtMessage(CustomMessage('OtherInstall'), [Dir]), mbConfirmation,
    MB_YESNOCANCEL, IDNO) of
    IDCANCEL:
      Result := False;
    IDYES:
      begin
        { Only an entry that starts the copy being removed; a portable copy's stays its own. }
        if RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'AuraToggle', Current) and
           (Pos(Lowercase(AddBackslash(Dir)), Lowercase(Current)) > 0) then
          RestoreAutoStart := True
        else if Current <> '' then
        begin
          Foreign := Current;
          HadForeignApproved := RegQueryBinaryValue(HKEY_CURRENT_USER, ApprovedKey,
            'AuraToggle', ForeignApproved);
        end;

        if not UninstallOther(Root, Uninstaller) then
        begin
          SuppressibleMsgBox(FmtMessage(CustomMessage('OtherUninstallFailed'), [Dir]), mbError,
            MB_OK, IDOK);
          Exit;
        end;

        { Uninstallers up to 1.7.3 can delete the entry whatever it names, so one that started
          a portable copy is written back as it was, with its StartupApproved mark. Up to 1.5.0
          they do it in their very last step, after the key and their own exe are gone, so the
          delete is waited for first; from 1.6.0 on it comes from uninsdeletevalue in their log
          and is done by then. }
        if (Foreign <> '') and StrToVersion(OtherVersion, Packed) and
           (ComparePackedVersion(Packed, PackVersionComponents(1, 7, 4, 0)) < 0) then
        begin
          if ComparePackedVersion(Packed, PackVersionComponents(1, 6, 0, 0)) < 0 then
          begin
            Waited := 0;
            while RegValueExists(HKEY_CURRENT_USER, RunKey, 'AuraToggle') and (Waited < 15000) do
            begin
              Sleep(250);
              Waited := Waited + 250;
            end;
          end;
          if not RegValueExists(HKEY_CURRENT_USER, RunKey, 'AuraToggle') then
            WriteRunValue(Foreign);
          if HadForeignApproved and
             not RegValueExists(HKEY_CURRENT_USER, ApprovedKey, 'AuraToggle') then
            RegWriteBinaryValue(HKEY_CURRENT_USER, ApprovedKey, 'AuraToggle', ForeignApproved);
        end;
      end;
  end;
end;

{ On the ready page, when the target folder is final whether or not the directory page was shown. }
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID <> wpReady then
    Exit;

  if not CheckOtherInstall(HKLM64) then
    Result := False
  else if not CheckOtherInstall(HKLM32) then
    Result := False
  else if not CheckOtherInstall(HKCU) then
    Result := False;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { After the files are in place, so the entry is repointed at an executable that exists. }
  if CurStep = ssPostInstall then
  begin
    RepointLegacyAutoStart;
    if RestoreAutoStart then
      WriteAutoStart;
  end;

  { The [Run] entry below launches the app de-elevated (runasoriginaluser) once the user clicks
    Finish - a different hand-off than a plain child process, so the window can open behind
    whatever has focus. That hand-off does not go through this elevated Setup.exe directly, so
    this grant does not reliably reach the process it actually creates - kept as a harmless,
    no-cost attempt for whichever launch path it does reach. The launched application claims
    the foreground itself once its window is up, which does not depend on this grant. }
  if CurStep = ssDone then
    AllowSetForegroundWindow(AnyProcess);
end;

{ A standard, non-elevated user fully controls their own LOCALAPPDATA environment variable - no
  special rights needed, System Properties or a plain "setx" both reach it. Accepted only when it
  has the shape a real profile's local app data folder actually has ("<system drive>\Users\
  <name>\AppData\Local"), so a value pointed somewhere else cannot turn the recursive, forced
  delete in CurUninstallStepChanged below - which can be running with a more privileged token
  than the very user this string is read from - into deleting an arbitrary elevation-only path
  that happens to contain a folder literally named "aura-toggle". }
function LooksLikeLocalAppData(const path: String): Boolean;
var
  prefix: String;
begin
  prefix := Lowercase(ExpandConstant('{sd}\users\'));
  Result :=
    (Length(path) > Length(prefix) + Length('\appdata\local')) and
    (Copy(Lowercase(path), 1, Length(prefix)) = prefix) and
    (Copy(Lowercase(path), Length(path) - 13, 14) = '\appdata\local') and
    { Without this the two checks above only constrain both ends of the string: a value like
      "<sd>\Users\me\..\..\Windows\...\AppData\Local" satisfies them and still walks out of the
      profile. Nothing legitimate needs a relative step in the middle of this path. }
    (Pos('..', path) = 0);
end;

{ The LocalAppData constant resolves for whichever account this process is running as - the real
  interactive user when the uninstaller elevated as themselves, but a different administrator's
  own profile when it did not (the same blind spot the Run-key deletion below already works
  around). Reads the real value out of the original user's own environment instead of assuming it
  matches this process's, the same way ExecAsOriginalUser reaches that user's registry hive: a
  command run as them writes their LocalAppData environment variable to a temp file, which this
  process then reads back. Falls back to the plain constant - this process's own, safely resolved
  by Inno itself rather than read from a spoofable environment variable - whenever that round
  trip fails, or its result does not look like a real profile path; not knowing the right folder
  should not block the rest of the uninstall, and a value that fails the shape check is exactly
  as unusable as one that failed to read at all. }
function OriginalUserLocalAppData: String;
var
  TempFile: String;
  Written: AnsiString;
  ResultCode: Integer;
  candidate: String;
  Ran: Boolean;
begin
  Result := ExpandConstant('{localappdata}');

  { Not in the setup's temp folder: that lies in the profile of the account this process runs
    as, which the original user cannot write to when a different administrator elevated it.
    Every user may create a file in ProgramData, and the name borrows the random part of the
    temp folder's name plus the time, so another account cannot have it waiting. Whatever it
    holds still has to pass the shape check below, and the data folder delete runs with the
    original user's rights. }
  TempFile := ExpandConstant('{commonappdata}\aura-toggle-') +
    ExtractFileName(ExpandConstant('{tmp}')) + GetDateTimeString('hhnnsszzz', #0, #0) + '.txt';
  DeleteFile(TempFile);

  { ExecAsOriginalUser raises instead of returning False when this uninstaller was never
    elevated to begin with - the common case for a per-user install - so caught the same way a
    normal exec failure already falls through to the plain-constant fallback below. }
  Ran := False;
  try
    { UTF-8, because the console's own code page would turn an accented profile name into a
      folder that does not exist. The second cmd is needed: the first one keeps writing in the
      code page it started with. }
    Ran := ExecAsOriginalUser(ExpandConstant('{cmd}'),
      '/c chcp 65001 >nul & "%ComSpec%" /c echo %LOCALAPPDATA%>"' + TempFile + '"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  except
  end;

  if Ran and (ResultCode = 0) and LoadStringFromFile(TempFile, Written) then
  begin
    candidate := Trim(UTF8Decode(Written));
    if LooksLikeLocalAppData(candidate) and DirExists(candidate) then
      Result := candidate;
  end;

  DeleteFile(TempFile);
end;

{ Plain file names, comma-joined, of every file (not subfolder) directly in DataDir - named
  rather than counted, since Inno's Pascal Script has no JSON parser to count entries with and a
  name list needs none. Used only to tell the user what the Yes below actually deletes. }
function ListDataFiles(DataDir: String): String;
var
  FindRec: TFindRec;
begin
  Result := '';
  if FindFirst(DataDir + '\*', FindRec) then
  begin
    try
      repeat
        if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then
        begin
          if Result <> '' then
            Result := Result + ', ';
          Result := Result + FindRec.Name;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ Whether the folder itself is a junction or symbolic link. The path comes from the user's own
  environment, so a link planted there would make an elevated delete reach into whatever it
  points at. FindFirst on the exact path returns the folder's own entry, attributes included. }
function IsReparsePoint(const Path: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(Path, FindRec) then
  begin
    try
      Result := (FindRec.Attributes and $400) <> 0; { FILE_ATTRIBUTE_REPARSE_POINT }
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ Deletes the user's data folder with the user's own rights, not the uninstaller's: when this
  process is elevated it runs the delete as the original user, so it can only remove what that
  user could remove anyway. ExecAsOriginalUser raises when the uninstaller was never elevated -
  then it already runs as that user and removes the folder itself. A folder that is a link is
  left alone. }
procedure DeleteDataDir(const DataDir: String);
var
  ResultCode: Integer;
begin
  if IsReparsePoint(DataDir) then
    Exit;

  try
    ExecAsOriginalUser(ExpandConstant('{cmd}'), '/c rd /s /q "' + DataDir + '"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  except
    DelTree(DataDir, True, True, True);
  end;
end;

{ The uninstaller does not close a running copy, and a copy left in the tray writes its
  settings and log again as it exits, which brings back the data folder the user just asked to
  have deleted. Asked to close it first, in a loop, so a click on OK without doing it asks again.
  Silent runs skip the question: nobody is there to answer it. Both mutex names are the ones the
  app takes, the machine-wide one and its per-session fallback. There is deliberately no AppMutex
  in the script, which would also block a silent run while the app is open. }
function InitializeUninstall(): Boolean;
begin
  Result := True;

  if UninstallSilent then
    Exit;

  while CheckForMutexes('AuraToggle.SingleInstance,Global\AuraToggle.SingleInstance') do
  begin
    if MsgBox(CustomMessage('CloseAppFirst'), mbInformation, MB_OKCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

{ Setups up to 1.7.3 marked the autostart entry and its StartupApproved mark uninsdeletevalue,
  and an upgrade appends to the existing uninstall log instead of replacing it, so an install
  that went through one of them still deletes both whatever they name. A Run entry that starts
  a portable copy is noted before the log runs and written back afterwards. }
var
  ForeignRun: String;
  ForeignApproved: AnsiString;
  HadForeignApproved: Boolean;

procedure NoteForeignAutoStart;
var
  Current: String;
begin
  ForeignRun := '';
  HadForeignApproved := False;
  if RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'AuraToggle', Current) and
     (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Current)) = 0) then
  begin
    ForeignRun := Current;
    HadForeignApproved := RegQueryBinaryValue(HKEY_CURRENT_USER, ApprovedKey,
      'AuraToggle', ForeignApproved);
  end;
end;

procedure RestoreForeignAutoStart;
begin
  if ForeignRun = '' then
    Exit;
  if not RegValueExists(HKEY_CURRENT_USER, RunKey, 'AuraToggle') then
    RegWriteStringValue(HKEY_CURRENT_USER, RunKey, 'AuraToggle', ForeignRun);
  if HadForeignApproved and
     not RegValueExists(HKEY_CURRENT_USER, ApprovedKey, 'AuraToggle') then
    RegWriteBinaryValue(HKEY_CURRENT_USER, ApprovedKey, 'AuraToggle', ForeignApproved);
end;

{ User data lives outside the install folder and is kept unless the user opts out. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  FileList: String;
  ResultCode: Integer;
  RunValue: String;
begin
  if CurUninstallStep = usUninstall then
    NoteForeignAutoStart;

  if CurUninstallStep = usPostUninstall then
  begin
    RestoreForeignAutoStart;

    { The Run entry is written by the install-time task or later from the gear, and a portable
      copy elsewhere uses the same value name. It is cleared here only while it starts this
      install - otherwise an entry pointing at a deleted exe is left behind - and one that names
      a portable copy is left alone. Its StartupApproved mark belongs to the same value name, so
      it goes and stays with it. }
    if RegQueryStringValue(HKEY_CURRENT_USER,
      'Software\Microsoft\Windows\CurrentVersion\Run', 'AuraToggle', RunValue) and
       (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(RunValue)) > 0) then
    begin
      RegDeleteValue(HKEY_CURRENT_USER,
        'Software\Microsoft\Windows\CurrentVersion\Run', 'AuraToggle');
      RegDeleteValue(HKEY_CURRENT_USER,
        'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'AuraToggle');
    end;

    { Same blind spot as the [Run] reg.exe entry at install time: if this uninstaller is
      elevated as a *different* administrator account than the one that actually used the app,
      the call above only sees that admin's own Run key, not the real user's. [UninstallRun] has
      no runasoriginaluser flag (Run-only), so ExecAsOriginalUser is the documented way to still
      reach the real interactive user's hive from [Code]. The check that the entry starts this
      install runs over there too, inside the same command, since this process cannot read that
      hive. Best-effort like the install-time call: raises instead of failing quietly when this
      uninstaller was never elevated - the common, per-user case - which would otherwise abort
      the rest of this procedure, skipping the app data prompt below over a call that was never
      going to do anything anyway. }
    try
      ExecAsOriginalUser(ExpandConstant('{cmd}'),
        '/c reg query "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v AuraToggle' +
        ' | findstr /i /c:"' + ExpandConstant('{app}\{#AppExe}') + '" >nul' +
        ' && (reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v AuraToggle /f' +
        ' & reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"' +
        ' /v AuraToggle /f >nul 2>nul)',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    except
    end;

    DataDir := OriginalUserLocalAppData + '\aura-toggle';
    if DirExists(DataDir) then
    begin
      FileList := ListDataFiles(DataDir);
      if SuppressibleMsgBox(FmtMessage(CustomMessage('RemoveSettings'), [FileList]),
        mbConfirmation, MB_YESNO, IDNO) = IDYES then
        DeleteDataDir(DataDir);
    end;
  end;
end;
