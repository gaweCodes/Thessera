[CmdletBinding()]
param(
    [string] $Version,
    [string] $Date = (Get-Date -Format 'yyyy-MM-dd')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$versionPattern = '^(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?$'
$stableTagPattern = '^v\d+\.\d+\.\d+$'

function Invoke-Git {
    param([string[]] $Arguments)

    $output = & git @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed."
    }

    return @($output | Where-Object { $_ })
}

function Read-TextFile {
    param([string] $Path)

    $bytes = [IO.File]::ReadAllBytes($Path)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = [Text.UTF8Encoding]::new($false).GetString($bytes).TrimStart([char] 0xFEFF)
    $newLine = "`n"
    if ($text.Contains("`r`n")) {
        $newLine = "`r`n"
    }

    return [pscustomobject]@{
        Path     = $Path
        HasBom   = $hasBom
        NewLine  = $newLine
        EndsOpen = $text.Length -gt 0 -and -not $text.EndsWith("`n")
        Lines    = @($text.Replace("`r`n", "`n").TrimEnd("`n") -split "`n")
    }
}

function Write-TextFile {
    param($File, [string[]] $Lines)

    $text = ''
    if ($Lines.Count -gt 0) {
        $text = $Lines -join $File.NewLine
        if (-not $File.EndsOpen) {
            $text += $File.NewLine
        }
    }

    [IO.File]::WriteAllText($File.Path, $text, [Text.UTF8Encoding]::new($File.HasBom))
}

function Get-PendingSurface {
    param([string] $Root)

    foreach ($path in Invoke-Git @('ls-files', '--', 'src/*/PublicAPI.Unshipped.txt')) {
        $unshipped = Read-TextFile (Join-Path $Root $path)
        $entries = @($unshipped.Lines | Where-Object { $_.Trim() -and $_ -ne '#nullable enable' })
        if ($entries.Count -eq 0) {
            continue
        }

        [pscustomobject]@{
            Package   = Split-Path (Split-Path $path -Parent) -Leaf
            Unshipped = $unshipped
            Shipped   = Read-TextFile (Join-Path $Root ($path -replace 'Unshipped', 'Shipped'))
            Added     = @($entries | Where-Object { -not $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) })
            Removed   = @($entries |
                    Where-Object { $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) } |
                    ForEach-Object { $_.Substring('*REMOVED*'.Length) })
        }
    }
}

function Get-PendingRules {
    param([string] $Root)

    foreach ($path in Invoke-Git @('ls-files', '--', 'src/*/AnalyzerReleases.Unshipped.md')) {
        $unshipped = Read-TextFile (Join-Path $Root $path)
        if (-not ($unshipped.Lines -match '\S')) {
            continue
        }

        $section = ''
        $breaking = @()
        foreach ($line in $unshipped.Lines) {
            if ($line.StartsWith('### ', [StringComparison]::Ordinal)) {
                $section = $line.Substring(4).Trim()
            }
            elseif ($line -match '^[A-Z]+\d+\s*\|') {
                $cells = @($line -split '\|' | ForEach-Object { $_.Trim() })
                $isNewError = $section -eq 'New Rules' -and $cells[2] -eq 'Error'
                $isRaised = $section -eq 'Changed Rules' -and $cells[2] -eq 'Error' -and $cells[4] -ne 'Error'
                if ($isNewError -or $isRaised) {
                    $breaking += $cells[0]
                }
            }
        }

        [pscustomobject]@{
            Unshipped = $unshipped
            Shipped   = Read-TextFile (Join-Path $Root ($path -replace 'Unshipped', 'Shipped'))
            Breaking  = $breaking
        }
    }
}

function Get-SmallestStableVersion {
    param([string] $Previous, $Surface, $Rules)

    if (-not $Previous) {
        return '1.0.0'
    }

    $parts = @($Previous.TrimStart('v') -split '\.' | ForEach-Object { [int] $_ })
    $isBreaking = @($Surface | ForEach-Object { $_.Removed }).Count -gt 0 -or @($Rules | ForEach-Object { $_.Breaking }).Count -gt 0
    if ($isBreaking) {
        return "$($parts[0] + 1).0.0"
    }

    if (@($Surface | ForEach-Object { $_.Added }).Count -gt 0) {
        return "$($parts[0]).$($parts[1] + 1).0"
    }

    return "$($parts[0]).$($parts[1]).$($parts[2] + 1)"
}

function Publish-Surface {
    param($Surface)

    foreach ($package in $Surface) {
        $unmatched = @($package.Removed | Where-Object { $package.Shipped.Lines -cnotcontains $_ })
        if ($unmatched.Count -gt 0) {
            throw "$($package.Package) removes entries that were never shipped: $($unmatched -join '; ')"
        }
    }

    foreach ($package in $Surface) {
        $kept = @($package.Shipped.Lines | Where-Object { $package.Removed -cnotcontains $_ })
        Write-TextFile $package.Shipped ($kept + $package.Added)
        Write-TextFile $package.Unshipped @('#nullable enable')
    }
}

function Publish-Rules {
    param($Rules, [string] $Version)

    foreach ($analyzer in $Rules) {
        $lines = @($analyzer.Shipped.Lines)
        if ($lines -match '\S') {
            $lines += ''
        }
        else {
            $lines = @()
        }

        Write-TextFile $analyzer.Shipped ($lines + @("## Release $Version", '') + $analyzer.Unshipped.Lines)
        Write-TextFile $analyzer.Unshipped @()
    }
}

function Update-Changelog {
    param([string] $Root, [string] $Version, [string] $Date, [string] $ComparedWith)

    $changelog = Read-TextFile (Join-Path $Root 'CHANGELOG.md')
    $heading = [Array]::IndexOf($changelog.Lines, '## [Unreleased]')
    $link = -1
    for ($i = 0; $i -lt $changelog.Lines.Count; $i++) {
        if ($changelog.Lines[$i] -match '^\[Unreleased\]: (?<repository>\S+)/compare/\S+\.\.\.main$') {
            $link = $i
            $repository = $Matches['repository']
        }
    }

    if ($heading -lt 0 -or $link -lt 0) {
        throw 'CHANGELOG.md has no [Unreleased] heading or no [Unreleased] link.'
    }

    $target = "$repository/commits/v$Version"
    if ($ComparedWith) {
        $target = "$repository/compare/$ComparedWith...v$Version"
    }

    $lines = @($changelog.Lines[0..$heading]) +
        @('', "## [$Version] - $Date") +
        @($changelog.Lines[($heading + 1)..($link - 1)]) +
        @("[Unreleased]: $repository/compare/v$Version...main", "[$Version]: $target")
    if ($link + 1 -lt $changelog.Lines.Count) {
        $lines += $changelog.Lines[($link + 1)..($changelog.Lines.Count - 1)]
    }

    Write-TextFile $changelog $lines
}

$root = @(Invoke-Git @('rev-parse', '--show-toplevel'))[0]
Push-Location $root
try {
    $tags = @(Invoke-Git @('tag', '--list', 'v*', '--merged', 'HEAD', '--sort=-creatordate'))
    $previousStable = $tags |
        Where-Object { $_ -match $stableTagPattern } |
        Sort-Object { [version] $_.TrimStart('v') } -Descending |
        Select-Object -First 1
    $surface = @(Get-PendingSurface $root)
    $rules = @(Get-PendingRules $root)
    $smallest = Get-SmallestStableVersion $previousStable $surface $rules

    if ($previousStable) {
        Write-Output "Previous stable release: $previousStable"
    }
    else {
        Write-Output 'There is no previous stable release among the local tags.'
    }

    foreach ($package in $surface) {
        Write-Output "Pending in $($package.Package): $($package.Added.Count) added, $($package.Removed.Count) removed"
    }

    foreach ($analyzer in $rules) {
        Write-Output "Pending analyzer rules, breaking: $($analyzer.Breaking -join ', ')"
    }

    Write-Output "Smallest stable version allowed: $smallest"
    if (-not $Version) {
        return
    }

    if ($Version -notmatch $versionPattern) {
        throw "'$Version' is not a version such as 2.1.0 or 2.1.0-rc.1, without a leading v."
    }

    $isStable = -not $Matches.ContainsKey(4)
    $core = [version] "$($Matches[1]).$($Matches[2]).$($Matches[3])"
    if ($core -lt [version] $smallest) {
        throw "$Version is too small for the pending changes; $smallest is the smallest allowed."
    }

    if (@(Invoke-Git @('tag', '--list', "v$Version")).Count -gt 0) {
        throw "The tag v$Version exists already."
    }

    $branch = @(Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD'))[0]
    if ($branch -ne 'main') {
        throw "A release is prepared on main, not on $branch."
    }

    if (@(Invoke-Git @('status', '--porcelain', '--', 'src', 'CHANGELOG.md')).Count -gt 0) {
        throw 'src or CHANGELOG.md has uncommitted changes. Commit or discard them first.'
    }

    $comparedWith = $tags | Select-Object -First 1
    if ($isStable) {
        $comparedWith = $previousStable
        Publish-Surface $surface
        Publish-Rules $rules $Version
    }

    Update-Changelog $root $Version $Date $comparedWith
    Write-Output "Prepared $Version."
    Invoke-Git @('diff', '--stat')
}
finally {
    Pop-Location
}
