<#
.SYNOPSIS
  Builds the distributable ZIP package for GitHub Releases and direct download.

.DESCRIPTION
  Copies the files a user needs (the plugin for DSH, Codex and Antigravity,
  its docs, the setup GUI and the DSH installer) into a Script/ folder inside the ZIP root,
  places an Installer.bat launcher and りーどみー.txt (from release/00_README_JA.txt with the
  version filled in) at the ZIP root, and zips them as
  dist/release/dsh-vrc-unity-supporter-<version>.zip.

  Refuses to build when the shipped files have uncommitted changes, so the ZIP matches a
  commit. Pass -AllowDirty to build a preview from the working tree.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-release.ps1
#>
[CmdletBinding()]
param(
    [string]$OutDir,
    [switch]$AllowDirty
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'dist\release' }

# What a user needs. Tests, CI, maintainer notes and local drafts stay out.
$include = @(
    '.codex-plugin', '.antigravity-plugin', '.agents', 'codex', 'rules',
    'skills', 'tools', 'templates', 'installer', 'docs', 'locale',
    'README.md', 'LICENSE', 'THIRD-PARTY.md', 'package.json',
    'cordis.patch.yml', 'icon.svg', 'install.cmd', 'setup.cmd'
)
$exclude = @('tools/publish.ps1', 'tools/build-release.ps1', 'tools/verify-package.ps1')
$excludePrefixes = @('docs/superpowers/')

function Invoke-Git {
    param([string[]]$Arguments)
    $oldEncoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false
        $output = & git -c core.quotepath=false -C $root @Arguments
    } finally { [Console]::OutputEncoding = $oldEncoding }
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed ($LASTEXITCODE)" }
    return $output
}

# 1. The package must pass its own checks.
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'verify-package.ps1')
if ($LASTEXITCODE -ne 0) { throw 'verify-package failed; fix it before building the release ZIP' }

# 2. The shipped files match a commit, unless this is a preview.
$dirty = @(Invoke-Git (@('status', '--porcelain', '--') + $include + @('release/00_README_JA.txt'))) |
    Where-Object {
        $line = $_.Trim()
        -not (@($excludePrefixes | Where-Object { $line -like "*$_*" }).Count -gt 0)
    }
if ($dirty.Count -gt 0 -and -not $AllowDirty) {
    $dirty | ForEach-Object { Write-Host "  $_" }
    throw 'uncommitted changes in shipped files; commit them or pass -AllowDirty for a preview'
}

$pkg = Get-Content (Join-Path $root 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$version = $pkg.version
$name = $pkg.name

# 3. Stage the files: tracked ones plus new, not-ignored ones (so a -AllowDirty preview
#    includes files that are not committed yet).
$files = @(Invoke-Git (@('ls-files', '-co', '--exclude-standard', '--') + $include)) |
    Where-Object {
        $f = $_
        ($exclude -notcontains $f) -and -not (@($excludePrefixes | Where-Object { $f.StartsWith($_) }).Count -gt 0)
    } | Sort-Object -Unique
$stage = Join-Path $env:TEMP ("dsh-release-" + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($stage)
# Entry names are kept here rather than cut from FullName: %TEMP% can be an 8.3 short path
# (C:\Users\RUNNER~1\...) while Get-ChildItem reports the long one, which shifts the cut.
$entries = New-Object System.Collections.Generic.List[object]
try {
    foreach ($rel in $files) {
        $source = Join-Path $root $rel
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { continue }  # deleted in the working tree
        $entries.Add(@($source, ('Script/' + $rel.Replace('\', '/'))))
    }

    # 4. Top-level Installer.bat (ASCII-only, CRLF) launching Script\installer\setup-gui.ps1.
    $launcher = @(
        '@echo off'
        'rem Launch the VRChat Avatar (Unity) graphical setup wizard.'
        'start "" powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File "%~dp0Script\installer\setup-gui.ps1" %*'
    ) -join "`r`n"
    $batPath = Join-Path $stage 'Installer.bat'
    [IO.File]::WriteAllText($batPath, ($launcher + "`r`n"), [System.Text.Encoding]::ASCII)
    $entries.Add(@($batPath, 'Installer.bat'))

    # 5. The README for ZIP package users: version filled in, CRLF and a BOM so Notepad shows it right.
    $readme = Get-Content (Join-Path $root 'release\00_README_JA.txt') -Raw -Encoding UTF8
    $readme = ($readme -replace '\{\{VERSION\}\}', $version) -replace "\r?\n", "`r`n"
    $readmePath = Join-Path $stage 'りーどみー.txt'
    [IO.File]::WriteAllText($readmePath, $readme, (New-Object Text.UTF8Encoding $true))
    $entries.Add(@($readmePath, 'りーどみー.txt'))

    # 6. Zip with UTF-8 entry names and forward slashes (Windows and other unzip tools both read them).
    $null = New-Item -ItemType Directory -Force -Path $OutDir
    $zipPath = Join-Path $OutDir "$name-$version.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create, [System.Text.Encoding]::UTF8)
    try {
        foreach ($item in $entries) {
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $item[0], $item[1], [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $zip.Dispose() }
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}

# .NET instead of Get-FileHash: on the CI runner, powershell.exe started from pwsh cannot load that cmdlet.
$sha = [System.Security.Cryptography.SHA256]::Create()
$stream = [System.IO.File]::OpenRead($zipPath)
try {
    $hash = ([System.BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant()
} finally {
    $stream.Dispose()
    $sha.Dispose()
}
$size = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1KB)
if ($dirty.Count -gt 0) { Write-Host 'build-release: PREVIEW built from uncommitted changes' -ForegroundColor Yellow }
Write-Host "build-release: $zipPath ($size KB, $($entries.Count) files)" -ForegroundColor Green
Write-Host "sha256: $hash"
