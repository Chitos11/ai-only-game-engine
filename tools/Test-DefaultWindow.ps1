#requires -Version 7.2
param([Parameter(Mandatory)][string]$Game)

# Exercise the published executable as launched by the player, without a renderer flag.
$start = [Diagnostics.ProcessStartInfo]::new($Game)
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.Environment['SDL_AUDIO_DRIVER'] = 'dummy'
$player = [Diagnostics.Process]::Start($start)
try {
    $output = $player.StandardOutput.ReadToEndAsync()
    $errors = $player.StandardError.ReadToEndAsync()
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (!$player.HasExited -and $player.MainWindowHandle -eq [IntPtr]::Zero -and $wait.Elapsed.TotalSeconds -lt 30) {
        Start-Sleep -Milliseconds 100
        $player.Refresh()
    }
    if ($player.HasExited -or $player.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Default game window did not open.' }
    Start-Sleep -Milliseconds 1000
    if (!$player.CloseMainWindow() -or !$player.WaitForExit(30000)) { throw 'Default game window did not close.' }
    $result = $output.GetAwaiter().GetResult() | ConvertFrom-Json
    if ($player.ExitCode -ne 0 -or !$result.ok -or !$result.driver -or !$result.device -or
        $result.renderer -or $null -eq $result.vsync) { throw 'Expected SDL startup and shutdown.' }
    Write-Output "Default SDL window passed for $([IO.Path]::GetFileName($Game)) using $($result.driver)"
}
finally {
    if (!$player.HasExited) { $player.Kill(); $player.WaitForExit() }
    $player.Dispose()
}
