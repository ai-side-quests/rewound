# Builds Rewound's installer: publishes the app (self-contained, win-x64) to publish\app, then compiles
# installer\rewound.iss with Inno Setup 6. The version comes from <Version> in Rewound.App.csproj.
# Output: installer\Output\Rewound-Setup-<version>.exe. Used locally and by .github/workflows/release.yml.
param(
    # ISCC.exe; found in the usual Inno Setup 6 folders when not given.
    [string]$Iscc,
    # Skip the publish step and package what's already in publish\app.
    [switch]$NoPublish
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\Rewound.App\Rewound.App.csproj'
$publish = Join-Path $root 'publish\app'

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project." }
Write-Host "Rewound $version"

if (-not $NoPublish) {
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=none -o $publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
}

if (-not $Iscc) {
    $Iscc = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw 'Inno Setup 6 not found. Install it (https://jrsoftware.org/isinfo.php) or pass -Iscc.' }

& $Iscc "/DAppVersion=$version" "/DSourceDir=$publish" (Join-Path $PSScriptRoot 'rewound.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)." }
Get-Item (Join-Path $PSScriptRoot "Output\Rewound-Setup-$version.exe")
