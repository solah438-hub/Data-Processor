#ifndef AppVersion
  #error AppVersion must be supplied by build-setup.ps1
#endif
#ifndef Payload
  #error Payload must be supplied by build-setup.ps1
#endif
#ifndef OutputDirectory
  #error OutputDirectory must be supplied by build-setup.ps1
#endif
#ifndef Artwork
  #error Artwork must be supplied by build-setup.ps1
#endif
#ifndef AppIcon
  #error AppIcon must be supplied by build-setup.ps1
#endif

[Setup]
AppId={{83470097-7B22-4B38-913E-56B89723FD28}
AppName=Data Processor
AppVersion={#AppVersion}
AppVerName=Data Processor {#AppVersion}
AppPublisher=Ahmed Solah
AppPublisherURL=https://github.com/solah438-hub/Data-Processor
AppSupportURL=https://github.com/solah438-hub/Data-Processor/issues
AppUpdatesURL=https://github.com/solah438-hub/Data-Processor/releases
DefaultDirName={localappdata}\Programs\Data Processor
DefaultGroupName=Data Processor
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableFinishedPage=no
PrivilegesRequired=lowest
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\DataProcessor.Desktop.exe
SetupIconFile={#AppIcon}
WizardStyle=modern dark slate includetitlebar
WizardImageFile={#Artwork}
WizardImageBackColor=$191714
WizardImageStretch=yes
OutputDir={#OutputDirectory}
OutputBaseFilename=Data-Processor-Setup-x64
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoCompany=Ahmed Solah
VersionInfoDescription=Data Processor Windows Setup
VersionInfoProductName=Data Processor

[Messages]
WelcomeLabel1=Set up Data Processor
WelcomeLabel2=Install Data Processor, the local workbook cleaning and review studio by Ahmed Solah.%n%nThis setup installs version {#AppVersion} for your Windows account.
FinishedHeadingLabel=Data Processor is ready
FinishedLabel=You can open Data Processor from the Start menu. Setup keeps application data in your local profile.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Data Processor"; Filename: "{app}\DataProcessor.Desktop.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Data Processor"; Filename: "{app}\DataProcessor.Desktop.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\DataProcessor.Desktop.exe"; Description: "Open Data Processor"; Flags: nowait postinstall skipifsilent
