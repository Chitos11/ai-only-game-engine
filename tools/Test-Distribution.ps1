#requires -Version 7.2
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$folder = (Resolve-Path -LiteralPath $Directory).Path
$expected = foreach ($part in 'SDK/gpu', 'Games/Relay', 'Games/Sunpost', 'Games/Skyway') {
    foreach ($file in 'Engine.Gpu.dll', 'SDL3-CS.dll', 'SDL3.dll', 'SDL3_ttf.dll',
                      'LICENSE-SDL3-CS.txt', 'LICENSE-SDL.txt', 'LICENSE-SDL_ttf.txt') {
        "$part/$file"
    }
}
$expected += 'SDK/gpu/libSDL3.so', 'SDK/gpu/libSDL3_ttf.so'
$actual = Get-ChildItem -LiteralPath $folder -Recurse -File |
    Where-Object { $_.Name -match '^(lib)?SDL3|^Engine\.Gpu\.dll$|^LICENSE-SDL' } |
    ForEach-Object { [IO.Path]::GetRelativePath($folder, $_.FullName).Replace('\', '/') }
if (Compare-Object $expected $actual) { throw 'Unexpected SDL runtime or notice inventory' }
foreach ($part in 'SDK', 'Games/Relay', 'Games/Sunpost', 'Games/Skyway') {
    foreach ($file in 'NVorbis.dll', 'LICENSE-NVorbis.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $folder "$part/$file") -PathType Leaf)) { throw "Missing $part/$file" }
    }
}
foreach ($part in 'SDK', 'Games/Relay', 'Games/Sunpost', 'Games/Skyway') {
    $models = $part -in 'SDK', 'Games/Skyway'
    foreach ($file in 'Engine.Models.dll', 'SharpGLTF.Core.dll', 'LICENSE-SharpGLTF.txt', 'StbImageSharp.dll', 'LICENSE-StbImageSharp.txt') {
        if ((Test-Path -LiteralPath (Join-Path $folder "$part/$file") -PathType Leaf) -ne $models) {
            throw "Unexpected model library or notice inventory in $part for $file"
        }
    }
}
foreach ($fonts in 'SDK/fonts', 'Games/Relay/data/fonts', 'Games/Sunpost/data/fonts', 'Games/Skyway/data/fonts') {
    foreach ($file in 'LICENSE', 'NOTICE.txt', 'NotoSansKR-Regular.otf') {
        if (!(Test-Path -LiteralPath (Join-Path $folder "$fonts/$file") -PathType Leaf)) { throw "Missing $fonts/$file" }
    }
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
    & (Join-Path $PSScriptRoot 'Test-DefaultWindow.ps1') -Game $game
    $report = & $game --help | ConvertFrom-Json
    if (!$report.support.form.EndsWith('agent-report.yml')) { throw "No issue form for $name" }
    $probe = & $game run --replay (Join-Path $data 'win.json') | ConvertFrom-Json
    if (!$probe.finished -or $probe.state.status -notin 'won', 'delivered') { throw "$name did not finish" }
    Write-Output "$name won at tick $($probe.tick)."
}
& (Join-Path $PSScriptRoot 'Test-Sdk.ps1') -Sdk (Join-Path $folder 'SDK/engine.exe')
