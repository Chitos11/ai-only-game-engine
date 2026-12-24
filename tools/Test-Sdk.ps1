#requires -Version 7.2
param([string]$Sdk = (Join-Path $PSScriptRoot '../artifacts/sdk/engine.exe'))
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$engine = (Resolve-Path -LiteralPath $Sdk).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$folder = [IO.Directory]::CreateTempSubdirectory('EngineSdk-').FullName
try {
    $templates = (& $engine templates | ConvertFrom-Json).templates
    foreach ($required in 'starter', 'relay', 'sunpost', 'skyway') {
        if ($required -notin $templates) { throw "Missing template $required" }
    }
    foreach ($template in $templates) {
        $project = Join-Path $folder "New $template"
        $result = & $engine new --name TestGame --template $template --out $project | ConvertFrom-Json
        if (!$result.ok -or !(Test-Path -LiteralPath $result.project)) { throw 'Scaffold failed.' }
        $instructions = Get-Content -LiteralPath (Join-Path $project 'AGENTS.md') -Raw
        if (!$result.support.form.EndsWith('agent-report.yml') -or
            !$instructions.Contains($result.support.form) -or !$instructions.Contains('report --out issue.md')) {
            throw "Agent reporting instructions missing from $template"
        }
        $hash = (Get-FileHash -LiteralPath $result.project).Hash
        $PSNativeCommandUseErrorActionPreference = $false
        $null = & $engine new --name Other --template $template --out $project 2>$null
        $PSNativeCommandUseErrorActionPreference = $true
        if ($LASTEXITCODE -ne 2 -or (Get-FileHash -LiteralPath $result.project).Hash -ne $hash) {
            throw 'Generator accepted a non-empty destination.'
        }
        $publish = Join-Path $folder "Build $template"
        dotnet publish $result.project -c Release -o $publish -v quiet
        $game = Join-Path $publish 'TestGame.exe'
        $data = Join-Path $publish 'data'
        $scene = & $game validate | ConvertFrom-Json
        if (!$scene.ok) { throw "Invalid generated level for $template" }
        $null = & $game describe | ConvertFrom-Json
        $report = Join-Path $folder "$template.md"
        $draft = & $game report --out $report | ConvertFrom-Json
        if ($draft.published -ne $false -or !(Test-Path -LiteralPath $report) -or
            !(Test-Path -LiteralPath (Join-Path $project 'REPORTING.md')) -or
            !(Test-Path -LiteralPath (Join-Path $publish 'REPORTING.md'))) { throw 'Issue guide missing' }
        $checks = Join-Path $data 'checks.json'
        $replay = Join-Path $data 'win.json'
        $options = @()
        if ($template -eq 'relay') {
            $replay = Join-Path $data 'hit.json'
            $options = @('--entity', 'player')
        }
        $test = & $game verify --replay $replay --checks $checks @options | ConvertFrom-Json
        $image = Join-Path $folder "$template.png"
        $null = & $game capture --replay $replay --ticks 15 --out $image
        if (!$test.ok -or (Get-Item -LiteralPath $image).Length -eq 0) { throw "Failed $template smoke test" }
        Write-Output "Verified $template from a standalone project at tick $($test.tick)"
    }
}
finally {
    $full = (Resolve-Path -LiteralPath $folder).Path
    if ($full -eq $folder -and [IO.Path]::GetRelativePath($temp, $full) -match '^EngineSdk-[^\\/]+$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
