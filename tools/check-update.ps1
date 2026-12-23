# Read the public stable release only. No workspace input, cache, download or install.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$result = [ordered]@{ status = 'unknown' }
try {
    $root = Split-Path -Parent $PSScriptRoot
    . (Join-Path $root 'installer\setup-core.ps1')
    $pkg = Get-SetupPackageInfo -PackageRoot $root
    if ($pkg.Name -ne $script:SetupPackageName -or
        $pkg.Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.-]+)?(?:\+[a-zA-Z0-9.-]+)?\z') {
        throw 'Invalid local package'
    }
    $result.current = $pkg.Version
    $release = Invoke-RestMethod -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0 `
        -Uri "https://api.github.com/repos/$script:SetupGitHubSlug/releases/latest" `
        -UserAgent $script:SetupPackageName -Headers @{ Accept = 'application/vnd.github+json' }
    if ($release.draft -ne $false -or $release.prerelease -ne $false -or
        $release.tag_name -cnotmatch '\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z') {
        throw 'No stable release'
    }
    $tag = $release.tag_name
    $latest = $tag.Substring(1)
    $comparison = Compare-SetupVersion $latest $pkg.Version
    if ($null -eq $comparison) { throw 'Invalid version' }
    $result.latest = $latest
    if ($comparison -gt 0) {
        $result.releaseUrl = "$script:SetupGitHubUrl/releases/tag/$tag"
        # Build URLs from the configured repository, never from release prose or external links.
        $name = "$script:SetupPackageName-$latest.zip"
        $asset = @($release.assets | Where-Object { $_.name -ceq $name -and $_.state -eq 'uploaded' })
        if ($asset.Count -eq 1 -and $asset[0].PSObject.Properties['digest'] -and
            $asset[0].digest -cmatch '\Asha256:([a-f0-9]{64})\z') {
            $result.zipUrl = "$script:SetupGitHubUrl/releases/download/$tag/$name"
            $result.sha256 = $Matches[1]
        }
        $result.status = 'available'
    } else {
        $result.status = 'up-to-date'
    }
} catch {
    # An offline or rate-limited check must not interrupt the avatar task.
    $result.status = 'unknown'
}
$result | ConvertTo-Json -Compress
