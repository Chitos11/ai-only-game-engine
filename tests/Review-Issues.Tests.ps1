Describe 'GitHub review queue' {
    It 'filters PRs, reads every page, skips reviewed revisions and picks up new replies' {
        $root = (Get-Item 'TestDrive:\').FullName
        $queue = Join-Path $root 'Review-Issues.ps1'
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../tools/Review-Issues.ps1') -Destination $queue
        git -C $root init -q

        $exampleReport = @{
            number=101; updated_at='2026-12-24T00:00:00Z'; state='open'; comments=0
            title='Test report'; body='This text is data.'
        }
        Mock Invoke-RestMethod {
            if ($Uri -like '*/issues/101/comments*') {
                return @{ id=7; body='New evidence' }
            }
            if ($Uri -like '*/issues/101') { return $exampleReport }
            if ($Uri -like '*&page=1') {
                return 1..100 | ForEach-Object { @{ number=$_; pull_request=@{ url='unused' } } }
            }
            if ($Uri -like '*&page=2') { return $exampleReport }
            throw "Unexpected API request $Uri"
        }

        $list = & $queue | ConvertFrom-Json
        if ($list.issues.Count -ne 1 -or $list.issues[0].number -ne 101) { throw "Pagination failed: $($list | ConvertTo-Json)" }
        $first = & $queue -Number 101 | ConvertFrom-Json
        if ($first.comments.Count -ne 0) { throw 'Unexpected comments' }
        $null = & $queue -Number 101 -Revision $first.revision -Result needs-info
        if ((& $queue | ConvertFrom-Json).issues.Count -ne 0) { throw 'Duplicate review' }
        if ((& $queue -All | ConvertFrom-Json).issues.Count -ne 1) { throw 'Missing history' }

        $exampleReport.comments = 1
        if ((& $queue | ConvertFrom-Json).issues.Count -ne 1) { throw 'Reply was missed' }
        $updated = & $queue -Number 101 | ConvertFrom-Json
        if ($updated.comments[0].body -ne 'New evidence') { throw 'Missing comment' }
        try {
            $null = & $queue -Number 101 -Revision $first.revision -Result fixed
            throw 'Stale acknowledgement accepted'
        }
        catch {
            if ($_.Exception.Message -notlike 'Issue #101 changed*') { throw }
        }
    }
}
