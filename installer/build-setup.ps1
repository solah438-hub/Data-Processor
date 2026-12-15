[CmdletBinding()]
param(
    [string] $Dotnet = 'dotnet',
    [string] $Compiler = 'ISCC.exe',
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root 'artifacts\setup'
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
$payload = Join-Path $output ("payload-" + [Guid]::NewGuid().ToString('N'))
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'The release version must have three numeric components.'
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
$payloadInput = Join-Path $root 'src\DataProcessor.Desktop\DataProcessor.Desktop.csproj'
& $Dotnet publish $payloadInput -c Release -r win-x64 --self-contained true -o $payload `
    '-p:PublishTrimmed=false' '-p:PublishSingleFile=false' '-p:WindowsAppSDKSelfContained=true'
if ($LASTEXITCODE -ne 0) { throw "The app publish failed with exit code $LASTEXITCODE." }

$notices = Join-Path $payload 'Notices'
New-Item -ItemType Directory -Path $notices -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'notices') -File | Copy-Item -Destination $notices

$compilerInput = Join-Path $PSScriptRoot 'DataProcessor.iss'
$artwork = Join-Path $root 'assets\illustrations\setup.png'
$icon = Join-Path $root 'assets\DataProcessor.ico'
& $Compiler '/Q' "/DAppVersion=$version" "/DPayload=$payload" "/DOutputDirectory=$output" "/DArtwork=$artwork" "/DAppIcon=$icon" $compilerInput
if ($LASTEXITCODE -ne 0) { throw "The setup compiler failed with exit code $LASTEXITCODE." }

$installer = Join-Path $output 'Data-Processor-Setup-x64.exe'
$checksum = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Encoding ascii -LiteralPath (Join-Path $output 'Data-Processor-Setup-x64.exe.sha256') -Value "$checksum  Data-Processor-Setup-x64.exe"
Get-Item -LiteralPath $installer | Select-Object FullName,Length
