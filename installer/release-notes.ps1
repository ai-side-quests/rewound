# Prints the release notes for one version, in Markdown, from the app's own changelog
# (src/Rewound.App/Helpers/Releases.cs), so the GitHub Release says the same as the Changelog page.
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Get-Content (Join-Path $root 'src\Rewound.App\Helpers\Releases.cs') -Raw

# new("0.8.0", new DateOnly(2026, 12, 13), "Title",
# [
#     "A change.",
# ]),
$pattern = 'new\("' + [regex]::Escape($Version) + '",\s*new DateOnly\((\d+),\s*(\d+),\s*(\d+)\),\s*"((?:[^"\\]|\\.)*)",\s*\[(.*?)\]\)'
$m = [regex]::Match($source, $pattern, 'Singleline')
if (-not $m.Success) { throw "No entry for $Version in Releases.cs. Add one (it shows on the Changelog page too)." }

function Unescape([string]$s) { $s -replace '\\"', '"' -replace '\\\\', '\' }
$date = '{0:00}/{1:00}/{2}' -f [int]$m.Groups[2].Value, [int]$m.Groups[3].Value, $m.Groups[1].Value
$lines = @("## $(Unescape $m.Groups[4].Value)", '', "Released $date.", '')
foreach ($item in [regex]::Matches($m.Groups[5].Value, '"((?:[^"\\]|\\.)*)"')) { $lines += "- $(Unescape $item.Groups[1].Value)" }
$lines += ''
$lines += 'Download **Rewound-Setup-' + $Version + '.exe** below and run it. Windows asks for permission, because Rewound installs into Program Files for everyone on the PC. If SmartScreen says "Windows protected your PC", click **More info**, then **Run anyway** (the installer isn''t code-signed).'
$lines -join "`n"
