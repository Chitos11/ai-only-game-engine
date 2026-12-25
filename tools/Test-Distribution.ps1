#requires -Version 7.2
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$folder = (Resolve-Path -LiteralPath $Directory).Path
if (Get-ChildItem -LiteralPath $folder -Recurse -File | Where-Object { $_.Name -match '^(lib)?SDL3|^Engine\.Gpu\.' }) {
    throw 'Offscreen GPU dependencies leaked into the distribution'
}
$manifest = Get-Content -LiteralPath (Join-Path $folder 'manifest.json') -Raw | ConvertFrom-Json
foreach ($name in 'LICENSE', 'REPORTING.md', 'START.md', 'SDK/engine.exe') {
    if (!(Test-Path -LiteralPath (Join-Path $folder $name) -PathType Leaf)) { throw "Missing $name" }
}
foreach ($required in 'Relay', 'Sunpost', 'Skyway') {
    if ($required -notin $manifest.games) { throw "Missing $required" }
}
foreach ($name in $manifest.games) {
    if ($name -notin 'Relay', 'Sunpost', 'Skyway') { throw "Unexpected game name" }
    $game = Join-Path $folder "Games/$name/$name.exe"
    $data = Join-Path $folder "Games/$name/data"
    $report = & $game --help | ConvertFrom-Json
    if (!$report.support.form.EndsWith('agent-report.yml')) { throw "No issue form for $name" }
    $probe = & $game run --replay (Join-Path $data 'win.json') | ConvertFrom-Json
    if (!$probe.finished -or $probe.state.status -notin 'won', 'delivered') { throw "$name did not finish" }
    Write-Output "$name won at tick $($probe.tick)."
}
& (Join-Path $PSScriptRoot 'Test-Sdk.ps1') -Sdk (Join-Path $folder 'SDK/engine.exe')
