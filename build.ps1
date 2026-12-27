$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $Root 'src'
$BinDir = Join-Path $Root 'bin'
$Csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $Csc)) {
    throw "Could not find csc.exe at $Csc (.NET Framework 4.8 required)."
}

if (-not (Test-Path $BinDir)) {
    New-Item -ItemType Directory -Path $BinDir -Force | Out-Null
}

$OutExe = Join-Path $BinDir 'LocalClip.exe'
$Sources = @(
    (Join-Path $SrcDir 'Config.cs'),
    (Join-Path $SrcDir 'KeyboardFilter.cs'),
    (Join-Path $SrcDir 'ObsWsClient.cs'),
    (Join-Path $SrcDir 'GameWatcher.cs'),
    (Join-Path $SrcDir 'DeviceInspectorForm.cs'),
    (Join-Path $SrcDir 'TrayAppContext.cs'),
    (Join-Path $SrcDir 'Program.cs')
)

$ArgsList = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/platform:anycpu',
    "/out:$OutExe",
    '/reference:System.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Web.Extensions.dll'
) + $Sources

& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Copy-Item -LiteralPath (Join-Path $Root 'games.txt') -Destination (Join-Path $BinDir 'games.txt') -Force
Copy-Item -LiteralPath (Join-Path $Root 'config.example.json') -Destination (Join-Path $BinDir 'config.example.json') -Force

$Info = Get-Item $OutExe
Write-Host ("Built {0} ({1:N1} KB)" -f $Info.FullName, ($Info.Length / 1KB))
