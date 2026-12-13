# Builds a self-contained Windows x64 installer under publish/installers.
param([string]$OutputDirectory = 'publish/installers', [string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

$project = 'src/ScreenboxTrim.App/ScreenboxTrim.App.csproj'
[xml]$settings = Get-Content -Raw -LiteralPath $project
if (!$Version) { $Version = $settings.Project.PropertyGroup.Version }
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw 'Invalid package version.' }
$toolVersion = ($settings.Project.ItemGroup.PackageReference | Where-Object Include -eq 'Velopack').Version
# This tool installs before publish. Verify the pinned version and feed before invoking it.
if ($toolVersion -ne '1.2.161') { throw 'Unreviewed vpk tool version. See docs/Dependencies.md.' }
dotnet msbuild $project -nologo -t:CheckTrimboxPackages -p:Configuration=Release -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw 'Trimbox dependency check failed.' }
$tools = "publish/installer-tools/$toolVersion"
$vpk = Join-Path $tools 'vpk.exe'

if (!(Test-Path -LiteralPath $vpk)) {
    dotnet tool install vpk --tool-path $tools --version $toolVersion --configfile "$PSScriptRoot/NuGet.Config"
    if ($LASTEXITCODE -ne 0) { throw 'Velopack tool installation failed.' }
}

$payload = "publish/app/$version"
# Crash reports: official builds carry the Sentry key from the git-ignored sentry.dsn file (never committed)
$publishArgs = @()
if (Test-Path -LiteralPath 'sentry.dsn') {
    $dsn = (Get-Content -Raw -LiteralPath 'sentry.dsn').Trim()
    if ($dsn -notmatch '^https://[0-9a-f]+@[\w.-]+\.sentry\.io/\d+$') { throw 'sentry.dsn does not look like a Sentry DSN.' }
    $publishArgs += "-p:TrimboxSentryDsn=$dsn"
} else { Write-Warning 'No sentry.dsn file: this build cannot send crash reports.' }
dotnet publish $project -c Release -p:Platform=x64 "-p:Version=$Version" -r win-x64 --self-contained true -o $payload @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'Trimbox publish failed.' }

$payloadPath = (Resolve-Path -LiteralPath $payload).Path
$cacheBuilder = Start-Process -FilePath (Join-Path $payloadPath 'ScreenboxTrim.exe') -WorkingDirectory $payloadPath `
    -ArgumentList '--prepare-vlc-cache' -WindowStyle Hidden -Wait -PassThru
$vlcRoot = Join-Path $payloadPath 'libvlc/win-x64'
$cache = Get-Item -LiteralPath (Join-Path $vlcRoot 'plugins/plugins.dat')
$core = Get-Item -LiteralPath (Join-Path $vlcRoot 'libvlccore.dll')
if ($cacheBuilder.ExitCode -ne 0 -or $cache.Length -eq 0 -or $cache.LastWriteTimeUtc -lt $core.LastWriteTimeUtc) {
    throw 'Could not prepare a current cache for the bundled LibVLC plugins.'
}

@(
    (Get-FileHash -LiteralPath $core.FullName -Algorithm SHA256).Hash
    (Get-FileHash -LiteralPath $cache.FullName -Algorithm SHA256).Hash
) | Set-Content -LiteralPath (Join-Path $cache.DirectoryName 'ScreenboxTrim.cache.sha256') -Encoding ascii

# Small updates: fetch the newest published release so Velopack can build a delta package next to the full one.
# People who are one version behind then download only what changed. The very first release has nothing to fetch.
if ($env:TRIMBOX_SKIP_DELTA -ne '1') {
    & $vpk download github --repoUrl 'https://github.com/PLEXFX/trimbox' --pre --outputDir $OutputDirectory
    if ($LASTEXITCODE -ne 0) { Write-Warning 'No earlier release found, so this build has no delta package (fine for the first release).' }
}

$packArgs = @(
    'pack', '--packId', 'PLEXFX.Trimbox', '--packTitle', 'Trimbox', '--packAuthors', 'PLEXFX',
    '--packVersion', $version, '--packDir', $payload, '--mainExe', 'ScreenboxTrim.exe',
    '--runtime', 'win-x64', '--icon', 'src/ScreenboxTrim.App/ScreenboxTrim.ico',
    '--shortcuts', 'StartMenuRoot', '--framework', 'vcredist143-x64', '--outputDir', $OutputDirectory
)
$changelog = Get-Content -Raw -Encoding UTF8 -LiteralPath 'CHANGELOG.md' # Windows PowerShell would read it as ANSI and garble arrows
$heading = "(?m)^##\s+" + [regex]::Escape($version) + "\s+[^\r\n]+\r?\n"
$entry = [regex]::Match($changelog, $heading + '([\s\S]*?)(?=^##\s|\z)')
if ($entry.Success) {
    $notesPath = Join-Path (Resolve-Path -LiteralPath 'publish').Path "$version-release-notes.md"
    $entry.Groups[1].Value.Trim() | Set-Content -LiteralPath $notesPath -Encoding utf8
    $packArgs += @('--releaseNotes', $notesPath)
}
& $vpk @packArgs
if ($LASTEXITCODE -ne 0) { throw 'Installer packaging failed.' }
