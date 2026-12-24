#requires -Version 7.2
param([string]$Output = (Join-Path $PSScriptRoot '../artifacts/releases'), [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$revision = git -C $root rev-parse HEAD
if (!$CheckOnly) {
    $destination = [IO.Directory]::CreateDirectory($Output).FullName
    $base = "AI-Only-Game-Engine-$version-win-x64"
    $package = Join-Path $destination $base
    $archive = "$package.zip"
    if ((Test-Path -LiteralPath $package) -or (Test-Path -LiteralPath $archive)) {
        throw "Output already exists. Select another -Output directory for $base."
    }
}
$games = @('Relay','Sunpost','Skyway')
$stage = [IO.Directory]::CreateTempSubdirectory('EnginePackage-').FullName
try {
    foreach ($item in @('SDK') + $games) {
        if ($item -eq 'SDK') {
            $project = Join-Path $root 'src/Engine.Tool'
            $outDir = Join-Path $stage 'SDK'
        } else {
            $project = Join-Path $root "samples/$item"
            $outDir = Join-Path $stage "Games/$item"
        }
        dotnet publish $project -c Release --no-self-contained -p:CopyOutputSymbolsToPublishDirectory=false -o $outDir -v quiet
    }
    foreach ($file in 'LICENSE', 'docs/REPORTING.md', 'docs/START.md') {
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination $stage
    }
    [ordered]@{ version=$version; revision=$revision; games=$games; runtime='.NET 10 Desktop x64' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'manifest.json') -Encoding utf8
    if ($CheckOnly) {
        & (Join-Path $PSScriptRoot 'Test-Distribution.ps1') -Directory $stage
        return
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive)
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $package)
    & (Join-Path $PSScriptRoot 'Test-Distribution.ps1') -Directory $package
    Get-Item -LiteralPath $archive | Select-Object FullName, Length
}
finally {
    $dir = (Resolve-Path -LiteralPath $stage).Path
    if ($dir -eq $stage -and [IO.Path]::GetRelativePath([IO.Path]::GetTempPath(), $dir) -match '^EnginePackage-[^\\/]+$') {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
}
