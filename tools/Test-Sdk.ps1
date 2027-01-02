#requires -Version 7.2
param([string]$Sdk = (Join-Path $PSScriptRoot '../artifacts/sdk/engine.exe'))
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$engine = (Resolve-Path -LiteralPath $Sdk).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$folder = [IO.Directory]::CreateTempSubdirectory('EngineSdk-').FullName
function Test-RenderedGame($Game, $Name) {
    $root = Split-Path -Parent $Game
    foreach ($file in 'SDL3.dll', 'SDL3_ttf.dll', 'LICENSE-SDL.txt', 'LICENSE-SDL3-CS.txt', 'LICENSE-SDL_ttf.txt',
                      'NVorbis.dll', 'LICENSE-NVorbis.txt', 'data/fonts/LICENSE', 'data/fonts/NOTICE.txt', 'data/fonts/NotoSansKR-Regular.otf') {
        if (!(Test-Path -LiteralPath (Join-Path $root $file))) { throw "Missing $Name $file" }
    }
    if (Get-ChildItem $root -Recurse -Filter '*.so*') { throw "Linux library published in $Name" }
    & (Join-Path $PSScriptRoot 'Test-DefaultWindow.ps1') -Game $Game
    $desc = & $Game describe | ConvertFrom-Json
    $json = Get-Content -LiteralPath (Join-Path $root 'data/fonts.json') -Raw
    if (!(Test-Json -Json $json -Schema ($desc.fonts | ConvertTo-Json -Depth 100))) { throw 'Invalid font schema' }
    $png = Join-Path $folder "$Name-render.png"
    $rendered = & $Game render --out $png | ConvertFrom-Json
    if (!$rendered.ok -or $rendered.warnings -or (Get-Item $png).Length -le 0) { throw "Could not render $Name" }
}
try {
    $templates = (& $engine templates | ConvertFrom-Json).templates
    $action = Join-Path $folder 'Action modules'
    $generated = & $engine new --name Probe --template sunpost --modules action2d --out $action | ConvertFrom-Json
    if (!$generated.ok) { throw 'Failed to create the optional 2D modules.' }
    # Compile and run a consumer against the copied DLLs, outside the source tree.
    @'
using Engine.Audio;
using Engine.Physics2D;
using Engine.TwoD;
using Engine.Direct3D11;
using System.Numerics;
using System.Runtime.CompilerServices;

internal static class ProbeModules
{
    [ModuleInitializer]
    internal static void Run()
    {
        var physics = new PhysicsWorld2D(Vector2.Zero);
        physics.Create("box", Vector2.One).Box(Vector2.One);
        if (physics.Raycast(Vector2.Zero, new(2, 2)) == null) throw new Exception("Missing collision.");
        using var audio = new AudioMixer();
        audio.Play(Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"));
        audio.Read(new float[1024]);
        var animator = new Animator2D(60);
        animator.Play(new AnimationClip2D(30, [new(0)]));
        using var gpu = new SpriteRenderer2D(8, 8, ShaderDriver.Warp);
        using var tex = gpu.CreateTexture(1, 1, [-1]);
        gpu.Begin();
        gpu.Draw(tex, Matrix3x2.Identity);
        gpu.End();
        if (gpu.Pixels[0] != -1) throw new Exception("Lost the sprite.");
    }
}
'@ | Set-Content -LiteralPath (Join-Path $action 'ProbeModules.cs') -Encoding utf8
    $standalone = Join-Path $folder 'Action build'
    dotnet publish $generated.project -c Release -o $standalone -v quiet
    Test-RenderedGame (Join-Path $standalone 'Probe.exe') 'action2d'
    $probe = & (Join-Path $standalone 'Probe.exe') validate | ConvertFrom-Json
    if (!$probe.ok) { throw 'Standalone module probe failed.' }
    foreach ($notice in 'THIRD-PARTY-NOTICES.txt','ACTION2D-NOTICES.txt','ACTION2D.md') {
        if (!(Test-Path -LiteralPath (Join-Path $standalone $notice))) { throw "Missing $notice" }
    }
    Write-Output 'Verified optional action2d modules from a standalone project.'
    foreach ($required in 'starter', 'relay', 'sunpost', 'skyway') {
        if ($required -notin $templates) { throw "Missing template $required" }
    }
    foreach ($template in $templates) {
        $project = Join-Path $folder "New $template"
        $result = & $engine new --name TestGame --template $template --out $project | ConvertFrom-Json
        if (!$result.ok -or !(Test-Path -LiteralPath $result.project)) { throw 'Scaffold failed.' }
        $android = & $engine android --project $project | ConvertFrom-Json
        if (!$android.ok -or !(Test-Path -LiteralPath (Join-Path $project 'android/Android.csproj'))) {
            throw "Android scaffold failed for $template"
        }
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
        Test-RenderedGame $game $template
        $scene = & $game validate | ConvertFrom-Json
        if (!$scene.ok) { throw "Invalid generated level for $template" }
        $description = & $game describe | ConvertFrom-Json
        $level = Get-Content -LiteralPath (Join-Path $data 'level.json') -Raw
        if ($description.scene.properties.format.const -ne 1 -or
            !(Test-Json -Json $level -Schema ($description.scene | ConvertTo-Json -Depth 100))) {
            throw "Published scene does not match the $template schema."
        }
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
        $schema = $description.replay | ConvertTo-Json -Depth 100
        $v1 = Get-Content -LiteralPath $replay -Raw
        $v2 = [ordered]@{
            format = 2
            engineVersion = (Get-Item -LiteralPath (Join-Path $publish 'Engine.Core.dll')).VersionInfo.ProductVersion
            gameVersion = (Get-Item -LiteralPath (Join-Path $publish 'TestGame.dll')).VersionInfo.ProductVersion
            sceneHash = $scene.sceneHash
            tickRate = $scene.tickRate
            inputs = ConvertFrom-Json -InputObject $v1 -NoEnumerate
        } | ConvertTo-Json -Depth 100
        if (!(Test-Json -Json $v1 -Schema $schema) -or !(Test-Json -Json $v2 -Schema $schema)) {
            throw "Replay does not match the $template schema."
        }
        $recording = Join-Path $folder "$template-v2.json"
        Set-Content -LiteralPath $recording -Value $v2 -Encoding utf8
        $test = & $game verify --replay $replay --checks $checks @options | ConvertFrom-Json
        $recorded = & $game verify --replay $recording --checks $checks @options | ConvertFrom-Json
        if (!$recorded.ok -or $recorded.tick -ne $test.tick -or $recorded.warnings) {
            throw "Generated $template failed to replay the same inputs as v2."
        }
        $trace = Join-Path $folder "$template.jsonl"
        $baseline = & $game trace --replay $replay --out $trace | ConvertFrom-Json
        $comparison = & $game diff --before $trace --replay $recording | ConvertFrom-Json
        if (!$baseline.ok -or !$comparison.ok -or $comparison.comparedTicks -ne $baseline.ticks -or
            $baseline.ticks -lt 2 -or !$instructions.Contains('trace --replay') -or !$instructions.Contains('diff --before')) {
            throw "Generated $template did not reproduce its trace."
        }
        $tick = if ($template -eq 'relay') { 55 } else { 100 }
        $state = & $game inspect --replay $replay --ticks $tick | ConvertFrom-Json
        if (!$state.ok -or $state.unregistered.Count -ne 0 -or !$state.entities.Count -or
            ($template -ne 'starter' -and !$state.resources."$template.progress")) {
            throw "Incomplete state for $template"
        }
        if ($template -eq 'starter' -and ($state.entities[0].components.'starter.position'.x -ne $tick -or
            $state.resources.'starter.rules'.goal -ne 120)) {
            throw 'Unexpected starter position or goal.'
        }
        $save = Join-Path $folder "$template.json"
        $snapshot = & $game snapshot --replay $replay --ticks $tick --out $save | ConvertFrom-Json
        if (!$snapshot.ok -or $snapshot.tick -ne $tick -or $snapshot.hash -ne (Get-FileHash $save).Hash) {
            throw "Invalid snapshot for $template"
        }
        $image = Join-Path $folder "$template.png"
        $captureOptions = @('--renderer', 'winforms')
        if ($template -eq 'skyway') { $captureOptions = @('--renderer', 'warp') }
        $baseline = & $game capture @captureOptions --replay $replay --ticks 15 --out $image | ConvertFrom-Json
        if ($template -eq 'skyway') {
            if ($baseline.renderer.backend -ne 'warp') { throw 'Expected WARP for shader comparison.' }
            if (!(Test-Path -LiteralPath (Join-Path $publish 'THIRD-PARTY-NOTICES.txt'))) { throw 'Missing shader library notices.' }
            $shader = Join-Path $data 'Prism.hlsl'
            $alt = Join-Path $folder 'Prism.png'
            $preview = & $game capture --renderer warp --shader $shader --replay $replay --ticks 15 --out $alt | ConvertFrom-Json
            if ($preview.renderer.backend -ne 'warp' -or $preview.renderer.shader -ne 'Prism.hlsl' -or
                (Get-FileHash $alt).Hash -eq (Get-FileHash $image).Hash) { throw 'Custom HLSL was not used.' }
            $broken = Join-Path $folder 'invalid.hlsl'
            $failure = Join-Path $folder 'compiler.json'
            'invalid shader' | Set-Content -LiteralPath $broken
            $PSNativeCommandUseErrorActionPreference = $false
            $invalidImage = Join-Path $folder 'invalid.png'
            $null = & $game capture --renderer warp --shader $broken --out $invalidImage 2>$failure
            $compilerExit = $LASTEXITCODE
            $PSNativeCommandUseErrorActionPreference = $true
            if ($compilerExit -ne 2 -or (Test-Path -LiteralPath $invalidImage) -or
                (Get-Content $failure -Raw | ConvertFrom-Json).error -notmatch 'VSMain') {
                throw 'Expected structured shader compiler failure.'
            }
            # Check recovery and leave the host with a successful native exit after the expected failure.
            $recovered = & $game capture --renderer auto --out $invalidImage | ConvertFrom-Json
            if (!$recovered.ok -or $recovered.renderer.backend -notin 'gpu','cpu' -or
                (Get-Item -LiteralPath $invalidImage).Length -eq 0) { throw 'Automatic renderer selection failed.' }
        }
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
