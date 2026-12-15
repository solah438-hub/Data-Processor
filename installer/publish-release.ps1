[CmdletBinding()]
param(
    [string] $SetupDirectory,
    [switch] $UseGitCredential
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = 'solah438-hub/Data-Processor'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($SetupDirectory)) {
    $SetupDirectory = Join-Path $root 'artifacts\setup'
}
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
$tag = "v$version"
$head = & git -C $root rev-parse HEAD
$remoteTag = & git -C $root ls-remote origin "refs/tags/$tag" "refs/tags/$tag^{}"
if (-not ($remoteTag -match "^$head\s")) { throw 'Push the release tag on this commit before publishing setup.' }

$raw = $env:GH_TOKEN
if ([string]::IsNullOrWhiteSpace($raw) -and $UseGitCredential) {
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'never'
    $credential = "protocol=https`nhost=github.com`npath=$repository.git`n`n" | & git -C $root credential fill
    $line = $credential | Where-Object { $_.StartsWith('password=', [StringComparison]::Ordinal) } | Select-Object -First 1
    if ($line) { $raw = $line.Substring(9) }
    $credential = $line = $null
}
if ([string]::IsNullOrWhiteSpace($raw)) { throw 'An authenticated GitHub credential with repository Contents write permission is required.' }
$secret = ConvertTo-SecureString $raw -AsPlainText -Force
$raw = $null
$api = "https://api.github.com/repos/$repository/releases"
$common = @{ Authentication = 'Bearer'; Token = $secret; Headers = @{ 'X-GitHub-Api-Version' = '2022-11-28'; Accept = 'application/vnd.github+json' }; UserAgent = 'DataProcessor-Release' }
$existing = Invoke-RestMethod @common -Method Get -Uri "$api`?per_page=100"
$release = $existing | Where-Object tag_name -EQ $tag | Select-Object -First 1
if ($release -and !$release.draft) { throw "Release $tag is already published." }
if (!$release) {
    $notes = @"
Windows 11 x64 setup for Data Processor $version.

- Offline workbook cleaning, fuzzy dictionaries and correction review
- Verified workbook exports, undo, recovery, PDF/Excel/CSV reports and batch processing
- Workbook Explorer, local data backups and in-app GitHub update checks

The setup runs per user. The published SHA-256 checksum is available as a separate asset.
"@
    $request = @{ tag_name = $tag; name = "Data Processor $version"; body = $notes; draft = $true; prerelease = $false } | ConvertTo-Json
    $release = Invoke-RestMethod @common -Method Post -Uri $api -ContentType 'application/json' -Body $request
}

foreach ($name in @('Data-Processor-Setup-x64.exe', 'Data-Processor-Setup-x64.exe.sha256')) {
    $file = (Resolve-Path -LiteralPath (Join-Path $SetupDirectory $name)).Path
    $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $asset = $release.assets | Where-Object name -EQ $name | Select-Object -First 1
    if (!$asset) {
        $asset = Invoke-RestMethod @common -Method Post -Uri "https://uploads.github.com/repos/$repository/releases/$($release.id)/assets?name=$name" `
            -ContentType 'application/octet-stream' -InFile $file
    }
    for ($attempt = 0; !$asset.digest -and $attempt -lt 8; $attempt++) {
        Start-Sleep -Seconds 2
        $asset = Invoke-RestMethod @common -Method Get -Uri "https://api.github.com/repos/$repository/releases/assets/$($asset.id)"
    }
    if ($asset.digest -ne "sha256:$digest" -or $asset.state -ne 'uploaded') {
        throw "GitHub did not verify the expected SHA-256 for $name. The release remains a draft."
    }
}
$body = @{ draft = $false; make_latest = 'true' } | ConvertTo-Json
$published = Invoke-RestMethod @common -Method Patch -Uri "$api/$($release.id)" -ContentType 'application/json' -Body $body
$published | Select-Object tag_name, draft, html_url
