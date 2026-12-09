<#
.SYNOPSIS
  UI-independent core logic for the VRChat Avatar (Unity) Setup GUI.
#>

Set-StrictMode -Version Latest

$script:SetupPackageName = 'dsh-vrc-unity-supporter'
$script:SetupGitHubSlug = 'mistraparutenaste/vrc-avatar-ai-supporter'
$script:SetupGitHubUrl = 'https://github.com/mistraparutenaste/vrc-avatar-ai-supporter'

function Test-SetupPath {
    param(
        [string]$LiteralPath,
        [ValidateSet('Any', 'Leaf', 'Container')]
        [string]$PathType = 'Any'
    )
    if (-not $LiteralPath) { return $false }
    try {
        return (Test-Path -LiteralPath $LiteralPath -PathType $PathType -ErrorAction SilentlyContinue)
    } catch {
        return $false
    }
}

function Resolve-SetupCliPath {
    # Returns a path Process.Start can run (.exe / .cmd), or $null.
    # Plain Get-Command picks npm's .ps1 shim first, which Process.Start cannot launch.
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name
    )
    $cmd = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    return $null
}

function Get-SetupPackageInfo {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot
    )
    $resolvedRoot = (Resolve-Path -LiteralPath $PackageRoot).Path
    $pkgPath = Join-Path $resolvedRoot 'package.json'
    if (-not (Test-Path -LiteralPath $pkgPath -PathType Leaf)) {
        throw "package.json not found at $pkgPath"
    }
    $pkg = Get-Content -LiteralPath $pkgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    return [pscustomobject]@{
        Name        = [string]$pkg.name
        Version     = [string]$pkg.version
        PackageRoot = $resolvedRoot
    }
}

function Resolve-SetupDefaultLanguage {
    try {
        $uiName = [System.Globalization.CultureInfo]::CurrentUICulture.Name
        if ($uiName -and $uiName.ToLowerInvariant().StartsWith('ja')) {
            return 'ja'
        }
    } catch { }
    return 'en'
}

function Get-SetupLocale {
    param(
        [Parameter(Mandatory = $true)]
        [string]$LocalePath,
        [string]$Language = 'ja'
    )
    if (-not (Test-Path -LiteralPath $LocalePath -PathType Leaf)) {
        throw "Locale file not found: $LocalePath"
    }
    $all = Get-Content -LiteralPath $LocalePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $norm = if ($Language) { $Language.ToLowerInvariant() } else { 'en' }
    if ($all.PSObject.Properties.Name -contains $norm) {
        return $all.$norm
    }
    return $all.en
}

function Update-SessionPathFromRegistry {
    $parts = [System.Collections.Generic.List[string]]::new()
    $seen = @{}
    foreach ($scope in @('Machine', 'User')) {
        try {
            $raw = [Environment]::GetEnvironmentVariable('Path', $scope)
            if (-not $raw) { continue }
            foreach ($entry in ($raw -split ';')) {
                $trimmed = $entry.Trim()
                if (-not $trimmed) { continue }
                $key = $trimmed.ToLowerInvariant()
                if (-not $seen.ContainsKey($key)) {
                    $seen[$key] = $true
                    $parts.Add($trimmed)
                }
            }
        } catch { }
    }
    if ($parts.Count -gt 0) {
        $env:PATH = ($parts -join ';')
    }
    return $env:PATH
}

function Invoke-SetupProcess {
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,
        [string[]]$Arguments = @(),
        [scriptblock]$LogCallback
    )
    $stamp = [guid]::NewGuid().ToString('N')
    $tmpDir = Join-Path $env:TEMP "dsh-setup-proc-$stamp"
    $null = New-Item -ItemType Directory -Force -Path $tmpDir
    $outFile = Join-Path $tmpDir 'stdout.txt'
    $errFile = Join-Path $tmpDir 'stderr.txt'
    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $FilePath
        $escapedArgs = @()
        foreach ($arg in $Arguments) {
            if ($arg -match '[\s"]') {
                $escapedArgs += ('"' + ($arg -replace '"', '\"') + '"')
            } else {
                $escapedArgs += $arg
            }
        }
        $psi.Arguments = ($escapedArgs -join ' ')
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
        $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

        if ($LogCallback) {
            & $LogCallback ("> $FilePath $($psi.Arguments)")
        }

        $proc = New-Object System.Diagnostics.Process
        $proc.StartInfo = $psi
        $null = $proc.Start()

        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        $proc.WaitForExit()
        $stdout = $stdoutTask.Result
        $stderr = $stderrTask.Result

        $combined = (($stdout + "`n" + $stderr).Trim())
        if ($LogCallback -and $combined) {
            foreach ($line in ($combined -split "\r?\n")) {
                if ($line.Trim()) { & $LogCallback $line }
            }
        }
        return [pscustomobject]@{
            ExitCode = [int]$proc.ExitCode
            Output   = $combined
        }
    } catch {
        $msg = $_.Exception.Message
        if ($LogCallback) { & $LogCallback ("ERROR: $msg") }
        return [pscustomobject]@{
            ExitCode = -1
            Output   = $msg
        }
    } finally {
        if (Test-Path -LiteralPath $tmpDir) {
            Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Get-SetupPythonInfo {
    $candidates = @()
    $pyCmd = Get-Command python -ErrorAction SilentlyContinue
    if ($pyCmd) { $candidates += [pscustomobject]@{ Exe = $pyCmd.Source; Args = @('--version') } }
    $pyLauncher = Get-Command py -ErrorAction SilentlyContinue
    if ($pyLauncher) { $candidates += [pscustomobject]@{ Exe = $pyLauncher.Source; Args = @('-3', '--version') } }

    foreach ($cand in $candidates) {
        if ($cand.Exe -like '*\WindowsApps\python.exe') { continue }
        $res = Invoke-SetupProcess -FilePath $cand.Exe -Arguments $cand.Args
        if ($res.ExitCode -eq 0 -and $res.Output -match 'Python\s+(\d+)\.(\d+)\.(\d+)') {
            $maj = [int]$Matches[1]
            $min = [int]$Matches[2]
            $ver = "$maj.$min.$($Matches[3])"
            $ok = ($maj -gt 3) -or ($maj -eq 3 -and $min -ge 10)
            return [pscustomobject]@{
                Found   = $true
                Ok      = $ok
                Version = $ver
                Path    = $cand.Exe
            }
        }
    }
    return [pscustomobject]@{ Found = $false; Ok = $false; Version = ''; Path = '' }
}

function Get-SetupEnvironmentStatus {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot
    )
    $resolvedRoot = (Resolve-Path -LiteralPath $PackageRoot).Path
    $unityEnvPath = Join-Path $resolvedRoot 'tools\unity-environment.ps1'
    if (Test-Path -LiteralPath $unityEnvPath -PathType Leaf) {
        . $unityEnvPath
    }

    $wingetCmd = Get-Command winget -ErrorAction SilentlyContinue
    $wingetAvailable = [bool]$wingetCmd

    $tools = [System.Collections.Generic.List[object]]::new()

    # 1. Git
    $gitCmd = Get-Command git -ErrorAction SilentlyContinue
    $gitExe = if ($gitCmd) { $gitCmd.Source } else { $null }
    if (-not $gitExe) {
        $defaultGit = Join-Path $env:ProgramFiles 'Git\cmd\git.exe'
        if (Test-SetupPath -LiteralPath $defaultGit -PathType Leaf) { $gitExe = $defaultGit }
    }
    if ($gitExe) {
        $gitVerOut = (Invoke-SetupProcess -FilePath $gitExe -Arguments @('--version')).Output
        $gitVer = if ($gitVerOut -match 'git version\s+(\S+)') { $Matches[1] } else { $gitVerOut }
        $tools.Add([pscustomobject]@{
            Id = 'git'; Category = 'required'; Status = 'PASS'; Version = $gitVer; Detail = $gitExe
            WingetId = 'Git.Git'; CanWinget = $false; DocsUrl = 'https://git-scm.com/install/win'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'git'; Category = 'required'; Status = 'FAIL'; Version = ''; Detail = 'Not found'
            WingetId = 'Git.Git'; CanWinget = $wingetAvailable; DocsUrl = 'https://git-scm.com/install/win'
        })
    }

    # 2. Python 3.10+
    $pyInfo = Get-SetupPythonInfo
    if ($pyInfo.Found -and $pyInfo.Ok) {
        $tools.Add([pscustomobject]@{
            Id = 'python'; Category = 'required'; Status = 'PASS'; Version = $pyInfo.Version; Detail = $pyInfo.Path
            WingetId = 'Python.Python.3.12'; CanWinget = $false; DocsUrl = 'https://www.python.org/downloads/windows/'
        })
    } elseif ($pyInfo.Found) {
        $tools.Add([pscustomobject]@{
            Id = 'python'; Category = 'required'; Status = 'FAIL'; Version = $pyInfo.Version; Detail = "Requires 3.10+ (found $($pyInfo.Version))"
            WingetId = 'Python.Python.3.12'; CanWinget = $wingetAvailable; DocsUrl = 'https://www.python.org/downloads/windows/'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'python'; Category = 'required'; Status = 'FAIL'; Version = ''; Detail = 'Not found'
            WingetId = 'Python.Python.3.12'; CanWinget = $wingetAvailable; DocsUrl = 'https://www.python.org/downloads/windows/'
        })
    }

    # 3. Unity Hub
    $hubPath = Join-Path $env:ProgramFiles 'Unity Hub\Unity Hub.exe'
    if (Test-SetupPath -LiteralPath $hubPath -PathType Leaf) {
        $tools.Add([pscustomobject]@{
            Id = 'unity_hub'; Category = 'required'; Status = 'PASS'; Version = 'Installed'; Detail = $hubPath
            WingetId = 'Unity.UnityHub'; CanWinget = $false; DocsUrl = 'https://creators.vrchat.com/sdk/upgrade/current-unity-version/'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'unity_hub'; Category = 'required'; Status = 'FAIL'; Version = ''; Detail = 'Not found'
            WingetId = 'Unity.UnityHub'; CanWinget = $wingetAvailable; DocsUrl = 'https://creators.vrchat.com/sdk/upgrade/current-unity-version/'
        })
    }

    # 4. Unity for VRChat (2022.3.22f1)
    $vrcUnity = if (Get-Command Get-DshVrchatUnityVersion -ErrorAction SilentlyContinue) { Get-DshVrchatUnityVersion } else { '2022.3.22f1' }
    $unityExe = $null
    if (Get-Command Find-DshUnityEditor -ErrorAction SilentlyContinue) {
        try { $unityExe = Find-DshUnityEditor $vrcUnity } catch { $unityExe = $null }
    }
    if ($unityExe) {
        $tools.Add([pscustomobject]@{
            Id = 'unity_editor'; Category = 'required'; Status = 'PASS'; Version = $vrcUnity; Detail = $unityExe
            WingetId = ''; CanWinget = $false; DocsUrl = 'https://creators.vrchat.com/sdk/upgrade/current-unity-version/'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'unity_editor'; Category = 'required'; Status = 'FAIL'; Version = ''; Detail = "$vrcUnity not found"
            WingetId = ''; CanWinget = $false; DocsUrl = 'https://creators.vrchat.com/sdk/upgrade/current-unity-version/'
        })
    }

    # 5. VCC or ALCOM
    $vccPath = Join-Path $env:LOCALAPPDATA 'VRChatCreatorCompanion'
    $alcomPath = Join-Path $env:LOCALAPPDATA 'Programs\ALCOM'
    $clients = @()
    if (Test-SetupPath -LiteralPath $alcomPath) { $clients += 'ALCOM' }
    if (Test-SetupPath -LiteralPath $vccPath) { $clients += 'VCC' }
    if ($clients.Count -gt 0) {
        $tools.Add([pscustomobject]@{
            Id = 'vpm_client'; Category = 'required'; Status = 'PASS'; Version = ($clients -join ' + '); Detail = ($clients -join ' + ')
            WingetId = ''; CanWinget = $false; DocsUrl = 'https://vrc-get.anatawa12.com/alcom/'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'vpm_client'; Category = 'required'; Status = 'FAIL'; Version = ''; Detail = 'VCC / ALCOM not found'
            WingetId = ''; CanWinget = $false; DocsUrl = 'https://vrc-get.anatawa12.com/alcom/'
        })
    }

    # 6. Blender (optional)
    $blender = $env:DSH_BLENDER
    if (-not $blender) {
        $bCmd = Get-Command blender -ErrorAction SilentlyContinue
        if ($bCmd) { $blender = $bCmd.Source }
    }
    if (-not $blender) {
        $blenderDir = Join-Path $env:ProgramFiles 'Blender Foundation'
        if (Test-SetupPath -LiteralPath $blenderDir -PathType Container) {
            $found = Get-ChildItem -LiteralPath $blenderDir -Filter blender.exe -Recurse -Depth 1 -ErrorAction SilentlyContinue |
                Sort-Object FullName -Descending | Select-Object -First 1
            if ($found) { $blender = $found.FullName }
        }
    }
    if ($blender -and (Test-SetupPath -LiteralPath $blender -PathType Leaf)) {
        $tools.Add([pscustomobject]@{
            Id = 'blender'; Category = 'optional'; Status = 'PASS'; Version = 'Installed'; Detail = $blender
            WingetId = 'BlenderFoundation.Blender'; CanWinget = $false; DocsUrl = 'https://www.blender.org/download/'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'blender'; Category = 'optional'; Status = 'WARN'; Version = ''; Detail = 'Optional'
            WingetId = 'BlenderFoundation.Blender'; CanWinget = $wingetAvailable; DocsUrl = 'https://www.blender.org/download/'
        })
    }

    # 7. PhotoCraft CLI (optional)
    $photocraft = @($env:PHOTOCRAFT_CLI,
        (Join-Path $env:LOCALAPPDATA 'Programs\ArtCraft\PhotoCraft\photocraft-cli.exe'),
        (Join-Path $env:ProgramFiles 'ArtCraft\PhotoCraft\photocraft-cli.exe')) |
        Where-Object { $_ -and (Test-SetupPath -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (-not $photocraft) {
        $pcCmd = Get-Command photocraft-cli -ErrorAction SilentlyContinue
        if ($pcCmd) { $photocraft = $pcCmd.Source }
    }
    if ($photocraft) {
        $tools.Add([pscustomobject]@{
            Id = 'photocraft'; Category = 'optional'; Status = 'PASS'; Version = 'Installed'; Detail = $photocraft
            WingetId = ''; CanWinget = $false; DocsUrl = 'https://getartcraft.com/apps/photocraft'
        })
    } else {
        $tools.Add([pscustomobject]@{
            Id = 'photocraft'; Category = 'optional'; Status = 'WARN'; Version = ''; Detail = 'Optional'
            WingetId = ''; CanWinget = $false; DocsUrl = 'https://getartcraft.com/apps/photocraft'
        })
    }

    return [pscustomobject]@{
        WingetAvailable = $wingetAvailable
        Tools           = $tools.ToArray()
    }
}

function Install-SetupToolWithWinget {
    param(
        [Parameter(Mandatory = $true)]
        [string]$WingetId,
        [scriptblock]$LogCallback
    )
    $wingetCmd = Get-Command winget -ErrorAction SilentlyContinue
    if (-not $wingetCmd) {
        return [pscustomobject]@{ Success = $false; ExitCode = -1; Output = 'winget not found' }
    }
    $args = @(
        'install', '--id', $WingetId, '-e',
        '--accept-package-agreements', '--accept-source-agreements'
    )
    $res = Invoke-SetupProcess -FilePath $wingetCmd.Source -Arguments $args -LogCallback $LogCallback
    $null = Update-SessionPathFromRegistry
    return [pscustomobject]@{
        Success  = ($res.ExitCode -eq 0)
        ExitCode = $res.ExitCode
        Output   = $res.Output
    }
}

function Find-SetupDshInstallDir {
    foreach ($key in @(
            'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
            'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
            'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*')) {
        foreach ($item in Get-ItemProperty $key -ErrorAction SilentlyContinue) {
            if ($item.PSObject.Properties.Name -contains 'DisplayName' -and
                $item.PSObject.Properties.Name -contains 'InstallLocation' -and
                $item.DisplayName -like '*DeepSeek Harness*' -and $item.InstallLocation) {
                if (Test-SetupPath -LiteralPath (Join-Path $item.InstallLocation 'resources\runtime\cli\bin\dsh.cmd') -PathType Leaf) {
                    return $item.InstallLocation
                }
            }
        }
    }
    foreach ($candidate in @(
            (Join-Path $env:LOCALAPPDATA 'Programs\DeepSeek Harness'),
            (Join-Path $env:ProgramFiles 'DeepSeek Harness'))) {
        if ($candidate -and (Test-SetupPath -LiteralPath (Join-Path $candidate 'resources\runtime\cli\bin\dsh.cmd') -PathType Leaf)) {
            return $candidate
        }
    }
    return $null
}

function Test-SetupPathsOverlap {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PathA,
        [Parameter(Mandatory = $true)]
        [string]$PathB
    )
    $a = [System.IO.Path]::GetFullPath($PathA).TrimEnd('\', '/').ToLowerInvariant()
    $b = [System.IO.Path]::GetFullPath($PathB).TrimEnd('\', '/').ToLowerInvariant()
    if ($a -eq $b) { return $true }
    if ($a.StartsWith($b + '\') -or $b.StartsWith($a + '\')) { return $true }
    return $false
}

function Copy-SetupPackageDirectory {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot,
        [Parameter(Mandatory = $true)]
        [string]$TargetDir,
        [string]$Label = 'plugin',
        [scriptblock]$LogCallback
    )
    $src = [System.IO.Path]::GetFullPath($PackageRoot)
    $dst = [System.IO.Path]::GetFullPath($TargetDir)
    if (Test-SetupPathsOverlap -PathA $src -PathB $dst) {
        return [pscustomobject]@{
            Success = $false
            Message = 'Source and destination folders overlap; refusing to overwrite self.'
            Output  = "src=$src dst=$dst"
        }
    }

    $parent = Split-Path -Parent $dst
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
        $null = New-Item -ItemType Directory -Force -Path $parent
    }

    $stamp = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $stage = Join-Path $parent (".dsh-stage-$stamp")
    $backup = Join-Path $parent (".dsh-backup-$stamp")
    $excludeDirs = @('.git', 'dist', 'tests', 'node_modules', '__pycache__')

    try {
        if ($LogCallback) { & $LogCallback "Staging $Label to $stage..." }
        $null = New-Item -ItemType Directory -Force -Path $stage

        $srcPrefix = $src.TrimEnd('\') + '\'
        foreach ($item in Get-ChildItem -LiteralPath $src -Recurse -Force -ErrorAction Stop) {
            $rel = $item.FullName.Substring($srcPrefix.Length)
            $segments = $rel -split '[\\/]'
            $skip = $false
            foreach ($seg in $segments) {
                if ($excludeDirs -contains $seg) { $skip = $true; break }
            }
            if (-not $skip -and $segments.Count -ge 2 -and $segments[0] -eq 'docs' -and $segments[1] -eq 'superpowers') {
                $skip = $true
            }
            if (-not $skip -and $item.Name -like '*.pyc') {
                $skip = $true
            }
            if ($skip) { continue }

            $destPath = Join-Path $stage $rel
            if ($item.PSIsContainer) {
                if (-not (Test-Path -LiteralPath $destPath -PathType Container)) {
                    $null = New-Item -ItemType Directory -Force -Path $destPath
                }
            } else {
                $destParent = Split-Path -Parent $destPath
                if (-not (Test-Path -LiteralPath $destParent -PathType Container)) {
                    $null = New-Item -ItemType Directory -Force -Path $destParent
                }
                Copy-Item -LiteralPath $item.FullName -Destination $destPath -Force
            }
        }

        if (Test-Path -LiteralPath $dst) {
            Move-Item -LiteralPath $dst -Destination $backup -Force
        }
        Move-Item -LiteralPath $stage -Destination $dst -Force
        if (Test-Path -LiteralPath $backup) {
            Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
        }

        if ($LogCallback) { & $LogCallback "Installed $Label to $dst" }
        return [pscustomobject]@{
            Success = $true
            Message = "Installed to $dst"
            Output  = $dst
        }
    } catch {
        $errMsg = $_.Exception.Message
        if ((Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $dst)) {
            Move-Item -LiteralPath $backup -Destination $dst -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $stage) {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        }
        if ($LogCallback) { & $LogCallback "ERROR: $errMsg" }
        return [pscustomobject]@{
            Success = $false
            Message = $errMsg
            Output  = $errMsg
        }
    }
}

function Copy-SetupAntigravityPlugin {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot,
        [Parameter(Mandatory = $true)]
        [string]$TargetDir,
        [scriptblock]$LogCallback
    )
    return (Copy-SetupPackageDirectory -PackageRoot $PackageRoot -TargetDir $TargetDir -Label 'Antigravity plugin' -LogCallback $LogCallback)
}

function ConvertTo-SetupSemVer {
    param([string]$Version)
    if (-not $Version) { return $null }
    if ($Version -match '^\s*v?(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?\s*$') {
        $maj = [int]$Matches[1]
        $min = if ($Matches[2]) { [int]$Matches[2] } else { 0 }
        $pat = if ($Matches[3]) { [int]$Matches[3] } else { 0 }
        $pre = if ($Matches[4]) { [string]$Matches[4] } else { '' }
        return [pscustomobject]@{
            Major      = $maj
            Minor      = $min
            Patch      = $pat
            Prerelease = $pre
        }
    }
    return $null
}

function Compare-SetupVersion {
    param(
        [string]$VersionA,
        [string]$VersionB
    )
    $a = ConvertTo-SetupSemVer -Version $VersionA
    $b = ConvertTo-SetupSemVer -Version $VersionB
    if (-not $a -or -not $b) { return $null }

    foreach ($part in @('Major', 'Minor', 'Patch')) {
        if ($a.$part -lt $b.$part) { return -1 }
        if ($a.$part -gt $b.$part) { return 1 }
    }

    if (-not $a.Prerelease -and -not $b.Prerelease) { return 0 }
    if ($a.Prerelease -and -not $b.Prerelease) { return -1 }
    if (-not $a.Prerelease -and $b.Prerelease) { return 1 }

    $idsA = $a.Prerelease -split '\.'
    $idsB = $b.Prerelease -split '\.'
    $max = [Math]::Max($idsA.Count, $idsB.Count)
    for ($i = 0; $i -lt $max; $i++) {
        if ($i -ge $idsA.Count) { return -1 }
        if ($i -ge $idsB.Count) { return 1 }
        $segA = $idsA[$i]
        $segB = $idsB[$i]
        if ($segA -eq $segB) { continue }
        $numA = 0
        $numB = 0
        $isNumA = [int]::TryParse($segA, [ref]$numA)
        $isNumB = [int]::TryParse($segB, [ref]$numB)
        if ($isNumA -and $isNumB) {
            return $(if ($numA -lt $numB) { -1 } else { 1 })
        }
        if ($isNumA -and -not $isNumB) { return -1 }
        if (-not $isNumA -and $isNumB) { return 1 }
        $cmp = [string]::CompareOrdinal($segA, $segB)
        if ($cmp -ne 0) { return $(if ($cmp -lt 0) { -1 } else { 1 }) }
    }
    return 0
}

function Get-SetupClaudePluginInfo {
    param([string]$ClaudePluginsFile)
    $installed = $false
    $version = ''
    if (-not (Test-SetupPath -LiteralPath $ClaudePluginsFile -PathType Leaf)) {
        return [pscustomobject]@{ Installed = $false; Version = '' }
    }
    try {
        $raw = Get-Content -LiteralPath $ClaudePluginsFile -Raw -Encoding UTF8
        if ($raw -notmatch [regex]::Escape($script:SetupPackageName)) {
            return [pscustomobject]@{ Installed = $false; Version = '' }
        }
        $installed = $true
        $json = $raw | ConvertFrom-Json
        $candidates = [System.Collections.Generic.List[string]]::new()
        $entries = [System.Collections.Generic.List[object]]::new()

        if ($json -and ($json.PSObject.Properties.Name -contains 'plugins') -and $json.plugins) {
            foreach ($prop in $json.plugins.PSObject.Properties) {
                if ($prop.Name -like "*$($script:SetupPackageName)*") {
                    foreach ($item in @($prop.Value)) {
                        if ($item) { $entries.Add($item) }
                    }
                }
            }
        } elseif ($json) {
            foreach ($prop in $json.PSObject.Properties) {
                if ($prop.Name -like "*$($script:SetupPackageName)*") {
                    foreach ($item in @($prop.Value)) {
                        if ($item) { $entries.Add($item) }
                    }
                }
            }
        }

        foreach ($entry in $entries) {
            $ver = ''
            if ($entry.PSObject.Properties.Name -contains 'version' -and $entry.version) {
                $ver = [string]$entry.version
            }
            if (-not $ver -and ($entry.PSObject.Properties.Name -contains 'installPath') -and $entry.installPath) {
                foreach ($rel in @('.claude-plugin\plugin.json', 'package.json')) {
                    $mf = Join-Path ([string]$entry.installPath) $rel
                    if (Test-SetupPath -LiteralPath $mf -PathType Leaf) {
                        try {
                            $m = Get-Content -LiteralPath $mf -Raw -Encoding UTF8 | ConvertFrom-Json
                            if ($m.version) { $ver = [string]$m.version; break }
                        } catch { }
                    }
                }
            }
            if ($ver) { $candidates.Add($ver) }
        }

        foreach ($cand in $candidates) {
            if (-not $version) {
                $version = $cand
            } else {
                $cmp = Compare-SetupVersion -VersionA $cand -VersionB $version
                if ($null -ne $cmp -and $cmp -gt 0) { $version = $cand }
            }
        }
    } catch { }
    return [pscustomobject]@{ Installed = $installed; Version = $version }
}

function Get-SetupCodexPluginInfo {
    param([string]$CodexDir)
    $installed = $false
    $version = ''
    if (-not (Test-SetupPath -LiteralPath $CodexDir -PathType Container)) {
        return [pscustomobject]@{ Installed = $false; Version = '' }
    }
    try {
        $matches = @(Get-ChildItem -LiteralPath $CodexDir -Filter "*$($script:SetupPackageName)*" -Recurse -Depth 4 -ErrorAction SilentlyContinue)
        if ($matches.Count -gt 0) {
            $installed = $true
            foreach ($m in $matches) {
                $baseDir = if ($m.PSIsContainer) { $m.FullName } else { $m.DirectoryName }
                foreach ($rel in @('.codex-plugin\plugin.json', 'package.json')) {
                    $mf = Join-Path $baseDir $rel
                    if (Test-SetupPath -LiteralPath $mf -PathType Leaf) {
                        try {
                            $meta = Get-Content -LiteralPath $mf -Raw -Encoding UTF8 | ConvertFrom-Json
                            if ($meta.version) {
                                $cand = [string]$meta.version
                                if (-not $version) {
                                    $version = $cand
                                } else {
                                    $cmp = Compare-SetupVersion -VersionA $cand -VersionB $version
                                    if ($null -ne $cmp -and $cmp -gt 0) { $version = $cand }
                                }
                                break
                            }
                        } catch { }
                    }
                }
            }
        }
    } catch { }
    return [pscustomobject]@{ Installed = $installed; Version = $version }
}

function Get-SetupAgentStatus {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot,
        [string]$AntigravityTargetDir,
        [string]$DshProfileDir,
        [string]$ClaudePluginsFile,
        [string]$CodexDir
    )
    if (-not $AntigravityTargetDir) {
        $AntigravityTargetDir = Join-Path $env:USERPROFILE '.gemini\config\plugins\dsh-vrc-unity-supporter'
    }
    if (-not $DshProfileDir) {
        $DshProfileDir = Join-Path $env:USERPROFILE '.dsh\profiles\desktop'
    }
    if (-not $ClaudePluginsFile) {
        $ClaudePluginsFile = Join-Path $env:USERPROFILE '.claude\plugins\installed_plugins.json'
    }
    if (-not $CodexDir) {
        $CodexDir = Join-Path $env:USERPROFILE '.codex'
    }

    $pkgInfo = Get-SetupPackageInfo -PackageRoot $PackageRoot
    $targetVersion = $pkgInfo.Version

    $testNeedsUpdate = {
        param([bool]$Installed, [string]$InstalledVer, [string]$TargetVer)
        if (-not $Installed -or -not $InstalledVer -or -not $TargetVer) { return $false }
        $cmp = Compare-SetupVersion -VersionA $InstalledVer -VersionB $TargetVer
        return ($null -ne $cmp -and $cmp -lt 0)
    }

    $agents = [System.Collections.Generic.List[object]]::new()

    # 1. Claude Code
    $claudeCmd = Resolve-SetupCliPath -Name 'claude'
    $claudeInfo = Get-SetupClaudePluginInfo -ClaudePluginsFile $ClaudePluginsFile
    $claudeInstalled = [bool]$claudeInfo.Installed
    $claudeVersion = [string]$claudeInfo.Version
    $agents.Add([pscustomobject]@{
        Id               = 'claude'
        DisplayName      = 'Claude Code'
        AppDetected      = [bool]$claudeCmd
        PluginInstalled  = $claudeInstalled
        InstalledVersion = $claudeVersion
        TargetVersion    = $targetVersion
        NeedsUpdate      = (& $testNeedsUpdate $claudeInstalled $claudeVersion $targetVersion)
        CanInstall       = [bool]$claudeCmd
        CanUninstall     = [bool]$claudeCmd -and $claudeInstalled
        Detail           = if ($claudeCmd) { $claudeCmd } else { 'claude CLI not found' }
        DocsUrl          = 'https://code.claude.com/docs/en/setup'
    })

    # 2. Codex
    $codexCmd = Resolve-SetupCliPath -Name 'codex'
    $codexInfo = Get-SetupCodexPluginInfo -CodexDir $CodexDir
    $codexInstalled = [bool]$codexInfo.Installed
    $codexVersion = [string]$codexInfo.Version
    $agents.Add([pscustomobject]@{
        Id               = 'codex'
        DisplayName      = 'Codex'
        AppDetected      = [bool]$codexCmd
        PluginInstalled  = $codexInstalled
        InstalledVersion = $codexVersion
        TargetVersion    = $targetVersion
        NeedsUpdate      = (& $testNeedsUpdate $codexInstalled $codexVersion $targetVersion)
        CanInstall       = [bool]$codexCmd
        CanUninstall     = [bool]$codexCmd -and $codexInstalled
        Detail           = if ($codexCmd) { $codexCmd } else { 'codex CLI not found' }
        DocsUrl          = 'https://developers.openai.com/codex/'
    })

    # 3. Antigravity
    # ~/.gemini alone is not enough: Gemini CLI creates it too.
    $agyDetected = (Test-SetupPath -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity\Antigravity.exe') -PathType Leaf) -or
        (Test-SetupPath -LiteralPath (Join-Path $env:USERPROFILE '.gemini\antigravity') -PathType Container) -or
        [bool](Get-Command antigravity, agy -ErrorAction SilentlyContinue)
    $agyManifest = Join-Path $AntigravityTargetDir '.antigravity-plugin\plugin.json'
    $agyInstalled = $false
    $agyVersion = ''
    if (Test-SetupPath -LiteralPath $agyManifest -PathType Leaf) {
        $agyInstalled = $true
        try {
            $meta = Get-Content -LiteralPath $agyManifest -Raw -Encoding UTF8 | ConvertFrom-Json
            $agyVersion = [string]$meta.version
        } catch { }
    }
    $agents.Add([pscustomobject]@{
        Id               = 'antigravity'
        DisplayName      = 'Antigravity'
        AppDetected      = [bool]$agyDetected
        PluginInstalled  = $agyInstalled
        InstalledVersion = $agyVersion
        TargetVersion    = $targetVersion
        NeedsUpdate      = (& $testNeedsUpdate $agyInstalled $agyVersion $targetVersion)
        CanInstall       = [bool]$agyDetected -or $agyInstalled
        CanUninstall     = $agyInstalled
        Detail           = $AntigravityTargetDir
        DocsUrl          = 'https://antigravity.google/'
    })

    # 4. DeepSeek Harness (DSH)
    $dshDir = Find-SetupDshInstallDir
    $dshInstalled = $false
    $dshVersion = ''
    $dshManifest = Join-Path $DshProfileDir 'package.json'
    if (Test-SetupPath -LiteralPath $dshManifest -PathType Leaf) {
        try {
            $json = Get-Content -LiteralPath $dshManifest -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($json.dependencies -and ($json.dependencies.PSObject.Properties.Name -contains $script:SetupPackageName)) {
                $dshInstalled = $true
                $modPkg = Join-Path $DshProfileDir "node_modules\$($script:SetupPackageName)\package.json"
                if (Test-SetupPath -LiteralPath $modPkg -PathType Leaf) {
                    $dshVersion = [string](Get-Content -LiteralPath $modPkg -Raw -Encoding UTF8 | ConvertFrom-Json).version
                }
            }
        } catch { }
    }
    $agents.Add([pscustomobject]@{
        Id               = 'dsh'
        DisplayName      = 'DeepSeek Harness'
        AppDetected      = [bool]$dshDir
        PluginInstalled  = $dshInstalled
        InstalledVersion = $dshVersion
        TargetVersion    = $targetVersion
        NeedsUpdate      = (& $testNeedsUpdate $dshInstalled $dshVersion $targetVersion)
        CanInstall       = [bool]$dshDir
        CanUninstall     = [bool]$dshDir -and $dshInstalled
        Detail           = if ($dshDir) { $dshDir } else { 'DeepSeek Harness not found' }
        DocsUrl          = 'https://www.deepseek.com/en/harness/'
    })

    return $agents.ToArray()
}

function Get-SetupUpgradeSummary {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot,
        [string]$AntigravityTargetDir,
        [string]$DshProfileDir,
        [string]$ClaudePluginsFile,
        [string]$CodexDir
    )
    $pkgInfo = Get-SetupPackageInfo -PackageRoot $PackageRoot
    $callParams = @{ PackageRoot = $PackageRoot }
    if ($AntigravityTargetDir) { $callParams['AntigravityTargetDir'] = $AntigravityTargetDir }
    if ($DshProfileDir) { $callParams['DshProfileDir'] = $DshProfileDir }
    if ($ClaudePluginsFile) { $callParams['ClaudePluginsFile'] = $ClaudePluginsFile }
    if ($CodexDir) { $callParams['CodexDir'] = $CodexDir }

    $agents = @(Get-SetupAgentStatus @callParams)
    $outdated = @($agents | Where-Object { $_.NeedsUpdate })
    $installed = @($agents | Where-Object { $_.PluginInstalled })

    return [pscustomobject]@{
        CurrentVersion  = $pkgInfo.Version
        HasOutdated     = ($outdated.Count -gt 0)
        HasAnyInstalled = ($installed.Count -gt 0)
        OutdatedAgents  = $outdated
        InstalledAgents = $installed
        Agents          = $agents
    }
}

function Get-SetupUpgradePrompt {
    param(
        [string]$Language = 'ja',
        [string]$TargetVersion = '',
        [object[]]$OutdatedAgents = @()
    )
    $isJa = ($Language -and $Language.ToLowerInvariant().StartsWith('ja'))
    $verLabel = if ($TargetVersion) { "v$TargetVersion" } else { 'latest' }
    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($ag in @($OutdatedAgents)) {
        if (-not $ag) { continue }
        $name = if ($ag.PSObject.Properties.Name -contains 'DisplayName' -and $ag.DisplayName) { [string]$ag.DisplayName } else { [string]$ag.Id }
        $oldVer = if ($ag.PSObject.Properties.Name -contains 'InstalledVersion' -and $ag.InstalledVersion) { "v$($ag.InstalledVersion)" } else { 'old' }
        $lines.Add("- $name ($oldVer -> $verLabel)")
    }
    $targetBlock = if ($lines.Count -gt 0) { ($lines -join "`n") } else { "- dsh-vrc-unity-supporter (-> $verLabel)" }

    if ($isJa) {
        return (@"
VRChat のアバター改変プラグイン「dsh-vrc-unity-supporter」を最新バージョン（$verLabel）にアップデートしてください。

【更新対象】
$targetBlock

【お願いしたいこと】
1. 今使っている AI アプリ（DeepSeek Harness / Claude Code / Codex / Antigravity）に合わせて、プラグインを $verLabel へ更新してください。
2. 更新後、導入されたバージョンが $verLabel になっていることを確認してください。
3. 完了したら、新しいセッション（会話）を開始すれば反映される旨を案内してください。

※この作業中、Unity プロジェクトのファイルは一切変更しないでください。
GitHub: $($script:SetupGitHubUrl)
"@).Trim()
    } else {
        return (@"
Please update the "dsh-vrc-unity-supporter" VRChat avatar plugin to version $verLabel.

Targets detected:
$targetBlock

Steps:
1. Update the plugin to $verLabel for the AI app I am currently using (DeepSeek Harness, Claude Code, Codex, or Antigravity).
2. Verify that the installed plugin version is now $verLabel.
3. Let me know once it is ready so I can start a new session.

Do not modify any Unity project files during this update.
GitHub: $($script:SetupGitHubUrl)
"@).Trim()
    }
}

function Install-SetupPluginForAgent {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('claude', 'codex', 'antigravity', 'dsh')]
        [string]$AgentId,
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot,
        [ValidateSet('github', 'local')]
        [string]$SourceMode = 'github',
        [string]$AntigravityTargetDir,
        [string]$ClaudeExe,
        [string]$ClaudePluginsFile,
        [string]$DshLocalPackageDir,
        [string]$DshInstallDir,
        [string]$DshProfileDir,
        [switch]$ForceDsh,
        [scriptblock]$LogCallback
    )
    $resolvedRoot = (Resolve-Path -LiteralPath $PackageRoot).Path
    $pkgInfo = Get-SetupPackageInfo -PackageRoot $resolvedRoot
    $targetVersion = $pkgInfo.Version
    $sourceArg = if ($SourceMode -eq 'local') { $resolvedRoot } else { $script:SetupGitHubSlug }

    switch ($AgentId) {
        'antigravity' {
            if (-not $AntigravityTargetDir) {
                $AntigravityTargetDir = Join-Path $env:USERPROFILE '.gemini\config\plugins\dsh-vrc-unity-supporter'
            }
            $copyRes = Copy-SetupAntigravityPlugin -PackageRoot $resolvedRoot -TargetDir $AntigravityTargetDir -LogCallback $LogCallback
            return [pscustomobject]@{
                Success     = $copyRes.Success
                Message     = $copyRes.Message
                NextStepKey = 'antigravity'
                Output      = $copyRes.Output
            }
        }
        'claude' {
            $claudeBin = $ClaudeExe
            if (-not $claudeBin) {
                $claudeBin = Resolve-SetupCliPath -Name 'claude'
            }
            if (-not $claudeBin) {
                return [pscustomobject]@{ Success = $false; Message = 'claude CLI not found'; NextStepKey = 'claude'; Output = '' }
            }
            if (-not $ClaudePluginsFile) {
                $ClaudePluginsFile = Join-Path $env:USERPROFILE '.claude\plugins\installed_plugins.json'
            }
            $beforeClaude = Get-SetupClaudePluginInfo -ClaudePluginsFile $ClaudePluginsFile
            $pluginSpec = "$($script:SetupPackageName)@$($script:SetupPackageName)"

            if ($beforeClaude.Installed) {
                $r1 = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'marketplace', 'update', $script:SetupPackageName) -LogCallback $LogCallback
                if ($r1.ExitCode -ne 0) {
                    $rAdd = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'marketplace', 'add', $sourceArg) -LogCallback $LogCallback
                    if ($rAdd.ExitCode -ne 0) {
                        return [pscustomobject]@{ Success = $false; Message = $r1.Output; NextStepKey = 'claude'; Output = $r1.Output }
                    }
                }
                $r2 = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'update', $pluginSpec) -LogCallback $LogCallback
                if ($r2.ExitCode -ne 0) {
                    $r2 = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'install', $pluginSpec) -LogCallback $LogCallback
                }
            } else {
                $r1 = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'marketplace', 'add', $sourceArg) -LogCallback $LogCallback
                if ($r1.ExitCode -ne 0) {
                    $rUpd = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'marketplace', 'update', $script:SetupPackageName) -LogCallback $LogCallback
                    if ($rUpd.ExitCode -ne 0) {
                        return [pscustomobject]@{ Success = $false; Message = $r1.Output; NextStepKey = 'claude'; Output = $r1.Output }
                    }
                }
                $r2 = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'install', $pluginSpec) -LogCallback $LogCallback
                if ($r2.ExitCode -ne 0 -or $r2.Output -match 'already installed|plugin update') {
                    $r2 = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'update', $pluginSpec) -LogCallback $LogCallback
                }
            }

            if ($r2.ExitCode -ne 0) {
                return [pscustomobject]@{
                    Success     = $false
                    Message     = $r2.Output
                    NextStepKey = 'claude'
                    Output      = $r2.Output
                }
            }

            $afterClaude = Get-SetupClaudePluginInfo -ClaudePluginsFile $ClaudePluginsFile
            if ($afterClaude.Installed -and $afterClaude.Version -and $targetVersion) {
                $cmp = Compare-SetupVersion -VersionA $afterClaude.Version -VersionB $targetVersion
                if ($null -ne $cmp -and $cmp -lt 0) {
                    $staleMsg = "Claude Code plugin remained at v$($afterClaude.Version) (expected v$targetVersion). Run: claude plugin update $pluginSpec"
                    return [pscustomobject]@{
                        Success     = $false
                        Message     = $staleMsg
                        NextStepKey = 'claude'
                        Output      = $r2.Output
                    }
                }
            }

            return [pscustomobject]@{
                Success     = $true
                Message     = if ($beforeClaude.Installed) { "Claude Code plugin updated to v$targetVersion." } else { 'Claude Code plugin installed.' }
                NextStepKey = 'claude'
                Output      = $r2.Output
            }
        }
        'codex' {
            $codexBin = Resolve-SetupCliPath -Name 'codex'
            if (-not $codexBin) {
                return [pscustomobject]@{ Success = $false; Message = 'codex CLI not found'; NextStepKey = 'codex'; Output = '' }
            }
            $r1 = Invoke-SetupProcess -FilePath $codexBin -Arguments @('plugin', 'marketplace', 'add', $sourceArg) -LogCallback $LogCallback
            if ($r1.ExitCode -ne 0) {
                $r1 = Invoke-SetupProcess -FilePath $codexBin -Arguments @('plugin', 'marketplace', 'upgrade', $script:SetupPackageName) -LogCallback $LogCallback
            }
            return [pscustomobject]@{
                Success     = ($r1.ExitCode -eq 0)
                Message     = if ($r1.ExitCode -eq 0) { 'Codex marketplace added. Enable "VRChat Avatar (Unity)" in Codex Plugins.' } else { $r1.Output }
                NextStepKey = 'codex'
                Output      = $r1.Output
            }
        }
        'dsh' {
            if (-not $ForceDsh) {
                $running = @(Get-Process -Name 'DeepSeek Harness' -ErrorAction SilentlyContinue)
                if ($running.Count -gt 0) {
                    return [pscustomobject]@{
                        Success     = $false
                        Message     = 'DeepSeek Harness is currently running. Please close it (including the system tray) and retry.'
                        NextStepKey = 'dsh'
                        Output      = ''
                    }
                }
            }
            if (-not $DshLocalPackageDir) {
                $DshLocalPackageDir = Join-Path $env:USERPROFILE ".dsh\local-packages\$($script:SetupPackageName)"
            }
            $stageRes = Copy-SetupPackageDirectory -PackageRoot $resolvedRoot -TargetDir $DshLocalPackageDir -Label 'DSH local package' -LogCallback $LogCallback
            if (-not $stageRes.Success) {
                return [pscustomobject]@{
                    Success     = $false
                    Message     = $stageRes.Message
                    NextStepKey = 'dsh'
                    Output      = $stageRes.Output
                }
            }
            $scriptPath = Join-Path $resolvedRoot 'installer\install.ps1'
            $psArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $scriptPath, '-SourcePath', $DshLocalPackageDir)
            if ($DshInstallDir) { $psArgs += @('-InstallDir', $DshInstallDir) }
            if ($ForceDsh) { $psArgs += '-Force' }
            $res = Invoke-SetupProcess -FilePath 'powershell.exe' -Arguments $psArgs -LogCallback $LogCallback
            if ($res.ExitCode -ne 0) {
                return [pscustomobject]@{
                    Success     = $false
                    Message     = $res.Output
                    NextStepKey = 'dsh'
                    Output      = $res.Output
                }
            }
            $profileCheckDir = if ($DshProfileDir) { $DshProfileDir } else { Join-Path $env:USERPROFILE '.dsh\profiles\desktop' }
            $modPkg = Join-Path $profileCheckDir "node_modules\$($script:SetupPackageName)\package.json"
            if (Test-SetupPath -LiteralPath $modPkg -PathType Leaf) {
                try {
                    $diskVer = [string](Get-Content -LiteralPath $modPkg -Raw -Encoding UTF8 | ConvertFrom-Json).version
                    $cmp = Compare-SetupVersion -VersionA $diskVer -VersionB $targetVersion
                    if ($null -ne $cmp -and $cmp -lt 0) {
                        return [pscustomobject]@{
                            Success     = $false
                            Message     = "DeepSeek Harness plugin remained at v$diskVer (expected v$targetVersion)."
                            NextStepKey = 'dsh'
                            Output      = $res.Output
                        }
                    }
                } catch { }
            }
            return [pscustomobject]@{
                Success     = $true
                Message     = "DeepSeek Harness plugin installed (v$targetVersion)."
                NextStepKey = 'dsh'
                Output      = $res.Output
            }
        }
    }
}

function Uninstall-SetupPluginForAgent {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('claude', 'codex', 'antigravity', 'dsh')]
        [string]$AgentId,
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot,
        [string]$AntigravityTargetDir,
        [scriptblock]$LogCallback
    )
    $resolvedRoot = (Resolve-Path -LiteralPath $PackageRoot).Path
    switch ($AgentId) {
        'antigravity' {
            if (-not $AntigravityTargetDir) {
                $AntigravityTargetDir = Join-Path $env:USERPROFILE '.gemini\config\plugins\dsh-vrc-unity-supporter'
            }
            $dst = [System.IO.Path]::GetFullPath($AntigravityTargetDir)
            if (Test-SetupPathsOverlap -PathA $resolvedRoot -PathB $dst) {
                return [pscustomobject]@{ Success = $false; Message = 'Refusing to delete active source folder.'; Output = $dst }
            }
            if (Test-Path -LiteralPath $dst) {
                Remove-Item -LiteralPath $dst -Recurse -Force
                if ($LogCallback) { & $LogCallback "Removed $dst" }
            }
            return [pscustomobject]@{ Success = $true; Message = "Removed $dst"; Output = $dst }
        }
        'claude' {
            $claudeBin = Resolve-SetupCliPath -Name 'claude'
            if (-not $claudeBin) {
                return [pscustomobject]@{ Success = $false; Message = 'claude CLI not found'; Output = '' }
            }
            $pluginSpec = "$($script:SetupPackageName)@$($script:SetupPackageName)"
            $res = Invoke-SetupProcess -FilePath $claudeBin -Arguments @('plugin', 'uninstall', $pluginSpec) -LogCallback $LogCallback
            return [pscustomobject]@{
                Success = ($res.ExitCode -eq 0)
                Message = if ($res.ExitCode -eq 0) { 'Removed from Claude Code.' } else { $res.Output }
                Output  = $res.Output
            }
        }
        'codex' {
            $codexBin = Resolve-SetupCliPath -Name 'codex'
            if (-not $codexBin) {
                return [pscustomobject]@{ Success = $false; Message = 'codex CLI not found'; Output = '' }
            }
            $res = Invoke-SetupProcess -FilePath $codexBin -Arguments @('plugin', 'marketplace', 'remove', $script:SetupPackageName) -LogCallback $LogCallback
            return [pscustomobject]@{
                Success = ($res.ExitCode -eq 0)
                Message = if ($res.ExitCode -eq 0) { 'Removed Codex marketplace.' } else { $res.Output }
                Output  = $res.Output
            }
        }
        'dsh' {
            $running = @(Get-Process -Name 'DeepSeek Harness' -ErrorAction SilentlyContinue)
            if ($running.Count -gt 0) {
                return [pscustomobject]@{
                    Success = $false
                    Message = 'DeepSeek Harness is currently running. Please close it and retry.'
                    Output  = ''
                }
            }
            $scriptPath = Join-Path $resolvedRoot 'installer\uninstall.ps1'
            $res = Invoke-SetupProcess -FilePath 'powershell.exe' -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $scriptPath) -LogCallback $LogCallback
            return [pscustomobject]@{
                Success = ($res.ExitCode -eq 0)
                Message = if ($res.ExitCode -eq 0) { 'Removed from DeepSeek Harness.' } else { $res.Output }
                Output  = $res.Output
            }
        }
    }
}

function Get-SetupProjectStatus {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ProjectPath,
        [Parameter(Mandatory = $true)]
        [string]$PackageRoot
    )
    $resolvedRoot = (Resolve-Path -LiteralPath $PackageRoot).Path
    $unityEnvPath = Join-Path $resolvedRoot 'tools\unity-environment.ps1'
    if (Test-Path -LiteralPath $unityEnvPath -PathType Leaf) {
        . $unityEnvPath
    }

    $checks = [System.Collections.Generic.List[object]]::new()
    if (-not $ProjectPath -or -not (Test-Path -LiteralPath $ProjectPath -PathType Container)) {
        return [pscustomobject]@{
            ValidProject = $false
            ProjectPath  = $ProjectPath
            Checks       = @()
            PassCount    = 0
            WarnCount    = 0
            FailCount    = 1
        }
    }

    $proj = (Resolve-Path -LiteralPath $ProjectPath).Path
    $hasAssets = Test-Path -LiteralPath (Join-Path $proj 'Assets') -PathType Container
    $hasSettings = Test-Path -LiteralPath (Join-Path $proj 'ProjectSettings') -PathType Container
    if (-not $hasAssets -or -not $hasSettings) {
        return [pscustomobject]@{
            ValidProject = $false
            ProjectPath  = $proj
            Checks       = @()
            PassCount    = 0
            WarnCount    = 0
            FailCount    = 1
        }
    }

    # 1. Unity version & matching editor
    $ver = Get-DshUnityVersion $proj
    $vrcUnity = Get-DshVrchatUnityVersion
    $support = if ($ver) { Get-DshUnityVersionSupport $ver }
    if ($support -eq 'supported') {
        $checks.Add([pscustomobject]@{ Key = 'unity_version'; Status = 'PASS'; Detail = $ver })
    } elseif ($support -eq 'unity6') {
        $checks.Add([pscustomobject]@{ Key = 'unity_version'; Status = 'WARN'; Detail = "$ver (Unity 6: VRChat uploads need $vrcUnity)" })
    } elseif ($ver) {
        $checks.Add([pscustomobject]@{ Key = 'unity_version'; Status = 'WARN'; Detail = "$ver (expected $vrcUnity)" })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'unity_version'; Status = 'FAIL'; Detail = 'ProjectVersion.txt unreadable' })
    }

    if ($ver) {
        $exe = Find-DshUnityEditor $ver
        if ($exe) {
            $checks.Add([pscustomobject]@{ Key = 'unity_editor'; Status = 'PASS'; Detail = $exe })
        } else {
            $checks.Add([pscustomobject]@{ Key = 'unity_editor'; Status = 'FAIL'; Detail = "Editor $ver not found" })
        }
    }

    # 2. VPM packages
    $vpmPkgs = [ordered]@{}
    $declared = @{}
    foreach ($mf in @('manifest.json', 'vpm-manifest.json')) {
        $mp = Join-Path $proj "Packages\$mf"
        if (Test-Path -LiteralPath $mp -PathType Leaf) {
            try {
                $json = Get-Content -LiteralPath $mp -Raw -Encoding UTF8 | ConvertFrom-Json
                $props = @()
                if ($json.PSObject.Properties.Name -contains 'dependencies' -and $json.dependencies) {
                    $props += @($json.dependencies.PSObject.Properties)
                }
                if ($json.PSObject.Properties.Name -contains 'locked' -and $json.locked) {
                    $props += @($json.locked.PSObject.Properties)
                }
                foreach ($prop in $props) {
                    if (-not $prop -or $prop.Name -like 'com.unity.*') { continue }
                    $val = $prop.Value
                    $pver = if ($val -is [string]) { $val } elseif ($val -and ($val.PSObject.Properties.Name -contains 'version')) { [string]$val.version } else { '' }
                    $vpmPkgs[$prop.Name] = $pver
                    if ($pver) { $declared[$prop.Name] = $pver }
                }
            } catch { }
        }
    }
    $pkgDirs = @(Get-ChildItem -LiteralPath (Join-Path $proj 'Packages') -Directory -ErrorAction SilentlyContinue)
    $overwritten = @()
    foreach ($dir in $pkgDirs) {
        $pkgJson = Join-Path $dir.FullName 'package.json'
        if (-not (Test-Path -LiteralPath $pkgJson -PathType Leaf)) { continue }
        try {
            $meta = Get-Content -LiteralPath $pkgJson -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($meta.name -and $meta.name -notlike 'com.unity.*' -and -not $vpmPkgs.Contains($meta.name)) {
                $vpmPkgs[$meta.name] = [string]$meta.version
            }
            $want = if ($meta.name -and $declared.ContainsKey([string]$meta.name)) { $declared[[string]$meta.name] } else { $null }
            if ($want -and $want -notmatch '[\^~*<>x|]' -and [string]$meta.version -and [string]$meta.version -ne $want) {
                $overwritten += "$($meta.name): expected $want, found $($meta.version)"
            }
        } catch { }
    }

    if ($overwritten.Count -gt 0) {
        $checks.Add([pscustomobject]@{ Key = 'package_overwritten'; Status = 'FAIL'; Detail = ($overwritten -join '; ') })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'package_overwritten'; Status = 'PASS'; Detail = 'OK' })
    }

    if (Test-Path -LiteralPath (Join-Path $proj 'Assets\lilToon') -PathType Container) {
        $checks.Add([pscustomobject]@{ Key = 'liltoon_assets'; Status = 'WARN'; Detail = 'Assets/lilToon exists (may conflict with VPM lilToon)' })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'liltoon_assets'; Status = 'PASS'; Detail = 'OK' })
    }

    # 3. VRChat Avatar SDK
    $sdk = 'com.vrchat.avatars'
    $sdkManifest = Join-Path $proj "Packages\$sdk\package.json"
    $cache = Join-Path $proj 'Library\PackageCache'
    $sdkCached = $vpmPkgs.Contains($sdk) -and (Get-ChildItem -LiteralPath $cache -Filter "$sdk@*" -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'package.json') -PathType Leaf } | Select-Object -First 1)
    if ((Test-Path -LiteralPath $sdkManifest -PathType Leaf) -or $sdkCached) {
        $checks.Add([pscustomobject]@{ Key = 'vrchat_sdk'; Status = 'PASS'; Detail = "$sdk $($vpmPkgs[$sdk])" })
    } elseif ($vpmPkgs.Contains($sdk)) {
        $checks.Add([pscustomobject]@{ Key = 'vrchat_sdk'; Status = 'WARN'; Detail = "$sdk declared (resolve in VCC / ALCOM)" })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'vrchat_sdk'; Status = 'FAIL'; Detail = 'com.vrchat.avatars not found' })
    }

    # 4. VPM lock
    $foundLock = $null
    foreach ($ln in @('vpm-lock.json', 'vpm-manifest.json')) {
        if (Test-Path -LiteralPath (Join-Path $proj "Packages\$ln") -PathType Leaf) { $foundLock = $ln }
    }
    if ($foundLock) {
        $checks.Add([pscustomobject]@{ Key = 'vpm_lock'; Status = 'PASS'; Detail = $foundLock })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'vpm_lock'; Status = 'WARN'; Detail = 'vpm-lock.json not found' })
    }

    # 5. Installed avatar tools summary
    $knownTools = [ordered]@{
        'nadena.dev.modular-avatar'        = 'Modular Avatar'
        'com.vrcfury.vrcfury'              = 'VRCFury'
        'com.anatawa12.avatar-optimizer'   = 'Avatar Optimizer'
        'net.rs64.tex-trans-tool'          = 'TexTransTool'
        'dev.ramtype0.meshia.mesh-simplification' = 'Meshia'
        'com.github.kurotu.vrc-quest-tools' = 'VRCQuestTools'
    }
    $foundNames = @()
    foreach ($id in $knownTools.Keys) {
        if ($vpmPkgs.Contains($id)) { $foundNames += "$($knownTools[$id]) ($($vpmPkgs[$id]))" }
    }
    $pkgDetail = if ($foundNames.Count -gt 0) { $foundNames -join ', ' } else { 'None detected (add via VCC / ALCOM as needed)' }
    $checks.Add([pscustomobject]@{ Key = 'packages'; Status = 'INFO'; Detail = $pkgDetail })

    # 6. Git
    if (Test-Path -LiteralPath (Join-Path $proj '.git')) {
        $checks.Add([pscustomobject]@{ Key = 'git'; Status = 'PASS'; Detail = 'Git repository detected' })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'git'; Status = 'WARN'; Detail = 'Not a Git repository yet (the agent will guide backup setup before edits)' })
    }

    # 7. Unity Lock
    $lockState = Get-DshUnityLock $proj
    if ($lockState -eq 'clear') {
        $checks.Add([pscustomobject]@{ Key = 'unity_lock'; Status = 'PASS'; Detail = 'No active Unity lock detected' })
    } else {
        $checks.Add([pscustomobject]@{ Key = 'unity_lock'; Status = 'WARN'; Detail = 'Unity appears to have this project open (save & close before edits)' })
    }

    $passCount = @($checks | Where-Object { $_.Status -eq 'PASS' }).Count
    $warnCount = @($checks | Where-Object { $_.Status -eq 'WARN' }).Count
    $failCount = @($checks | Where-Object { $_.Status -eq 'FAIL' }).Count

    return [pscustomobject]@{
        ValidProject = $true
        ProjectPath  = $proj
        Checks       = $checks.ToArray()
        PassCount    = $passCount
        WarnCount    = $warnCount
        FailCount    = $failCount
    }
}

function Get-SetupStarterPrompts {
    param(
        [string]$Language = 'ja',
        [string[]]$AgentIds = @(),
        [string]$ProjectPath = ''
    )
    $isJa = ($Language -and $Language.ToLowerInvariant().StartsWith('ja'))
    $steps = [System.Collections.Generic.List[string]]::new()

    $hasDsh = $AgentIds -contains 'dsh'

    if ($isJa) {
        if ($ProjectPath) {
            $leaf = Split-Path -Leaf $ProjectPath
            $steps.Add("1. AI アプリで Unity プロジェクト（$leaf）を開く")
        } else {
            $steps.Add('1. AI アプリで Unity プロジェクトのフォルダを開く')
        }
        if ($hasDsh) {
            $steps.Add('2. 新しいセッションを開始（DSH は「VRChat Avatar」を選択）')
        } else {
            $steps.Add('2. 新しいセッション（会話）を開始する')
        }
        $steps.Add('3. 下のプロンプトをコピーして送信する')

        $prompts = @(
            [pscustomobject]@{
                Label = 'まずは構成を調べる（おすすめ・読むだけ）'
                Text  = 'このプロジェクトのアバター構成を調べて'
            },
            [pscustomobject]@{
                Label = '配置済み衣装をメニューで ON/OFF する'
                Text  = 'Outfit_Hoodie を「衣装/パーカー」からオン・オフできるようにして。初期状態はオンで'
            },
            [pscustomobject]@{
                Label = '性能ランクとパラメータ残量を調べる'
                Text  = '性能ランクと、パラメータがあと何 bit 使えるか調べて'
            }
        )

        $aiSetupPrompt = @"
VRChat のアバター改変に「dsh-vrc-unity-supporter」というプラグインを使いたいです。
Windows の PC で、導入から最初の確認までを次の順に手伝ってください。
1 つずつ進め、私の操作が必要なところでは待ってください。

1. 次が入っているかを、コマンドで調べてください。
   Git / Python 3.10 以上 / Unity Hub と Unity 2022.3.22f1 / VCC または ALCOM
   足りないものは公式のダウンロード先を示し、私が入れるのを待ってください。
2. 今使っているアプリ（DeepSeek Harness / Claude Code / Codex / Antigravity）に合わせてプラグインを入れてください。
3. 改変したい Unity プロジェクトのフォルダ（Assets と ProjectSettings があるフォルダ）を私に聞いてください。
4. 最後に、そのフォルダで新しいセッションを始め「このプロジェクトのアバター構成を調べて」と送るよう案内してください。

ここまでの間、Unity プロジェクトのファイルは変更しないでください。
GitHub: $($script:SetupGitHubUrl)
"@
    } else {
        if ($ProjectPath) {
            $leaf = Split-Path -Leaf $ProjectPath
            $steps.Add("1. Open your Unity project folder ($leaf) in your AI app")
        } else {
            $steps.Add('1. Open your Unity project folder in your AI app')
        }
        if ($hasDsh) {
            $steps.Add('2. Start a new session (select "VRChat Avatar" in DSH)')
        } else {
            $steps.Add('2. Start a new session')
        }
        $steps.Add('3. Copy and send a prompt below')

        $prompts = @(
            [pscustomobject]@{
                Label = 'Inspect avatar structure (Recommended · Read-only)'
                Text  = 'Inspect the VRChat avatar setup in this Unity project.'
            },
            [pscustomobject]@{
                Label = 'Add a menu toggle for an outfit'
                Text  = 'Let me toggle Outfit_Hoodie on and off from "Outfits/Hoodie" in the menu, starting ON.'
            },
            [pscustomobject]@{
                Label = 'Check performance rank & parameter bits'
                Text  = 'Check my avatar performance rank and how many synced parameter bits are left.'
            }
        )

        $aiSetupPrompt = @"
I want to use the "dsh-vrc-unity-supporter" plugin for VRChat avatar editing on Windows.
Please guide me step by step from environment checks to plugin setup, waiting whenever I need to act:

1. Check Git, Python 3.10+, Unity Hub & Unity 2022.3.22f1, and VCC or ALCOM. Show official download links for anything missing.
2. Install the plugin for the AI app I am currently using (DeepSeek Harness, Claude Code, Codex, or Antigravity).
3. Ask me for my Unity avatar project folder (containing Assets and ProjectSettings).
4. Tell me to start a new session in that folder and send: "Inspect the VRChat avatar setup in this Unity project."

Do not modify any files in my Unity project during setup.
GitHub: $($script:SetupGitHubUrl)
"@
    }

    return [pscustomobject]@{
        Steps         = $steps.ToArray()
        Prompts       = $prompts
        AiSetupPrompt = $aiSetupPrompt.Trim()
        GithubUrl     = $script:SetupGitHubUrl
    }
}
