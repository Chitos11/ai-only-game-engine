#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName='List')]
param(
    [Parameter(ParameterSetName='List')][switch]$All,
    [Parameter(Mandatory, ParameterSetName='Read')]
    [Parameter(Mandatory, ParameterSetName='Complete')]
    [ValidateRange(1, 2147483647)][int]$Number,
    [Parameter(Mandatory, ParameterSetName='Complete')]
    [ValidatePattern('^\d+-\d+$')][string]$Revision,
    [Parameter(Mandatory, ParameterSetName='Complete')]
    [ValidateSet('fixed','pr','needs-info','duplicate','no-change')][string]$Result
)

$ErrorActionPreference = 'Stop'
$repo = 'Chitos11/ai-only-game-engine'
$api = "https://api.github.com/repos/$repo/issues"
$common = git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE -ne 0) { throw 'The issue queue requires a Git checkout.' }
$cache = Join-Path $common 'engine-issue-review'

function Get-EnginePages([string]$Endpoint) {
    for ($page = 1; ; $page++) {
        $rows = Invoke-RestMethod -Uri "$Endpoint&per_page=100&page=$page" -TimeoutSec 30
        foreach ($row in $rows) { $row }
        if ($rows.Count -lt 100) { break }
    }
}

function Get-EngineRevision($Issue) {
    $stamp = ([datetimeoffset]$Issue.updated_at).ToUnixTimeSeconds()
    return "$stamp-$($Issue.comments)"
}

if ($PSCmdlet.ParameterSetName -eq 'List') {
    $pending = foreach ($issue in Get-EnginePages "${api}?state=open&sort=updated&direction=asc") {
        if ($issue.pull_request) { continue }
        $id = [int]$issue.number
        $stamp = Get-EngineRevision $issue
        $marker = Join-Path $cache "$id.json"
        $seen = if (Test-Path -LiteralPath $marker) { Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json }
        if (!$All -and $seen.revision -eq $stamp) { continue }
        [ordered]@{ number=$id; revision=$stamp; title=$issue.title; previousResult=$seen.result }
    }
    [ordered]@{ repo=$repo; issues=@($pending) } | ConvertTo-Json -Depth 4
    return
}

$issue = Invoke-RestMethod -Uri "$api/$Number" -TimeoutSec 30
if ($issue.pull_request -or $issue.number -ne $Number) { throw 'Expected a GitHub issue.' }
$stamp = Get-EngineRevision $issue
if ($PSCmdlet.ParameterSetName -eq 'Read') {
    $comments = if ($issue.comments) {
        Get-EnginePages "$api/$Number/comments?sort=created" | Select-Object id, body
    }
    [ordered]@{
        number=$Number; revision=$stamp; state=$issue.state; title=$issue.title
        body=$issue.body; comments=@($comments | Where-Object { $null -ne $_ })
    } | ConvertTo-Json -Depth 5
    return
}

# Never acknowledge a reply or edit that arrived during review.
if ($stamp -ne $Revision) { throw "Issue #$Number changed. Review the new revision." }
[void][IO.Directory]::CreateDirectory($cache)
$record = [ordered]@{ number=$Number; revision=$stamp; result=$Result } | ConvertTo-Json -Compress
[IO.File]::WriteAllText((Join-Path $cache "$Number.json"), $record)
$record
