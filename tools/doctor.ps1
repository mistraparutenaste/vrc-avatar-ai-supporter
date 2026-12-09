<#
.SYNOPSIS
  Checks the prerequisites this preset assumes. Reports PASS / WARN / FAIL and never changes anything.

.EXAMPLE
  ./doctor.ps1 -Project "C:\Users\me\ALCOM\Projects\myAvatar"
#>
[CmdletBinding()]
param(
    [string]$Project
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
. (Join-Path $PSScriptRoot 'unity-environment.ps1')
$results = [System.Collections.Generic.List[object]]::new()

function Add-Check {
    param([string]$Name, [string]$Status, [string]$Detail)
    $results.Add([pscustomobject]@{ Name = $Name; Status = $Status; Detail = $Detail })
}

$pkgRoot = Split-Path -Parent $PSScriptRoot
Add-Check 'package' 'PASS' $pkgRoot

# --- DSH presence -----------------------------------------------------------
if ($env:DSH_PROFILE) {
    Add-Check 'dsh profile' 'PASS' "$env:DSH_PROFILE  ($env:DSH_PROFILE_DIR)"
} else {
    # Claude Code and Codex never set DSH_PROFILE, so its absence is not a problem by itself.
    Add-Check 'dsh profile' 'INFO' 'DSH の外で実行しています（Claude Code・Codex・Antigravity では問題ありません）'
}

# --- Unity Hub / editors ----------------------------------------------------
$hub = Join-Path $env:ProgramFiles 'Unity Hub\Unity Hub.exe'
if (Test-Path $hub) {
    Add-Check 'unity hub' 'PASS' $hub
} else {
    Add-Check 'unity hub' 'FAIL' 'Unity Hub が見つかりません'
}

$editors = @()
$editorBases = @()
$editorBases += (Join-Path $env:ProgramFiles 'Unity\Hub\Editor')
$editorBases += 'D:\Unity\Hub\Editor'
$editorBases += 'E:\Unity\Hub\Editor'
foreach ($base in $editorBases) {
    if ($base -and (Test-Path -LiteralPath $base -ErrorAction SilentlyContinue)) {
        $editors += Get-ChildItem $base -Directory -ErrorAction SilentlyContinue
    }
}
if ($env:UNITY_EDITOR_PATH -and (Test-Path -LiteralPath $env:UNITY_EDITOR_PATH -PathType Leaf)) {
    Add-Check 'unity editors' 'PASS' $env:UNITY_EDITOR_PATH
} elseif ($editors.Count -gt 0) {
    Add-Check 'unity editors' 'PASS' (($editors | ForEach-Object { $_.Name }) -join ', ')
} else {
    Add-Check 'unity editors' 'FAIL' 'Unity Editor が見つかりません'
}

# Unity verifies the active licence when the Editor starts.
Add-Check 'unity licence' 'WARN' '事前確認では未判定です。Unity 起動時の結果を確認してください'

# --- VCC / ALCOM ------------------------------------------------------------
$vcc = Join-Path $env:LOCALAPPDATA 'VRChatCreatorCompanion'
$alcom = Join-Path $env:LOCALAPPDATA 'Programs\ALCOM'
$hasVcc = Test-Path $vcc
$hasAlcom = Test-Path $alcom
if ($hasVcc -or $hasAlcom) {
    $clients = @()
    if ($hasVcc) { $clients += 'VCC' }
    if ($hasAlcom) { $clients += 'ALCOM' }
    Add-Check 'vpm client' 'PASS' ($clients -join ' + ')
} else {
    Add-Check 'vpm client' 'FAIL' 'VCC も ALCOM も見つかりません'
}

# --- vrc-get (optional) -----------------------------------------------------
$vrcGet = Get-Command vrc-get -ErrorAction SilentlyContinue
if ($vrcGet) {
    $ver = (& vrc-get --version 2>$null | Select-Object -First 1)
    Add-Check 'vrc-get' 'PASS' "$($vrcGet.Source)  $ver"
} else {
    Add-Check 'vrc-get' 'WARN' '未導入（任意）。パッケージ操作は GUI 手順になります'
}

# --- Blender (optional, for making and fitting models) ------------------------
$blender = $env:DSH_BLENDER
if (-not $blender) {
    $command = Get-Command blender -ErrorAction SilentlyContinue
    if ($command) { $blender = $command.Source }
}
if (-not $blender) {
    $blender = @(Get-ChildItem (Join-Path $env:ProgramFiles 'Blender Foundation') -Filter blender.exe -Recurse -Depth 1 -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName)
}
if ($blender -and (Test-Path $blender)) {
    Add-Check 'blender' 'PASS' $blender
} else {
    Add-Check 'blender' 'WARN' '未導入（任意）。小物の作成と衣装の合わせ込みに使います: https://www.blender.org/download/ （別の場所なら DSH_BLENDER を設定）'
}

# --- PhotoCraft CLI (optional, for color variants) --------------------------
$photocraft = @($env:PHOTOCRAFT_CLI,
    (Join-Path $env:LOCALAPPDATA 'Programs\ArtCraft\PhotoCraft\photocraft-cli.exe'),
    (Join-Path $env:ProgramFiles 'ArtCraft\PhotoCraft\photocraft-cli.exe')) |
    Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
if (-not $photocraft) {
    $command = Get-Command photocraft-cli -ErrorAction SilentlyContinue
    if ($command) { $photocraft = $command.Source }
}
if ($photocraft) {
    $ver = (& $photocraft --version 2>$null | Select-Object -First 1)
    Add-Check 'photocraft cli' 'PASS' "$photocraft  $ver"
} else {
    Add-Check 'photocraft cli' 'WARN' '未導入（任意）。PSD からの色替えに使います: https://getartcraft.com/apps/photocraft'
}

# --- project checks ---------------------------------------------------------
if ($Project) {
    if (-not (Test-Path -LiteralPath $Project -PathType Container)) {
        Add-Check 'project' 'FAIL' "パスが存在しません: $Project"
    } else {
        $proj = (Resolve-Path -LiteralPath $Project).Path
        Add-Check 'project' 'PASS' $proj

        $ver = Get-DshUnityVersion $proj
        if ($ver) {
            Add-Check 'project unity' 'PASS' $ver
            $vrcVer = Get-DshVrchatUnityVersion
            switch (Get-DshUnityVersionSupport $ver) {
                'unity6' { Add-Check 'project unity' 'WARN' "Unity 6 のプロジェクトです。改変はできますが、VRChat がアップロードを受け付けるのは現在 $vrcVer です" }
                'other'  { Add-Check 'project unity' 'WARN' "VRChat の現在の対応版は $vrcVer です（検出: $ver）" }
            }
            $exe = Find-DshUnityEditor $ver
            if ($exe) {
                Add-Check 'editor for project' 'PASS' $exe
            } else {
                Add-Check 'editor for project' 'FAIL' "$ver の Editor が見つかりません（Unity Hub で追加してください）"
            }
        } else {
            Add-Check 'project unity' 'FAIL' 'ProjectVersion.txt から Unity のバージョンを読めません'
        }

        # VPM packages can live in manifest.json (VCC/ALCOM), vpm-manifest.json (legacy
        # vrc-get) or as packages embedded under Packages/<id>/package.json.
        $vpmPkgs = [ordered]@{}
        $declared = @{}
        foreach ($mf in @('manifest.json', 'vpm-manifest.json')) {
            $mp = Join-Path $proj "Packages\$mf"
            if (Test-Path -LiteralPath $mp) {
                try {
                    $json = Get-Content -LiteralPath $mp -Raw -Encoding UTF8 | ConvertFrom-Json
                    foreach ($prop in @($json.dependencies.PSObject.Properties) + @($json.locked.PSObject.Properties)) {
                        if (-not $prop) { continue }
                        if ($prop.Name -like 'com.unity.*') { continue }
                        $val = $prop.Value
                        $ver = if ($val -is [string]) { $val } elseif ($val.version) { [string]$val.version } else { '' }
                        $vpmPkgs[$prop.Name] = $ver
                        if ($ver) { $declared[$prop.Name] = $ver }
                    }
                } catch { }
            }
        }
        foreach ($dir in @(Get-ChildItem -LiteralPath (Join-Path $proj 'Packages') -Directory -ErrorAction SilentlyContinue)) {
            $pkgJson = Join-Path $dir.FullName 'package.json'
            if (Test-Path -LiteralPath $pkgJson) {
                try {
                    $meta = Get-Content -LiteralPath $pkgJson -Raw -Encoding UTF8 | ConvertFrom-Json
                    if ($meta.name -and $meta.name -notlike 'com.unity.*' -and -not $vpmPkgs.Contains($meta.name)) {
                        $vpmPkgs[$meta.name] = [string]$meta.version
                    }
                } catch { }
            }
        }
        # A BOOTH package that bundles an old copy of a shared package (lilToon is the usual one) can overwrite the
        # files in Packages/<id> when it is imported. The folder then mixes two versions and Unity stops compiling,
        # so every Unity step fails. The folder's own package.json shows the version that was copied in.
        $overwritten = @()
        foreach ($dir in @(Get-ChildItem -LiteralPath (Join-Path $proj 'Packages') -Directory -ErrorAction SilentlyContinue)) {
            $pkgJson = Join-Path $dir.FullName 'package.json'
            if (-not (Test-Path -LiteralPath $pkgJson)) { continue }
            try { $meta = Get-Content -LiteralPath $pkgJson -Raw -Encoding UTF8 | ConvertFrom-Json } catch { continue }
            $want = if ($meta.name) { $declared[[string]$meta.name] } else { $null }
            if ($want -and $want -notmatch '[\^~*<>x|]' -and [string]$meta.version -and [string]$meta.version -ne $want) {
                $overwritten += "$($meta.name) は $want のはずが、フォルダの中身は $($meta.version)"
            }
        }
        if ($overwritten) {
            Add-Check 'package overwritten' 'FAIL' (($overwritten -join '、') + '。インポートしたパッケージに古い版が同梱されていて、上書きされた可能性があります。VCC / ALCOM でそのパッケージを入れ直してください（Git で記録していれば、そのフォルダを戻せます）')
        }
        if (Test-Path -LiteralPath (Join-Path $proj 'Assets\lilToon') -PathType Container) {
            Add-Check 'lilToon in Assets' 'WARN' 'Assets/lilToon があります。古い lilToon の unitypackage が入っている可能性があります。Packages の lilToon とコードが重なるとコンパイルが止まります（説明書だけなら問題ありません）'
        }
        $vpmList = @($vpmPkgs.Keys | ForEach-Object { "$_@$($vpmPkgs[$_])" })
        if ($vpmList.Count -gt 0) {
            Add-Check 'project packages' 'INFO' (($vpmList | Select-Object -First 6) -join ', ')
        }
        # The Editor helpers call these packages by type name at run time, so report their versions
        # on their own lines (the list above is cut at six) for bug reports and update checks.
        $tools = [ordered]@{
            'nadena.dev.modular-avatar'        = @('Modular Avatar', '小物の取り付け・体型の追従')
            'com.vrcfury.vrcfury'              = @('VRCFury', '衣装トグル・色違い・小物のメニュー')
            'com.anatawa12.avatar-optimizer'   = @('Avatar Optimizer', '服の下の体の削除')
        }
        foreach ($id in $tools.Keys) {
            $label, $use = $tools[$id]
            if ($vpmPkgs.Contains($id)) {
                Add-Check $label 'INFO' "$id $($vpmPkgs[$id])"
            } else {
                Add-Check $label 'INFO' "未導入（$($use)に使います。VCC / ALCOM で追加できます）"
            }
        }
        $sdk = 'com.vrchat.avatars'
        $sdkManifest = Join-Path $proj "Packages\$sdk\package.json"
        $cache = Join-Path $proj 'Library\PackageCache'
        $sdkCached = $vpmPkgs.Contains($sdk) -and (Get-ChildItem -LiteralPath $cache -Filter "$sdk@*" -Directory -ErrorAction SilentlyContinue |
            Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'package.json') -PathType Leaf } | Select-Object -First 1)
        if ((Test-Path -LiteralPath $sdkManifest -PathType Leaf) -or $sdkCached) {
            Add-Check 'VRChat Avatar SDK' 'PASS' "$sdk $($vpmPkgs[$sdk])"
        } elseif ($vpmPkgs.Contains($sdk)) {
            Add-Check 'VRChat Avatar SDK' 'WARN' 'Avatar SDK は宣言されています。VCC / ALCOM でパッケージの解決を確認してください'
        } else {
            Add-Check 'VRChat Avatar SDK' 'FAIL' 'com.vrchat.avatars が見つかりません。VCC / ALCOM で確認してください'
        }

        $lockNames = @('vpm-lock.json', 'vpm-manifest.json')
        $foundLock = $null
        foreach ($ln in $lockNames) {
            if (Test-Path -LiteralPath (Join-Path $proj "Packages\$ln")) { $foundLock = $ln }
        }
        if ($foundLock) {
            Add-Check 'project vpm lock' 'PASS' $foundLock
        } else {
            Add-Check 'project vpm lock' 'WARN' 'vpm-lock.json がありません（ALCOM/VCC で一度 resolve してください）'
        }

        if (Test-Path -LiteralPath (Join-Path $proj '.git')) {
            Add-Check 'project git' 'PASS' 'git 管理されています'
        } else {
            Add-Check 'project git' 'WARN' 'git 管理外です。改変前に git init を提案してください（自動では行いません）'
        }

        $missing = @('DshApply.cs', 'DshInspect.cs', 'DshOutfitToggle.cs') | Where-Object {
            -not (Test-Path -LiteralPath (Join-Path $proj "Assets\DSH\Editor\$_") -PathType Leaf)
        }
        if (-not $missing) {
            Add-Check 'project dsh editor scripts' 'PASS' 'Assets/DSH/Editor 配置済み'
        } else {
            Add-Check 'project dsh editor scripts' 'INFO' '初回の衣装トグル適用時に必要なヘルパーを配置します'
        }

        if ((Get-DshUnityLock $proj) -ne 'clear') {
            Add-Check 'project lock' 'WARN' 'Unity でこのプロジェクトが開いている場合は、適用前に閉じてください'
        } else {
            Add-Check 'project lock' 'PASS' '起動中の Unity によるロックは検出されませんでした'
        }
    }
}

$results | Format-Table -AutoSize -Wrap | Out-String | Write-Host
$fails = @($results | Where-Object { $_.Status -eq 'FAIL' })
$warns = @($results | Where-Object { $_.Status -eq 'WARN' })
Write-Host ("{0} PASS / {1} WARN / {2} FAIL" -f @($results | Where-Object { $_.Status -eq 'PASS' }).Count, $warns.Count, $fails.Count)
exit ([int]($fails.Count -gt 0))
