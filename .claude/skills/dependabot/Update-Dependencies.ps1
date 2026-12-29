[CmdletBinding()]
param(
    [switch] $Merge
)

$ErrorActionPreference = 'Stop'

$expectedFiles = @(
    '(^|/)Directory\.(Packages|Build)\.props$',
    '\.csproj$',
    '(^|/)global\.json$',
    '(^|/)dotnet-tools\.json$',
    '(^|/)packages\.lock\.json$',
    '^\.github/workflows/[^/]+\.ya?ml$')
$dependabotLogin = '^(app/)?dependabot(\[bot\])?$'
$passed = @('SUCCESS', 'NEUTRAL', 'SKIPPED')
$failed = @('FAILURE', 'ERROR', 'CANCELLED', 'TIMED_OUT', 'ACTION_REQUIRED', 'STARTUP_FAILURE', 'STALE')
$fields = 'number,title,url,state,author,headRefName,headRefOid,baseRefName,isDraft,isCrossRepository,mergeable,files,commits,statusCheckRollup'

function Invoke-Tool {
    param([string] $Tool, [string[]] $Arguments, [switch] $AllowFailure)

    $output = & $Tool @Arguments
    if ($LASTEXITCODE -ne 0 -and -not $AllowFailure) {
        throw "$Tool $($Arguments -join ' ') failed."
    }

    return @($output | Where-Object { $_ })
}

function Get-Json {
    param([string[]] $Arguments)

    return (Invoke-Tool 'gh' $Arguments) -join "`n" | ConvertFrom-Json
}

function Get-PullRequest {
    param([int] $Number)

    for ($attempt = 0; $attempt -lt 10; $attempt++) {
        $pullRequest = Get-Json @('pr', 'view', "$Number", '--json', $fields)
        if ($pullRequest.mergeable -ne 'UNKNOWN') {
            break
        }

        Start-Sleep -Seconds 3
    }

    return $pullRequest
}

function Get-Checks {
    param($PullRequest)

    foreach ($check in $PullRequest.statusCheckRollup) {
        if ($check.__typename -eq 'StatusContext') {
            [pscustomobject]@{ Name = $check.context; Result = $check.state; Link = $check.targetUrl }
        }
        elseif ($check.status -ne 'COMPLETED') {
            [pscustomobject]@{ Name = $check.name; Result = 'PENDING'; Link = $check.detailsUrl }
        }
        else {
            [pscustomobject]@{ Name = $check.name; Result = $check.conclusion; Link = $check.detailsUrl }
        }
    }
}

function Get-Verdict {
    param($PullRequest)

    $reasons = @()
    if ($PullRequest.author.login -notmatch $dependabotLogin -or $PullRequest.isCrossRepository) {
        $reasons += 'it was not opened by Dependabot in this repository'
    }

    $otherAuthors = @($PullRequest.commits | ForEach-Object { $_.authors } | ForEach-Object { $_.login } | Where-Object { $_ -notmatch $dependabotLogin })
    if ($otherAuthors.Count -gt 0) {
        $reasons += "it has commits by someone else: $(($otherAuthors | Select-Object -Unique) -join ', ')"
    }

    $otherFiles = @($PullRequest.files | ForEach-Object { $_.path } | Where-Object { $path = $_; -not ($expectedFiles | Where-Object { $path -match $_ }) })
    if ($otherFiles.Count -gt 0) {
        $reasons += "it changes files a version update does not touch: $($otherFiles -join ', ')"
    }

    if ($PullRequest.isDraft) {
        $reasons += 'it is a draft'
    }

    if ($PullRequest.baseRefName -ne 'main') {
        $reasons += "it targets $($PullRequest.baseRefName) instead of main"
    }

    if ($reasons.Count -gt 0) {
        return [pscustomobject]@{ State = 'REVIEW'; Text = $reasons -join '; ' }
    }

    $checks = @(Get-Checks $PullRequest)
    $red = @($checks | Where-Object { $failed -contains $_.Result })
    if ($red.Count -gt 0) {
        return [pscustomobject]@{ State = 'FAILED'; Text = "failed checks: $(($red | ForEach-Object { $_.Name }) -join ', ')"; Checks = $red }
    }

    if ($checks.Count -eq 0) {
        return [pscustomobject]@{ State = 'WAITING'; Text = 'no check has reported yet' }
    }

    $open = @($checks | Where-Object { $passed -notcontains $_.Result })
    if ($open.Count -gt 0) {
        return [pscustomobject]@{ State = 'WAITING'; Text = "checks still running: $(($open | ForEach-Object { $_.Name }) -join ', ')" }
    }

    if ($PullRequest.mergeable -eq 'CONFLICTING') {
        return [pscustomobject]@{ State = 'CONFLICT'; Text = 'it conflicts with main; Dependabot usually rebases it on its own' }
    }

    if ($PullRequest.mergeable -ne 'MERGEABLE') {
        return [pscustomobject]@{ State = 'WAITING'; Text = 'GitHub has not decided yet whether it can be merged' }
    }

    return [pscustomobject]@{ State = 'GREEN'; Text = "all checks passed: $(($checks | ForEach-Object { $_.Name }) -join ', ')" }
}

function Write-FailureLog {
    param($Checks)

    foreach ($check in $Checks) {
        Write-Output "  Failed check: $($check.Name), $($check.Link)"
        if ($check.Link -notmatch '/actions/runs/(?<run>\d+)/job/(?<job>\d+)') {
            continue
        }

        $job = $Matches['job']
        $log = @(Invoke-Tool 'gh' @('run', 'view', '--job', $job, '--log-failed') -AllowFailure)
        $relevant = @($log |
                ForEach-Object { ($_ -split "`t")[-1] -replace '^\S*\d{4}-\d\d-\d\dT\S+\s', '' } |
                Where-Object { $_ -match '\berror\b|##\[error\]|\bfailed\b|Exception|Assert\.|Expected:|Actual:' -and $_ -notmatch '\b0 Error\(s\)|\bfailed: 0\b' } |
                ForEach-Object { $_.Trim() } |
                Select-Object -Unique |
                Select-Object -First 30)
        foreach ($line in $relevant) {
            Write-Output "    $($line.Substring(0, [Math]::Min(300, $line.Length)))"
        }

        Write-Output "  Full log: gh run view --job $job --log-failed"
    }
}

function Merge-PullRequest {
    param($PullRequest)

    $number = "$($PullRequest.number)"
    Invoke-Tool 'gh' @('pr', 'review', $number, '--approve') -AllowFailure | Out-Null
    Invoke-Tool 'gh' @('pr', 'merge', $number, '--squash', '--delete-branch', '--match-head-commit', $PullRequest.headRefOid) -AllowFailure | Out-Null

    return (Get-Json @('pr', 'view', $number, '--json', 'state')).state -eq 'MERGED'
}

function Remove-FinishedBranches {
    Invoke-Tool 'git' @('fetch', '--prune', '--quiet', 'origin') | Out-Null
    foreach ($line in Invoke-Tool 'git' @('ls-remote', '--heads', 'origin', 'refs/heads/dependabot/*')) {
        $branch = ($line -split '\s+')[1] -replace '^refs/heads/', ''
        $pullRequests = @(Get-Json @('pr', 'list', '--head', $branch, '--state', 'all', '--json', 'number,state') | ForEach-Object { $_ })
        if ($pullRequests.Count -eq 0 -or ($pullRequests | Where-Object { $_.state -eq 'OPEN' })) {
            continue
        }

        Invoke-Tool 'git' @('push', '--quiet', 'origin', '--delete', $branch) | Out-Null
        Write-Output "Deleted remote branch $branch, pull request $(($pullRequests | ForEach-Object { "#$($_.number)" }) -join ', ') is finished."
    }

    Invoke-Tool 'git' @('fetch', '--prune', '--quiet', 'origin') | Out-Null
    $current = @(Invoke-Tool 'git' @('branch', '--show-current'))[0]
    foreach ($branch in Invoke-Tool 'git' @('for-each-ref', '--format=%(refname:short)', 'refs/heads/dependabot')) {
        if (@(Invoke-Tool 'git' @('branch', '--remotes', '--list', "origin/$branch")).Count -gt 0) {
            continue
        }

        $otherAuthors = @(Invoke-Tool 'git' @('log', '--format=%an', "origin/main..$branch") | Where-Object { $_ -notmatch $dependabotLogin })
        if ($branch -eq $current -or $otherAuthors.Count -gt 0) {
            Write-Output "Kept local branch ${branch}: it is checked out or holds commits by someone else."
            continue
        }

        Invoke-Tool 'git' @('branch', '--quiet', '-D', $branch) | Out-Null
        Write-Output "Deleted local branch $branch."
    }

    if ($current -eq 'main') {
        Invoke-Tool 'git' @('pull', '--ff-only', '--quiet') -AllowFailure | Out-Null
        $behind = @(Invoke-Tool 'git' @('rev-list', '--count', 'main..origin/main'))[0]
        if ($behind -ne '0') {
            Write-Output "Local main is still $behind commits behind; local changes or commits are in the way."
        }
    }
}

Invoke-Tool 'gh' @('auth', 'status') | Out-Null
$numbers = @(Get-Json @('pr', 'list', '--author', 'app/dependabot', '--state', 'open', '--limit', '50', '--json', 'number') |
        ForEach-Object { $_ } |
        ForEach-Object { $_.number } |
        Sort-Object)
Write-Output "Open Dependabot pull requests: $($numbers.Count)"

foreach ($number in $numbers) {
    $pullRequest = Get-PullRequest $number
    $verdict = Get-Verdict $pullRequest
    $state = $verdict.State
    if ($Merge -and $state -eq 'GREEN') {
        $state = 'NOT MERGED, GitHub refused'
        if (Merge-PullRequest $pullRequest) {
            $state = 'MERGED'
        }
    }

    Write-Output "#$number ${state}: $($pullRequest.title)"
    Write-Output "  $($verdict.Text)"
    if ($verdict.State -eq 'FAILED') {
        Write-FailureLog $verdict.Checks
    }
}

if ($Merge) {
    Remove-FinishedBranches
}
