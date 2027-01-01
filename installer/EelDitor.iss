; Inno Setup script for Eel-ditor.
; Build with build-installer.ps1, which publishes the app and builds the Explorer extension before running ISCC.

#define AppName "Eel-ditor"
#define AppAuthor "Michał Czardybon"
#define AppExe "EelDitor.exe"
#define SourceExe "..\publish\win-x64\" + AppExe
#define GitMenuClsid "{{97A08EF1-70ED-467C-A525-681927453C90}"
#define FolderMenuClsid "{{3D5A6F0E-8C21-4B7E-9F14-2B6EC0D751A8}"
#define CompareMenuClsid "{{5E0C7B92-1F4D-4A63-B83A-71D90E62F51C}"
#define FileVersion GetFileVersion(SourceExe)
#if FileVersion == ""
  #error Publish the application first (publish\win-x64\EelDitor.exe is missing).
#endif
; Three-part version (0.3.0): the fourth part of the file version is dropped.
#define AppVersion Copy(FileVersion, 1, RPos(".", FileVersion) - 1)
; Explorer keeps the menu extension loaded, so its file cannot be replaced without a restart. Each build of it is
; installed under a name of its own (a part of its hash): the new one goes beside the one in use.
#define GitMenuSource "..\publish\win-x64\EelDitorGitMenu.dll"
#define GitMenuDll "EelDitorGitMenu-" + Copy(GetSHA1OfFile(GitMenuSource), 1, 8) + ".dll"

[Setup]
AppId={{C2EC2A29-C318-4512-8F26-5906B3AA7A52}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppAuthor}
VersionInfoCompany={#AppAuthor}
VersionInfoCopyright=© {#AppAuthor}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install by default (no administrator rights needed); the user can choose "for all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
OutputDir=..\artifacts\installer
OutputBaseFilename=EelDitor-{#AppVersion}-setup
SetupIconFile=..\src\EelDitor.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes
CloseApplicationsFilter={#AppExe}
#ifdef SIGN
; build-installer.ps1 passes /DSIGN and the "eelsign" tool (/Seelsign=…): Inno Setup signs the uninstaller and the
; setup program with it. The packed EelDitor.exe is signed by the script before compiling.
SignTool=eelsign
SignedUninstaller=yes
#endif

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
polish.TaskContextMenu=Dodaj polecenia Eel-ditor do menu kontekstowego plików, katalogów i repozytoriów Git
english.TaskContextMenu=Add Eel-ditor commands to the context menus of files, folders and Git repositories
polish.TaskOpenWith=Dodaj Eel-ditor do listy „Otwórz za pomocą” dla plików tekstowych
english.TaskOpenWith=Add Eel-ditor to "Open with" for text files
polish.OpenWithVerb=Otwórz w Eel-ditor
english.OpenWithVerb=Open with Eel-ditor
polish.OpenGitVerb=Otwórz w Eel-ditor (Git)
english.OpenGitVerb=Open in Eel-ditor (Git)
polish.OpenFolderVerb=Otwórz w Eel-ditor
english.OpenFolderVerb=Open in Eel-ditor
polish.CompareVerb=Porównaj w Eel-ditor
english.CompareVerb=Compare in Eel-ditor
polish.CompareWithVerb=Porównaj w Eel-ditor z…
english.CompareWithVerb=Compare in Eel-ditor with…
polish.TaskSolutions=Otwieraj solucje i projekty Visual Studio w Eel-ditor (przeglądanie, bez budowania)
english.TaskSolutions=Open Visual Studio solutions and projects in Eel-ditor (browsing, no building)
polish.OpenSolutionVerb=Otwórz w Eel-ditor (solucja)
english.OpenSolutionVerb=Open in Eel-ditor (solution)
polish.SolutionType=Solucja lub projekt Visual Studio
english.SolutionType=Visual Studio solution or project
polish.Integration=Integracja z Eksploratorem:
english.Integration=Explorer integration:

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "{cm:TaskContextMenu}"; GroupDescription: "{cm:Integration}"
Name: "openwith"; Description: "{cm:TaskOpenWith}"; GroupDescription: "{cm:Integration}"
Name: "solutions"; Description: "{cm:TaskSolutions}"; GroupDescription: "{cm:Integration}"

[Files]
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion
; The same name is the same file: when it is there already (this version installed again), it stays.
Source: "{#GitMenuSource}"; DestDir: "{app}"; DestName: "{#GitMenuDll}"; Flags: onlyifdoesntexist; Tasks: contextmenu

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; "Eel-ditor" from Win+R and other programs.
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\{#AppExe}"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe}"; Flags: uninsdeletekey

; Context menu of every file.
Root: HKA; Subkey: "Software\Classes\*\shell\EelDitor"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenWithVerb}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\EelDitor"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\EelDitor\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu

; Context menu of a folder that is not a repository: its tree in a window of its own, as File > Open folder (a repository has
; the Git command below instead). "\." keeps the backslash at the end of a drive's root (C:\) from escaping the closing quote.
Root: HKA; Subkey: "Software\Classes\CLSID\{#FolderMenuClsid}"; ValueType: string; ValueName: ""; ValueData: "Eel-ditor folder menu"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#FolderMenuClsid}\InprocServer32"; ValueType: string; ValueName: ""; ValueData: "{app}\{#GitMenuDll}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#FolderMenuClsid}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Apartment"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorFolder"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenFolderVerb}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorFolder"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorFolder"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorFolder"; ValueType: string; ValueName: "CommandStateHandler"; ValueData: "{#FolderMenuClsid}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorFolder\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1\."""; Tasks: contextmenu

; Explorer consults the native state handler before offering the static verb of a repository.
Root: HKA; Subkey: "Software\Classes\CLSID\{#GitMenuClsid}"; ValueType: string; ValueName: ""; ValueData: "Eel-ditor Git folder menu"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#GitMenuClsid}\InprocServer32"; ValueType: string; ValueName: ""; ValueData: "{app}\{#GitMenuDll}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#GitMenuClsid}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Apartment"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorGit"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenGitVerb}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorGit"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorGit"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorGit"; ValueType: string; ValueName: "CommandStateHandler"; ValueData: "{#GitMenuClsid}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorGit\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--git=%1\."""; Tasks: contextmenu

; Two selected folders or files, or one folder with another: the menu extension is the whole command, as a registry command
; starts once for each selected item.
Root: HKA; Subkey: "Software\Classes\CLSID\{#CompareMenuClsid}"; ValueType: string; ValueName: ""; ValueData: "Eel-ditor compare menu"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#CompareMenuClsid}"; ValueType: string; ValueName: "TitleOne"; ValueData: "{cm:CompareWithVerb}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#CompareMenuClsid}"; ValueType: string; ValueName: "TitleTwo"; ValueData: "{cm:CompareVerb}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#CompareMenuClsid}\InprocServer32"; ValueType: string; ValueName: ""; ValueData: "{app}\{#GitMenuDll}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\CLSID\{#CompareMenuClsid}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Apartment"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorCompare"; ValueType: string; ValueName: ""; ValueData: "{cm:CompareVerb}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorCompare"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\EelDitorCompare"; ValueType: string; ValueName: "ExplorerCommandHandler"; ValueData: "{#CompareMenuClsid}"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\EelDitorCompare"; ValueType: string; ValueName: ""; ValueData: "{cm:CompareVerb}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\EelDitorCompare"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\*\shell\EelDitorCompare"; ValueType: string; ValueName: "ExplorerCommandHandler"; ValueData: "{#CompareMenuClsid}"; Tasks: contextmenu

; "Open with" list: the application and the text formats it supports.
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"",0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: openwith
; Text formats offered in "Open with" (the user still picks the default program in Windows).
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".txt"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.txt\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".md"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.md\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".markdown"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.markdown\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".log"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.log\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".ini"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.ini\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".cfg"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.cfg\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".conf"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.conf\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".json"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.json\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".xml"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.xml\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".yaml"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.yaml\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".yml"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.yml\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".csv"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.csv\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".tsv"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.tsv\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".cs"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.cs\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".cpp"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.cpp\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".c"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.c\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".h"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.h\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".hpp"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.hpp\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".py"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.py\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".js"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.js\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".ts"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.ts\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".html"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.html\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".htm"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.htm\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".css"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.css\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".sql"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.sql\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".ps1"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.ps1\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".bat"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.bat\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".cmd"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.cmd\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".sh"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.sh\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".gitignore"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.gitignore\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".gitattributes"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.gitattributes\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".editorconfig"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.editorconfig\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".props"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.props\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".targets"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.targets\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".csproj"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.csproj\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".sln"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.sln\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".toml"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.toml\OpenWithList\{#AppExe}"; ValueType: none; Flags: uninsdeletekey; Tasks: openwith

; Visual Studio solutions and projects: a window of their own with the solution's tree (--solution=). Offered in
; "Open with" (the user can make it the default program) and as a command of their context menu.
Root: HKA; Subkey: "Software\Classes\EelDitor.Solution"; ValueType: string; ValueName: ""; ValueData: "{cm:SolutionType}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\EelDitor.Solution\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\EelDitor.Solution\shell\open"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\EelDitor.Solution\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\.sln\OpenWithProgids"; ValueType: string; ValueName: "EelDitor.Solution"; ValueData: ""; Flags: uninsdeletevalue; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.sln\shell\EelDitorSolution"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenSolutionVerb}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.sln\shell\EelDitorSolution"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.sln\shell\EelDitorSolution\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\.slnx\OpenWithProgids"; ValueType: string; ValueName: "EelDitor.Solution"; ValueData: ""; Flags: uninsdeletevalue; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.slnx\shell\EelDitorSolution"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenSolutionVerb}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.slnx\shell\EelDitorSolution"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.slnx\shell\EelDitorSolution\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\.csproj\OpenWithProgids"; ValueType: string; ValueName: "EelDitor.Solution"; ValueData: ""; Flags: uninsdeletevalue; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.csproj\shell\EelDitorSolution"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenSolutionVerb}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.csproj\shell\EelDitorSolution"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.csproj\shell\EelDitorSolution\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\.vbproj\OpenWithProgids"; ValueType: string; ValueName: "EelDitor.Solution"; ValueData: ""; Flags: uninsdeletevalue; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vbproj\shell\EelDitorSolution"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenSolutionVerb}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vbproj\shell\EelDitorSolution"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vbproj\shell\EelDitorSolution\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\.fsproj\OpenWithProgids"; ValueType: string; ValueName: "EelDitor.Solution"; ValueData: ""; Flags: uninsdeletevalue; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.fsproj\shell\EelDitorSolution"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenSolutionVerb}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.fsproj\shell\EelDitorSolution"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.fsproj\shell\EelDitorSolution\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\.vcxproj\OpenWithProgids"; ValueType: string; ValueName: "EelDitor.Solution"; ValueData: ""; Flags: uninsdeletevalue; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vcxproj\shell\EelDitorSolution"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenSolutionVerb}"; Flags: uninsdeletekey; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vcxproj\shell\EelDitorSolution"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: solutions
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vcxproj\shell\EelDitorSolution\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""--solution=%1"""; Tasks: solutions

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; Settings and the session (%APPDATA%\Eel-ditor) are left in place on uninstall.

[Code]
// The Explorer extensions of other versions. One that Explorer still has loaded cannot be deleted: it stays, unused,
// until the next installation or the uninstallation, and nobody is asked to restart the computer.
procedure RemoveGitMenus(const Keep: String; MoveAway: Boolean);
var
  Found: TFindRec;
  Path: String;
begin
  if FindFirst(ExpandConstant('{app}\EelDitorGitMenu*.dll'), Found) then
  try
    repeat
      Path := ExpandConstant('{app}\') + Found.Name;
      if CompareText(Found.Name, Keep) <> 0 then
        // A loaded file can be moved: uninstalling leaves it in the temporary folder, not in the program's.
        if not DeleteFile(Path) and MoveAway then
          RenameFile(Path, GenerateUniqueName(GetTempDir, '.dll'));
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  // Without the task the registry may still name the older file.
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('contextmenu') then
    RemoveGitMenus('{#GitMenuDll}', False);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RemoveGitMenus('', True);
end;
