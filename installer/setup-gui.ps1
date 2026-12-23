<#
.SYNOPSIS
  Sky-and-hills onboarding GUI wizard for VRChat Avatar (Unity) (dsh-vrc-unity-supporter).
#>
[CmdletBinding()]
param(
    [ValidateSet('', 'ja', 'en')]
    [string]$Language = '',
    [switch]$TestExitAfterLoad,
    [string]$RenderScreenshotsTo = '',
    [switch]$ForceUpgradePreview
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$packageRoot = Split-Path -Parent $scriptDir
$corePath = Join-Path $scriptDir 'setup-core.ps1'
$xamlPath = Join-Path $scriptDir 'setup-ui.xaml'
$localePath = Join-Path $scriptDir 'setup-locale.json'
$logPath = Join-Path $env:TEMP ("dsh-vrc-setup-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + ".log")

function Write-SetupLogFile {
    param([string]$Line)
    try {
        $ts = Get-Date -Format 'HH:mm:ss'
        Add-Content -LiteralPath $logPath -Value "[$ts] $Line" -Encoding UTF8
    } catch { }
}

try {
    Add-Type -AssemblyName PresentationFramework
    Add-Type -AssemblyName PresentationCore
    Add-Type -AssemblyName WindowsBase
    Add-Type -AssemblyName System.Windows.Forms
    . $corePath
} catch {
    $msg = $_.Exception.Message
    Write-SetupLogFile "FATAL startup error: $msg"
    try {
        [System.Windows.MessageBox]::Show(
            "Failed to start Setup GUI:`n$msg`n`nLog: $logPath",
            'VRChat Avatar (Unity) Setup',
            [System.Windows.MessageBoxButton]::OK,
            [System.Windows.MessageBoxImage]::Error
        ) | Out-Null
    } catch { }
    exit 1
}

$pkgInfo = Get-SetupPackageInfo -PackageRoot $packageRoot
$initialLang = if ($Language) { $Language } else { Resolve-SetupDefaultLanguage }
$xamlRaw = Get-Content -LiteralPath $xamlPath -Raw -Encoding UTF8
$window = [Windows.Markup.XamlReader]::Parse($xamlRaw)

$fontsDir = Join-Path $scriptDir 'fonts'
if (Test-Path -LiteralPath (Join-Path $fontsDir 'LINESeedJP-Regular.ttf') -PathType Leaf) {
    try {
        $fontsUri = ([System.Uri]((Resolve-Path -LiteralPath $fontsDir).Path.TrimEnd('\') + '\')).AbsoluteUri
        $window.FontFamily = New-Object System.Windows.Media.FontFamily("$fontsUri#LINE Seed JP, Yu Gothic UI, Meiryo UI, Segoe UI")
    } catch {
        Write-SetupLogFile "Font load fallback: $($_.Exception.Message)"
    }
}

function Find-Ui {
    param([string]$Name)
    return $window.FindName($Name)
}

function New-Brush {
    param([string]$Hex)
    $conv = New-Object System.Windows.Media.BrushConverter
    return $conv.ConvertFromString($Hex)
}

$brushes = @{
    BrandBlue   = New-Brush '#2A7AC0'
    MutedGrey   = New-Brush '#A6A6A6'
    NavyText    = New-Brush '#23374D'
    BodyText    = New-Brush '#2D3F52'
    SubtleText  = New-Brush '#476078'
    White       = New-Brush '#FFFFFF'
    Frosted     = New-Brush '#EBFFFFFF'
    BorderBlue  = New-Brush '#C7E3F6'
    DotActive   = New-Brush '#2A7AC0'
    DotInactive = New-Brush '#AAFFFFFF'
    Success     = New-Brush '#15803D'
    SuccessSoft = New-Brush '#DCFCE7'
    Warn        = New-Brush '#B45309'
    WarnSoft    = New-Brush '#FEF3C7'
    Danger      = New-Brush '#B91C1C'
    DangerSoft  = New-Brush '#FEE2E2'
    Info        = New-Brush '#1D4ED8'
    InfoSoft    = New-Brush '#DBEAFE'
}

$slides = @(
    (Find-Ui 'Slide1Welcome'),
    (Find-Ui 'Slide2Env'),
    (Find-Ui 'Slide3Agents'),
    (Find-Ui 'Slide4Project'),
    (Find-Ui 'Slide5Done')
)
$slideTransforms = @(
    (Find-Ui 'Slide1Transform'),
    (Find-Ui 'Slide2Transform'),
    (Find-Ui 'Slide3Transform'),
    (Find-Ui 'Slide4Transform'),
    (Find-Ui 'Slide5Transform')
)
$dots = @(
    (Find-Ui 'Dot0'),
    (Find-Ui 'Dot1'),
    (Find-Ui 'Dot2'),
    (Find-Ui 'Dot3'),
    (Find-Ui 'Dot4')
)

$state = @{
    Lang           = $initialLang
    Locale         = Get-SetupLocale -LocalePath $localePath -Language $initialLang
    CurrentSlide   = 0
    UpgradeMode    = $false
    UpgradeSummary = $null
    TermsAgreed    = $false
    EnvStatus      = $null
    AgentStatus    = $null
    ProjectStatus  = $null
    ProjectPath    = ''
    StarterData    = $null
    Busy           = $false
    LogOpen        = $false
    WorkerPs       = $null
    WorkerHandle   = $null
    WorkerDone     = $null
    WorkerContext  = $null
    LogQueue       = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()
}

function Append-Log {
    param([string]$Text)
    if (-not $Text) { return }
    Write-SetupLogFile $Text
    $box = Find-Ui 'TxtLogOutput'
    if ($box) {
        $ts = Get-Date -Format 'HH:mm:ss'
        $box.AppendText("[$ts] $Text`r`n")
        $box.ScrollToEnd()
    }
}

function Open-UrlSafe {
    param([string]$Url)
    if (-not $Url) { return }
    try {
        Start-Process $Url | Out-Null
        Append-Log "Opened URL: $Url"
    } catch {
        Append-Log "Failed to open URL $Url : $($_.Exception.Message)"
    }
}

function Set-BusyState {
    param(
        [bool]$IsBusy,
        [string]$Title = '',
        [string]$Detail = ''
    )
    $state.Busy = $IsBusy
    $overlay = Find-Ui 'BusyOverlay'
    if ($IsBusy) {
        (Find-Ui 'TxtBusyTitle').Text = if ($Title) { $Title } else { $state.Locale.busy.working }
        (Find-Ui 'TxtBusyDetail').Text = if ($Detail) { $Detail } else { $state.Locale.busy.wait }
        $overlay.Visibility = 'Visible'
    } else {
        $overlay.Visibility = 'Collapsed'
    }
    (Find-Ui 'BtnBack').IsEnabled = (-not $IsBusy) -and ($state.CurrentSlide -gt 0)
    (Find-Ui 'BtnNext').IsEnabled = (-not $IsBusy)
    (Find-Ui 'BtnSkip').IsEnabled = (-not $IsBusy)
    (Find-Ui 'BtnWelcomeStart').IsEnabled = (-not $IsBusy) -and $state.TermsAgreed
    (Find-Ui 'BtnUpgradeRefresh').IsEnabled = (-not $IsBusy)
    (Find-Ui 'BtnUpgradeToNormal').IsEnabled = (-not $IsBusy)
    (Find-Ui 'BtnUpgradeClose').IsEnabled = (-not $IsBusy)
    $hasAutoOutdated = $false
    if ($state.UpgradeSummary -and $state.UpgradeSummary.HasOutdated) {
        $hasAutoOutdated = (@($state.UpgradeSummary.OutdatedAgents | Where-Object { $_.CanInstall }).Count -gt 0)
    }
    (Find-Ui 'BtnUpgradeAll').IsEnabled = (-not $IsBusy) -and $hasAutoOutdated
    foreach ($d in $dots) { $d.IsEnabled = (-not $IsBusy) }
}

function Start-AsyncTask {
    param(
        [string]$Title,
        [string]$Detail,
        [scriptblock]$WorkScript,
        [hashtable]$Params = @{},
        [scriptblock]$OnComplete,
        # Handed to OnComplete as its third argument. OnComplete runs later from the timer tick,
        # where variables of the click handler that started the task no longer exist.
        $Context = $null
    )
    if ($state.Busy) { return }
    Set-BusyState -IsBusy $true -Title $Title -Detail $Detail

    $ps = [powershell]::Create()
    $null = $ps.AddScript({
        param($CoreFile, $WorkCode, $WorkParams, $Queue)
        $ErrorActionPreference = 'Stop'
        . $CoreFile
        $logCb = {
            param($line)
            $Queue.Enqueue([string]$line)
        }
        $WorkParams['LogCallback'] = $logCb
        $sb = [scriptblock]::Create($WorkCode)
        return (& $sb @WorkParams)
    })
    $null = $ps.AddArgument($corePath)
    $null = $ps.AddArgument($WorkScript.ToString())
    $null = $ps.AddArgument($Params)
    $null = $ps.AddArgument($state.LogQueue)

    $state.WorkerPs = $ps
    $state.WorkerDone = $OnComplete
    $state.WorkerContext = $Context
    $state.WorkerHandle = $ps.BeginInvoke()
}

$pollTimer = New-Object System.Windows.Threading.DispatcherTimer
$pollTimer.Interval = [TimeSpan]::FromMilliseconds(100)
$pollTimer.Add_Tick({
    $msg = ''
    while ($state.LogQueue.TryDequeue([ref]$msg)) {
        Append-Log $msg
    }
    if ($state.WorkerHandle -and $state.WorkerHandle.IsCompleted) {
        $ps = $state.WorkerPs
        $handle = $state.WorkerHandle
        $cb = $state.WorkerDone
        $ctx = $state.WorkerContext
        $state.WorkerPs = $null
        $state.WorkerHandle = $null
        $state.WorkerDone = $null
        $state.WorkerContext = $null

        $result = $null
        $err = $null
        try {
            $rawRes = $ps.EndInvoke($handle)
            if ($rawRes -and $rawRes.Count -eq 1) {
                $result = $rawRes[0]
            } elseif ($rawRes -and $rawRes.Count -gt 1) {
                $result = @($rawRes)
            }
            if ($ps.HadErrors -and $ps.Streams.Error.Count -gt 0) {
                $err = ($ps.Streams.Error | ForEach-Object { $_.ToString() }) -join "`n"
            }
        } catch {
            $err = $_.Exception.Message
        } finally {
            try { $ps.Dispose() } catch { }
        }

        while ($state.LogQueue.TryDequeue([ref]$msg)) {
            Append-Log $msg
        }
        Set-BusyState -IsBusy $false
        if ($err) { Append-Log "ERROR: $err" }
        if ($cb) { & $cb $result $err $ctx }
    }
})
$pollTimer.Start()

function New-StatusBadge {
    param(
        [string]$Text,
        [string]$Status
    )
    $bg = $brushes.InfoSoft
    $fg = $brushes.Info
    switch ($Status) {
        'PASS' { $bg = $brushes.SuccessSoft; $fg = $brushes.Success }
        'WARN' { $bg = $brushes.WarnSoft;    $fg = $brushes.Warn }
        'FAIL' { $bg = $brushes.DangerSoft;  $fg = $brushes.Danger }
    }
    $border = New-Object System.Windows.Controls.Border
    $border.Background = $bg
    $border.CornerRadius = New-Object System.Windows.CornerRadius(6)
    $border.Padding = New-Object System.Windows.Thickness(8, 3, 8, 3)
    $border.VerticalAlignment = 'Center'
    $tb = New-Object System.Windows.Controls.TextBlock
    $tb.Text = $Text
    $tb.Foreground = $fg
    $tb.FontSize = 11.5
    $tb.FontWeight = 'SemiBold'
    $border.Child = $tb
    return $border
}

function New-EnvToolRow {
    param($Tool)
    $L = $state.Locale
    $toolLabel = $L.env.tools.($Tool.Id)

    $row = New-Object System.Windows.Controls.Grid
    $row.Margin = New-Object System.Windows.Thickness(0, 0, 0, 12)
    $c1 = New-Object System.Windows.Controls.ColumnDefinition; $c1.Width = New-Object System.Windows.GridLength(1, [System.Windows.GridUnitType]::Star)
    $c2 = New-Object System.Windows.Controls.ColumnDefinition; $c2.Width = New-Object System.Windows.GridLength(14)
    $c3 = New-Object System.Windows.Controls.ColumnDefinition; $c3.Width = New-Object System.Windows.GridLength(122)
    $row.ColumnDefinitions.Add($c1)
    $row.ColumnDefinitions.Add($c2)
    $row.ColumnDefinitions.Add($c3)

    # White rounded pill (matching 2.png)
    $pill = New-Object System.Windows.Controls.Border
    $pill.Background = $brushes.White
    $pill.CornerRadius = New-Object System.Windows.CornerRadius(7)
    $pill.Height = 44
    $pill.Padding = New-Object System.Windows.Thickness(16, 0, 14, 0)
    $pill.Effect = $window.FindResource('SoftCardShadow')
    $pill.ToolTip = if ($Tool.Version) { "$toolLabel ($($Tool.Version))`n$($Tool.Detail)" } else { "$toolLabel`n$($Tool.Detail)" }

    $labelTb = New-Object System.Windows.Controls.TextBlock
    $labelTb.Text = $toolLabel
    $labelTb.Foreground = $brushes.BrandBlue
    $labelTb.FontSize = 14.5
    $labelTb.FontWeight = 'Bold'
    $labelTb.VerticalAlignment = 'Center'
    $labelTb.TextTrimming = 'CharacterEllipsis'
    $pill.Child = $labelTb
    [System.Windows.Controls.Grid]::SetColumn($pill, 0)
    $row.Children.Add($pill) | Out-Null

    # Action / Status button (matching 2.png: Blue "インストール" or Grey "導入済")
    $btn = New-Object System.Windows.Controls.Button
    $btn.Height = 44
    $btn.FontSize = 14
    $btn.Padding = New-Object System.Windows.Thickness(8, 0, 8, 0)

    if ($Tool.Status -eq 'PASS') {
        $btn.Content = $L.env.btnInstalled
        $btn.Style = $window.FindResource('MutedButton')
        $btn.IsEnabled = $false
        $btn.ToolTip = $Tool.Detail
    } else {
        $btn.Content = $L.env.btnInstall
        $btn.Style = $window.FindResource('AzureButton')
        $btn.Tag = [pscustomobject]@{
            Id        = $Tool.Id
            Label     = $toolLabel
            WingetId  = $Tool.WingetId
            CanWinget = $Tool.CanWinget
            DocsUrl   = $Tool.DocsUrl
        }
        $btn.Add_Click({
            param($sender, $e)
            $info = $sender.Tag
            $curL = $state.Locale
            if ($info.CanWinget -and $info.WingetId) {
                $ans = [System.Windows.MessageBox]::Show(
                    ($curL.env.confirmWingetBody -f $info.Label, $info.WingetId),
                    $curL.env.confirmWingetTitle,
                    [System.Windows.MessageBoxButton]::YesNo,
                    [System.Windows.MessageBoxImage]::Question
                )
                if ($ans -ne [System.Windows.MessageBoxResult]::Yes) { return }
                Start-AsyncTask -Title ($curL.env.installingTool -f $info.Label) -Detail "winget install --id $($info.WingetId) -e" -WorkScript {
                    param($WingetId, $LogCallback)
                    Install-SetupToolWithWinget -WingetId $WingetId -LogCallback $LogCallback
                } -Params @{ WingetId = $info.WingetId } -Context $info -OnComplete {
                    param($res, $err, $ctx)
                    $afterL = $state.Locale
                    if ($res -and $res.Success) {
                        Append-Log ($afterL.env.installOk -f $ctx.Label)
                    } else {
                        $code = if ($res) { $res.ExitCode } else { -1 }
                        $failMsg = ($afterL.env.installFail -f $ctx.Label, $code)
                        Append-Log $failMsg
                        [System.Windows.MessageBox]::Show($failMsg, $afterL.errors.genericTitle, [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Warning) | Out-Null
                    }
                    Invoke-EnvScan
                }
            } elseif ($info.DocsUrl) {
                $ans = [System.Windows.MessageBox]::Show(
                    ($curL.env.manualGuideBody -f $info.Label, $info.DocsUrl),
                    ($curL.env.manualGuideTitle -f $info.Label),
                    [System.Windows.MessageBoxButton]::YesNo,
                    [System.Windows.MessageBoxImage]::Information
                )
                if ($ans -eq [System.Windows.MessageBoxResult]::Yes) {
                    Open-UrlSafe $info.DocsUrl
                }
            }
        })
    }

    [System.Windows.Controls.Grid]::SetColumn($btn, 2)
    $row.Children.Add($btn) | Out-Null
    return $row
}

function Render-EnvironmentPanel {
    $leftPanel = Find-Ui 'PanelEnvLeft'
    $rightPanel = Find-Ui 'PanelEnvRight'
    $leftPanel.Children.Clear()
    $rightPanel.Children.Clear()

    if (-not $state.EnvStatus) { return }

    $tools = @($state.EnvStatus.Tools)
    for ($i = 0; $i -lt $tools.Count; $i++) {
        $row = New-EnvToolRow -Tool $tools[$i]
        if ($i -lt 4) {
            $leftPanel.Children.Add($row) | Out-Null
        } else {
            $rightPanel.Children.Add($row) | Out-Null
        }
    }

    Update-NavigationUi
}

function Invoke-EnvScan {
    $L = $state.Locale
    Start-AsyncTask -Title $L.env.scanning -Detail $L.busy.wait -WorkScript {
        param($Root, $LogCallback)
        $null = Update-SessionPathFromRegistry
        & $LogCallback 'Scanning PC environment and disk capacity...'
        Get-SetupEnvironmentStatus -PackageRoot $Root
    } -Params @{ Root = $packageRoot } -OnComplete {
        param($res, $err)
        if ($res) {
            $state.EnvStatus = $res
            Render-EnvironmentPanel
        }
    }
}

function Render-AgentCards {
    $L = $state.Locale
    $panel = Find-Ui 'PanelAgentCards'
    $panel.Children.Clear()
    if (-not $state.AgentStatus) { return }

    foreach ($agent in $state.AgentStatus) {
        $card = New-Object System.Windows.Controls.Border
        $card.Background = $brushes.White
        $card.BorderBrush = if ($agent.PluginInstalled) { $brushes.Success } else { $brushes.BorderBlue }
        $card.BorderThickness = New-Object System.Windows.Thickness(1)
        $card.CornerRadius = New-Object System.Windows.CornerRadius(9)
        $card.Padding = New-Object System.Windows.Thickness(12, 8, 12, 8)
        $card.Margin = New-Object System.Windows.Thickness(0, 0, 0, 7)

        $grid = New-Object System.Windows.Controls.Grid
        $c1 = New-Object System.Windows.Controls.ColumnDefinition; $c1.Width = New-Object System.Windows.GridLength(1, [System.Windows.GridUnitType]::Star)
        $c2 = New-Object System.Windows.Controls.ColumnDefinition; $c2.Width = [System.Windows.GridLength]::Auto
        $grid.ColumnDefinitions.Add($c1)
        $grid.ColumnDefinitions.Add($c2)

        $left = New-Object System.Windows.Controls.StackPanel
        $topRow = New-Object System.Windows.Controls.StackPanel
        $topRow.Orientation = 'Horizontal'

        $nameTb = New-Object System.Windows.Controls.TextBlock
        $nameTb.Text = $agent.DisplayName
        $nameTb.FontSize = 13
        $nameTb.FontWeight = 'Bold'
        $nameTb.Foreground = $brushes.NavyText
        $nameTb.VerticalAlignment = 'Center'
        $nameTb.Margin = New-Object System.Windows.Thickness(0, 0, 8, 0)
        $topRow.Children.Add($nameTb) | Out-Null

        if ($agent.PluginInstalled) {
            if ($agent.PSObject.Properties.Name -contains 'NeedsUpdate' -and $agent.NeedsUpdate) {
                $badgeText = $L.upgrade.statusOutdated -f $agent.InstalledVersion, $agent.TargetVersion
                $topRow.Children.Add((New-StatusBadge -Text $badgeText -Status 'WARN')) | Out-Null
            } else {
                $badgeText = if ($agent.InstalledVersion) { $L.agents.statusInstalled -f $agent.InstalledVersion } else { $L.agents.statusInstalledUnknown }
                $topRow.Children.Add((New-StatusBadge -Text $badgeText -Status 'PASS')) | Out-Null
            }
        } elseif ($agent.AppDetected) {
            $topRow.Children.Add((New-StatusBadge -Text $L.agents.statusNotInstalled -Status 'INFO')) | Out-Null
        } else {
            $topRow.Children.Add((New-StatusBadge -Text $L.agents.statusAppMissing -Status 'WARN')) | Out-Null
        }
        $left.Children.Add($topRow) | Out-Null

        $pathTb = New-Object System.Windows.Controls.TextBlock
        $pathTb.Text = $agent.Detail
        $pathTb.FontSize = 11
        $pathTb.Foreground = $brushes.SubtleText
        $pathTb.Margin = New-Object System.Windows.Thickness(0, 2, 10, 0)
        $pathTb.TextTrimming = 'CharacterEllipsis'
        $left.Children.Add($pathTb) | Out-Null

        [System.Windows.Controls.Grid]::SetColumn($left, 0)
        $grid.Children.Add($left) | Out-Null

        $actions = New-Object System.Windows.Controls.StackPanel
        $actions.Orientation = 'Horizontal'
        $actions.VerticalAlignment = 'Center'

        if ($agent.CanInstall) {
            $btnInst = New-Object System.Windows.Controls.Button
            $btnInst.Content = if ($agent.PluginInstalled) { $L.agents.btnUpdate } else { $L.agents.btnInstall }
            $btnInst.Style = $window.FindResource('AzureButton')
            $btnInst.Padding = New-Object System.Windows.Thickness(12, 5, 12, 5)
            $btnInst.FontSize = 12
            $btnInst.Margin = New-Object System.Windows.Thickness(0, 0, 6, 0)
            $btnInst.Tag = $agent
            $btnInst.Add_Click({
                param($s, $e)
                $ag = $s.Tag
                $curL = $state.Locale
                Start-AsyncTask -Title ($curL.agents.workingInstall -f $ag.DisplayName) -Detail $curL.busy.wait -WorkScript {
                    param($AgentId, $Root, $LogCallback)
                    Install-SetupPluginForAgent -AgentId $AgentId -PackageRoot $Root -SourceMode 'local' -LogCallback $LogCallback
                } -Params @{ AgentId = $ag.Id; Root = $packageRoot } -Context $ag -OnComplete {
                    param($res, $err, $ctx)
                    if ($res -and $res.Success) {
                        Append-Log "$($ctx.DisplayName): $($res.Message)"
                        [System.Windows.MessageBox]::Show($res.Message, $ctx.DisplayName, [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Information) | Out-Null
                    } else {
                        $m = if ($res -and $res.Message) { $res.Message } else { $err }
                        Append-Log "ERROR ($($ctx.DisplayName)): $m"
                        [System.Windows.MessageBox]::Show($m, $state.Locale.errors.genericTitle, [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Warning) | Out-Null
                    }
                    Invoke-AgentScan
                }
            })
            $actions.Children.Add($btnInst) | Out-Null
        }

        if ($agent.CanUninstall) {
            $btnRem = New-Object System.Windows.Controls.Button
            $btnRem.Content = $L.agents.btnUninstall
            $btnRem.Style = $window.FindResource('GlassButton')
            $btnRem.Padding = New-Object System.Windows.Thickness(10, 5, 10, 5)
            $btnRem.FontSize = 12
            $btnRem.Margin = New-Object System.Windows.Thickness(0, 0, 6, 0)
            $btnRem.Tag = $agent
            $btnRem.Add_Click({
                param($s, $e)
                $ag = $s.Tag
                $curL = $state.Locale
                $ans = [System.Windows.MessageBox]::Show(
                    ($curL.agents.confirmUninstallBody -f $ag.DisplayName),
                    $curL.agents.confirmUninstallTitle,
                    [System.Windows.MessageBoxButton]::YesNo,
                    [System.Windows.MessageBoxImage]::Warning
                )
                if ($ans -ne [System.Windows.MessageBoxResult]::Yes) { return }
                Start-AsyncTask -Title ($curL.agents.workingUninstall -f $ag.DisplayName) -Detail $curL.busy.wait -WorkScript {
                    param($AgentId, $Root, $LogCallback)
                    Uninstall-SetupPluginForAgent -AgentId $AgentId -PackageRoot $Root -LogCallback $LogCallback
                } -Params @{ AgentId = $ag.Id; Root = $packageRoot } -Context $ag -OnComplete {
                    param($res, $err, $ctx)
                    if ($res -and $res.Success) {
                        Append-Log "$($ctx.DisplayName): $($res.Message)"
                    } else {
                        $m = if ($res -and $res.Message) { $res.Message } else { $err }
                        [System.Windows.MessageBox]::Show($m, $state.Locale.errors.genericTitle, [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Warning) | Out-Null
                    }
                    Invoke-AgentScan
                }
            })
            $actions.Children.Add($btnRem) | Out-Null
        }

        if (-not $agent.AppDetected -and $agent.DocsUrl) {
            $btnDocs = New-Object System.Windows.Controls.Button
            $btnDocs.Content = $L.agents.btnDocs
            $btnDocs.Style = $window.FindResource('GlassButton')
            $btnDocs.Padding = New-Object System.Windows.Thickness(10, 5, 10, 5)
            $btnDocs.FontSize = 12
            $btnDocs.Tag = $agent.DocsUrl
            $btnDocs.Add_Click({ param($s, $e) Open-UrlSafe $s.Tag })
            $actions.Children.Add($btnDocs) | Out-Null
        }

        [System.Windows.Controls.Grid]::SetColumn($actions, 1)
        $grid.Children.Add($actions) | Out-Null
        $card.Child = $grid
        $panel.Children.Add($card) | Out-Null
    }
}

function Invoke-AgentScan {
    $L = $state.Locale
    Start-AsyncTask -Title $L.busy.working -Detail $L.busy.wait -WorkScript {
        param($Root, $LogCallback)
        $null = Update-SessionPathFromRegistry
        & $LogCallback 'Checking installed AI agent apps...'
        Get-SetupAgentStatus -PackageRoot $Root
    } -Params @{ Root = $packageRoot } -OnComplete {
        param($res, $err)
        if ($res) {
            $state.AgentStatus = @($res)
            Render-AgentCards
        }
    }
}

function Render-ProjectResults {
    $L = $state.Locale
    $panel = Find-Ui 'PanelProjectResults'
    $summary = Find-Ui 'TxtProjectSummary'
    $panel.Children.Clear()

    if (-not $state.ProjectStatus) {
        $summary.Text = $L.project.emptyHint
        $summary.Foreground = $brushes.SubtleText
        return
    }
    if (-not $state.ProjectStatus.ValidProject) {
        $summary.Text = $L.project.invalidProject
        $summary.Foreground = $brushes.Danger
        return
    }

    $summary.Text = ($L.project.summaryFormat -f $state.ProjectStatus.PassCount, $state.ProjectStatus.WarnCount, $state.ProjectStatus.FailCount)
    $summary.Foreground = if ($state.ProjectStatus.FailCount -gt 0) { $brushes.Danger } elseif ($state.ProjectStatus.WarnCount -gt 0) { $brushes.Warn } else { $brushes.Success }

    foreach ($chk in $state.ProjectStatus.Checks) {
        $card = New-Object System.Windows.Controls.Border
        $card.Background = $brushes.Frosted
        $card.BorderBrush = $brushes.BorderBlue
        $card.BorderThickness = New-Object System.Windows.Thickness(1.5)
        $card.CornerRadius = New-Object System.Windows.CornerRadius(9)
        $card.Padding = New-Object System.Windows.Thickness(14, 8, 14, 8)
        $card.Margin = New-Object System.Windows.Thickness(0, 0, 0, 7)

        $grid = New-Object System.Windows.Controls.Grid
        $c1 = New-Object System.Windows.Controls.ColumnDefinition; $c1.Width = New-Object System.Windows.GridLength(165)
        $c2 = New-Object System.Windows.Controls.ColumnDefinition; $c2.Width = New-Object System.Windows.GridLength(74)
        $c3 = New-Object System.Windows.Controls.ColumnDefinition; $c3.Width = New-Object System.Windows.GridLength(1, [System.Windows.GridUnitType]::Star)
        $grid.ColumnDefinitions.Add($c1)
        $grid.ColumnDefinitions.Add($c2)
        $grid.ColumnDefinitions.Add($c3)

        $label = if ($L.project.checks.PSObject.Properties.Name -contains $chk.Key) { $L.project.checks.($chk.Key) } else { $chk.Key }
        $tbName = New-Object System.Windows.Controls.TextBlock
        $tbName.Text = $label
        $tbName.FontSize = 12.5
        $tbName.FontWeight = 'SemiBold'
        $tbName.Foreground = $brushes.NavyText
        $tbName.VerticalAlignment = 'Center'
        [System.Windows.Controls.Grid]::SetColumn($tbName, 0)
        $grid.Children.Add($tbName) | Out-Null

        $badge = New-StatusBadge -Text $chk.Status -Status $chk.Status
        $badge.HorizontalAlignment = 'Left'
        [System.Windows.Controls.Grid]::SetColumn($badge, 1)
        $grid.Children.Add($badge) | Out-Null

        $tbDet = New-Object System.Windows.Controls.TextBlock
        $tbDet.Text = $chk.Detail
        $tbDet.FontSize = 12
        $tbDet.Foreground = $brushes.BodyText
        $tbDet.TextWrapping = 'Wrap'
        $tbDet.VerticalAlignment = 'Center'
        [System.Windows.Controls.Grid]::SetColumn($tbDet, 2)
        $grid.Children.Add($tbDet) | Out-Null

        $card.Child = $grid
        $panel.Children.Add($card) | Out-Null
    }
}

function Render-DoneSlide {
    $installedIds = @()
    if ($state.AgentStatus) {
        $installedIds = @($state.AgentStatus | Where-Object { $_.PluginInstalled -and $_.Id -ne 'claude' } | ForEach-Object { $_.Id })
    }
    $proj = if ($state.ProjectStatus -and $state.ProjectStatus.ValidProject) { $state.ProjectStatus.ProjectPath } else { '' }
    $data = Get-SetupStarterPrompts -Language $state.Lang -AgentIds $installedIds -ProjectPath $proj
    $state.StarterData = $data

    # Keep Slide 3 AI setup prompt box synchronized with language
    (Find-Ui 'TxtAiSetupPromptBox').Text = $data.AiSetupPrompt

    $stepsPanel = Find-Ui 'PanelDoneSteps'
    $stepsPanel.Children.Clear()
    foreach ($s in $data.Steps) {
        $tb = New-Object System.Windows.Controls.TextBlock
        $tb.Text = $s
        $tb.FontSize = 13
        $tb.Foreground = $brushes.BodyText
        $tb.TextWrapping = 'Wrap'
        $tb.Margin = New-Object System.Windows.Thickness(0, 0, 0, 4)
        $stepsPanel.Children.Add($tb) | Out-Null
    }

    $cmb = Find-Ui 'CmbStarterPrompts'
    $prevIdx = if ($cmb.SelectedIndex -ge 0) { $cmb.SelectedIndex } else { 0 }
    $cmb.Items.Clear()
    foreach ($p in $data.Prompts) {
        $cmb.Items.Add($p.Label) | Out-Null
    }
    if ($cmb.Items.Count -gt 0) {
        $cmb.SelectedIndex = [Math]::Min($prevIdx, $cmb.Items.Count - 1)
        (Find-Ui 'TxtStarterPromptPreview').Text = $data.Prompts[$cmb.SelectedIndex].Text
    }

    (Find-Ui 'BtnOpenProjectFolder').Visibility = if ($proj) { 'Visible' } else { 'Collapsed' }
    (Find-Ui 'TxtStarterCopied').Text = ''
}

function New-UpgradePreviewSummary {
    $curVer = $pkgInfo.Version
    $mockAgents = @(
        [pscustomobject]@{
            Id = 'antigravity'; DisplayName = 'Antigravity'; AppDetected = $true; PluginInstalled = $true
            InstalledVersion = '0.23.0'; TargetVersion = $curVer; NeedsUpdate = $true
            CanInstall = $true; CanUninstall = $true
            Detail = (Join-Path $env:USERPROFILE '.gemini\config\plugins\dsh-vrc-unity-supporter')
            DocsUrl = 'https://antigravity.google/'
        },
        [pscustomobject]@{
            Id = 'dsh'; DisplayName = 'DeepSeek Harness'; AppDetected = $true; PluginInstalled = $true
            InstalledVersion = '0.22.0'; TargetVersion = $curVer; NeedsUpdate = $true
            CanInstall = $true; CanUninstall = $true
            Detail = (Join-Path $env:LOCALAPPDATA 'Programs\DeepSeek Harness')
            DocsUrl = 'https://www.deepseek.com/en/harness/'
        }
    )
    $outdated = @($mockAgents | Where-Object { $_.NeedsUpdate })
    return [pscustomobject]@{
        CurrentVersion  = $curVer
        HasOutdated     = ($outdated.Count -gt 0)
        HasAnyInstalled = $true
        OutdatedAgents  = $outdated
        InstalledAgents = $mockAgents
        Agents          = $mockAgents
    }
}

function Render-UpgradeSlide {
    $L = $state.Locale
    $U = $L.upgrade
    $summary = $state.UpgradeSummary
    $targetVer = if ($summary -and $summary.CurrentVersion) { $summary.CurrentVersion } else { $pkgInfo.Version }
    $hasOutdated = [bool]($summary -and $summary.HasOutdated)

    (Find-Ui 'TxtUpgradeHeading').Text = if ($hasOutdated) { $U.heading } else { $U.headingDone }
    (Find-Ui 'TxtUpgradeSubtitle').Text = if ($hasOutdated) { ($U.subtitle -f $targetVer) } else { ($U.subtitleDone -f $targetVer) }
    (Find-Ui 'BtnUpgradeAll').Content = $U.btnUpdateAll
    (Find-Ui 'BtnUpgradeClose').Content = $U.btnClose
    (Find-Ui 'BtnUpgradeRefresh').Content = $U.btnRefresh
    (Find-Ui 'BtnUpgradeToNormal').Content = $U.btnToNormal
    (Find-Ui 'ExpUpgradePrompt').Header = $U.promptExpander
    (Find-Ui 'BtnCopyUpgradePrompt').Content = $U.btnCopyPrompt
    (Find-Ui 'TxtUpgradeCopyHint').Text = ''

    $outdatedList = if ($summary -and $summary.OutdatedAgents) { @($summary.OutdatedAgents) } else { @() }
    $autoOutdated = @($outdatedList | Where-Object { $_.CanInstall })

    if ($hasOutdated) {
        (Find-Ui 'BtnUpgradeAll').Visibility = 'Visible'
        (Find-Ui 'BtnUpgradeAll').IsEnabled = (-not $state.Busy) -and ($autoOutdated.Count -gt 0)
        (Find-Ui 'BtnUpgradeClose').Visibility = 'Collapsed'
        if ($autoOutdated.Count -eq 0) {
            (Find-Ui 'ExpUpgradePrompt').IsExpanded = $true
        }
    } else {
        (Find-Ui 'BtnUpgradeAll').Visibility = 'Collapsed'
        (Find-Ui 'BtnUpgradeClose').Visibility = 'Visible'
        (Find-Ui 'BtnUpgradeClose').IsEnabled = (-not $state.Busy)
    }

    $panel = Find-Ui 'PanelUpgradeAgents'
    $panel.Children.Clear()

    $displayAgents = @()
    if ($summary -and $summary.InstalledAgents) {
        $displayAgents = @($summary.InstalledAgents | Sort-Object -Property @{ Expression = { -not $_.NeedsUpdate } }, DisplayName)
    }

    foreach ($ag in $displayAgents) {
        $card = New-Object System.Windows.Controls.Border
        $card.Background = $brushes.Frosted
        $card.BorderBrush = if ($ag.NeedsUpdate) { $brushes.Warn } else { $brushes.Success }
        $card.BorderThickness = New-Object System.Windows.Thickness(1.5)
        $card.CornerRadius = New-Object System.Windows.CornerRadius(11)
        $card.Padding = New-Object System.Windows.Thickness(16, 11, 16, 11)
        $card.Margin = New-Object System.Windows.Thickness(0, 0, 0, 9)
        $card.Effect = $window.FindResource('SoftCardShadow')

        $grid = New-Object System.Windows.Controls.Grid
        $c1 = New-Object System.Windows.Controls.ColumnDefinition; $c1.Width = New-Object System.Windows.GridLength(1, [System.Windows.GridUnitType]::Star)
        $c2 = New-Object System.Windows.Controls.ColumnDefinition; $c2.Width = [System.Windows.GridLength]::Auto
        $grid.ColumnDefinitions.Add($c1)
        $grid.ColumnDefinitions.Add($c2)

        $left = New-Object System.Windows.Controls.StackPanel
        $topRow = New-Object System.Windows.Controls.StackPanel
        $topRow.Orientation = 'Horizontal'

        $nameTb = New-Object System.Windows.Controls.TextBlock
        $nameTb.Text = $ag.DisplayName
        $nameTb.FontSize = 14.5
        $nameTb.FontWeight = 'Bold'
        $nameTb.Foreground = $brushes.NavyText
        $nameTb.VerticalAlignment = 'Center'
        $nameTb.Margin = New-Object System.Windows.Thickness(0, 0, 10, 0)
        $topRow.Children.Add($nameTb) | Out-Null

        if ($ag.NeedsUpdate) {
            $badgeText = $U.statusOutdated -f $ag.InstalledVersion, $targetVer
            $topRow.Children.Add((New-StatusBadge -Text $badgeText -Status 'WARN')) | Out-Null
        } else {
            $verShow = if ($ag.InstalledVersion) { $ag.InstalledVersion } else { $targetVer }
            $badgeText = $U.statusUpToDate -f $verShow
            $topRow.Children.Add((New-StatusBadge -Text $badgeText -Status 'PASS')) | Out-Null
        }
        $left.Children.Add($topRow) | Out-Null

        $detailTb = New-Object System.Windows.Controls.TextBlock
        $detailTb.Text = if ($ag.NeedsUpdate -and -not $ag.CanInstall) { $U.noAutoHint } else { $ag.Detail }
        $detailTb.FontSize = 11.5
        $detailTb.Foreground = if ($ag.NeedsUpdate -and -not $ag.CanInstall) { $brushes.Warn } else { $brushes.SubtleText }
        $detailTb.Margin = New-Object System.Windows.Thickness(0, 4, 12, 0)
        $detailTb.TextTrimming = 'CharacterEllipsis'
        $detailTb.TextWrapping = if ($ag.NeedsUpdate -and -not $ag.CanInstall) { 'Wrap' } else { 'NoWrap' }
        $left.Children.Add($detailTb) | Out-Null

        [System.Windows.Controls.Grid]::SetColumn($left, 0)
        $grid.Children.Add($left) | Out-Null

        $right = New-Object System.Windows.Controls.StackPanel
        $right.Orientation = 'Horizontal'
        $right.VerticalAlignment = 'Center'

        if ($ag.NeedsUpdate -and $ag.CanInstall) {
            $btnOne = New-Object System.Windows.Controls.Button
            $btnOne.Content = $U.btnUpdateOne
            $btnOne.Style = $window.FindResource('AzureButton')
            $btnOne.Padding = New-Object System.Windows.Thickness(16, 7, 16, 7)
            $btnOne.FontSize = 13
            $btnOne.Tag = $ag
            $btnOne.Add_Click({
                param($s, $e)
                $targetAg = $s.Tag
                $curL = $state.Locale
                Start-AsyncTask -Title ($curL.upgrade.workingOne -f $targetAg.DisplayName) -Detail $curL.busy.wait -WorkScript {
                    param($AgentId, $Root, $LogCallback)
                    Install-SetupPluginForAgent -AgentId $AgentId -PackageRoot $Root -SourceMode 'local' -LogCallback $LogCallback
                } -Params @{ AgentId = $targetAg.Id; Root = $packageRoot } -Context $targetAg -OnComplete {
                    param($res, $err, $ctx)
                    if ($res -and $res.Success) {
                        Append-Log "$($ctx.DisplayName): $($res.Message)"
                    } else {
                        $m = if ($res -and $res.Message) { $res.Message } else { $err }
                        Append-Log "ERROR ($($ctx.DisplayName)): $m"
                        [System.Windows.MessageBox]::Show($m, $state.Locale.errors.genericTitle, [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Warning) | Out-Null
                    }
                    Invoke-UpgradeScan
                }
            })
            $right.Children.Add($btnOne) | Out-Null
        } elseif ($ag.NeedsUpdate) {
            $right.Children.Add((New-StatusBadge -Text $U.statusManual -Status 'INFO')) | Out-Null
        }

        [System.Windows.Controls.Grid]::SetColumn($right, 1)
        $grid.Children.Add($right) | Out-Null
        $card.Child = $grid
        $panel.Children.Add($card) | Out-Null
    }

    (Find-Ui 'TxtUpgradePromptBox').Text = Get-SetupUpgradePrompt -Language $state.Lang -TargetVersion $targetVer -OutdatedAgents $outdatedList
}

function Invoke-UpgradeScan {
    $L = $state.Locale
    Start-AsyncTask -Title $L.busy.working -Detail $L.busy.wait -WorkScript {
        param($Root, $LogCallback)
        $null = Update-SessionPathFromRegistry
        & $LogCallback 'Checking installed plugin versions...'
        Get-SetupUpgradeSummary -PackageRoot $Root
    } -Params @{ Root = $packageRoot } -OnComplete {
        param($res, $err)
        if ($res) {
            $state.UpgradeSummary = $res
            $state.AgentStatus = @($res.Agents)
            Render-UpgradeSlide
            if ($state.AgentStatus) { Render-AgentCards }
        }
    }
}

function Enter-UpgradeMode {
    param([bool]$Animate = $false)
    $state.UpgradeMode = $true
    foreach ($sl in $slides) { $sl.Visibility = 'Collapsed' }
    $upg = Find-Ui 'SlideUpgrade'
    $upg.Visibility = 'Visible'
    $upg.Opacity = 1.0
    (Find-Ui 'SlideUpgradeTransform').X = 0.0
    Render-UpgradeSlide
    Update-NavigationUi
}

function Exit-UpgradeMode {
    param([bool]$Animate = $true)
    $state.UpgradeMode = $false
    (Find-Ui 'SlideUpgrade').Visibility = 'Collapsed'
    $state.CurrentSlide = 0
    for ($i = 0; $i -lt $slides.Count; $i++) {
        $slides[$i].Visibility = if ($i -eq 0) { 'Visible' } else { 'Collapsed' }
    }
    if ($Animate) {
        $ease = New-Object System.Windows.Media.Animation.CubicEase
        $ease.EasingMode = [System.Windows.Media.Animation.EasingMode]::EaseOut
        $animX = New-Object System.Windows.Media.Animation.DoubleAnimation
        $animX.From = 60.0
        $animX.To = 0.0
        $animX.Duration = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(220))
        $animX.EasingFunction = $ease
        $animOp = New-Object System.Windows.Media.Animation.DoubleAnimation
        $animOp.From = 0.0
        $animOp.To = 1.0
        $animOp.Duration = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(220))
        $animOp.EasingFunction = $ease
        $slideTransforms[0].BeginAnimation([System.Windows.Media.TranslateTransform]::XProperty, $animX)
        $slides[0].BeginAnimation([System.Windows.UIElement]::OpacityProperty, $animOp)
    } else {
        $slideTransforms[0].X = 0.0
        $slides[0].Opacity = 1.0
    }
    Update-NavigationUi
}

function Update-NavigationUi {
    $L = $state.Locale

    if ($state.UpgradeMode) {
        (Find-Ui 'PanelNavDots').Visibility = 'Collapsed'
        (Find-Ui 'BtnBack').Visibility = 'Collapsed'
        (Find-Ui 'BtnSkip').Visibility = 'Collapsed'
        (Find-Ui 'BtnNext').Visibility = 'Collapsed'
        return
    }

    (Find-Ui 'PanelNavDots').Visibility = 'Visible'
    $idx = $state.CurrentSlide
    $stepNames = @($L.steps.welcome, $L.steps.env, $L.steps.agents, $L.steps.project, $L.steps.done)

    for ($i = 0; $i -lt $dots.Count; $i++) {
        $dot = $dots[$i]
        $dot.ToolTip = $stepNames[$i]
        if ($i -eq $idx) {
            $dot.Width = 26
            $dot.Background = $brushes.DotActive
        } else {
            $dot.Width = 10
            $dot.Background = $brushes.DotInactive
        }
    }

    (Find-Ui 'BtnBack').Visibility = if ($idx -eq 0) { 'Collapsed' } else { 'Visible' }
    (Find-Ui 'BtnBack').IsEnabled = (-not $state.Busy) -and ($idx -gt 0)
    (Find-Ui 'BtnSkip').Visibility = if ($idx -eq 3) { 'Visible' } else { 'Collapsed' }

    $btnNext = Find-Ui 'BtnNext'
    if ($idx -eq 0) {
        $btnNext.Visibility = 'Collapsed'
    } else {
        $btnNext.Visibility = 'Visible'
        $btnNext.Content = if ($idx -eq 4) { $L.nav.finish } else { $L.nav.next }
        # On Slide 2, show muted style when required tools are still missing (still clickable so user is never trapped)
        $hasMissingReq = $false
        if ($idx -eq 1 -and $state.EnvStatus) {
            $hasMissingReq = (@($state.EnvStatus.Tools | Where-Object { $_.Category -eq 'required' -and $_.Status -ne 'PASS' }).Count -gt 0)
        }
        $btnNext.Style = if ($hasMissingReq) { $window.FindResource('MutedButton') } else { $window.FindResource('AzureButton') }
    }
}

function Apply-Localization {
    $L = $state.Locale
    $window.Title = "$($L.appTitle) v$($pkgInfo.Version)"

    $isJa = ($state.Lang -eq 'ja')
    (Find-Ui 'BtnHeaderLangJa').Background = if ($isJa) { $brushes.BrandBlue } else { [System.Windows.Media.Brushes]::Transparent }
    (Find-Ui 'BtnHeaderLangJa').Foreground = if ($isJa) { $brushes.White } else { $brushes.SubtleText }
    (Find-Ui 'BtnHeaderLangEn').Background = if (-not $isJa) { $brushes.BrandBlue } else { [System.Windows.Media.Brushes]::Transparent }
    (Find-Ui 'BtnHeaderLangEn').Foreground = if (-not $isJa) { $brushes.White } else { $brushes.SubtleText }

    # Slide 1
    (Find-Ui 'TxtWelcomeHeading').Text = $L.welcome.heading
    (Find-Ui 'TxtWelcomeHeadingGlow').Text = $L.welcome.heading
    (Find-Ui 'ChkAgreeTerms').Content = $L.welcome.agreeTerms
    (Find-Ui 'BtnViewTerms').Content = $L.welcome.viewTerms
    (Find-Ui 'BtnWelcomeStart').Content = $L.welcome.startButton
    (Find-Ui 'BtnWelcomeStart').IsEnabled = (-not $state.Busy) -and $state.TermsAgreed

    # Slide 2
    (Find-Ui 'TxtEnvHeading').Text = $L.env.heading
    (Find-Ui 'BtnEnvRescan').Content = $L.env.btnCheck

    # Slide 3
    (Find-Ui 'TxtAgentsHeading').Text = $L.agents.heading
    (Find-Ui 'TxtAgentsLead').Text = $L.agents.lead
    (Find-Ui 'TxtAiCopyHint').Text = ''
    (Find-Ui 'BtnCopyAiSetupPrompt').Content = $L.agents.btnCopy
    (Find-Ui 'ExpDirectInstall').Header = $L.agents.directExpander
    (Find-Ui 'BtnAgentsRefresh').Content = $L.agents.refresh

    # Slide 4
    (Find-Ui 'TxtProjectHeading').Text = $L.project.heading
    (Find-Ui 'TxtProjectSubtitle').Text = $L.project.subtitle
    (Find-Ui 'BtnBrowseProject').Content = $L.project.btnBrowse
    (Find-Ui 'BtnCheckProject').Content = $L.project.btnCheck

    # Slide 5
    (Find-Ui 'TxtDoneHeading').Text = $L.done.heading
    (Find-Ui 'TxtDoneSubtitle').Text = $L.done.subtitle
    (Find-Ui 'TxtDoneNextTitle').Text = $L.done.nextStepsTitle
    (Find-Ui 'TxtDonePromptsTitle').Text = $L.done.promptsTitle
    (Find-Ui 'BtnCopyStarterPrompt').Content = $L.done.btnCopyPrompt
    (Find-Ui 'BtnOpenProjectFolder').Content = $L.done.btnOpenProject
    (Find-Ui 'BtnOpenGithub').Content = $L.done.btnOpenGithub

    # Footer / Log
    (Find-Ui 'BtnBack').Content = $L.nav.back
    (Find-Ui 'BtnSkip').Content = $L.nav.skip
    (Find-Ui 'BtnOpenLogFile').Content = $L.nav.openLog
    (Find-Ui 'BtnToggleLog').Content = if ($state.LogOpen) { $L.nav.logHide } else { $L.nav.logShow }
    (Find-Ui 'TxtLogPath').Text = $logPath

    Update-NavigationUi
    if ($state.UpgradeMode) { Render-UpgradeSlide }
    Render-EnvironmentPanel
    if ($state.AgentStatus) { Render-AgentCards }
    Render-ProjectResults
    Render-DoneSlide
}

function Set-SetupLanguage {
    param([string]$Lang)
    $state.Lang = $Lang
    $state.Locale = Get-SetupLocale -LocalePath $localePath -Language $Lang
    Apply-Localization
}

function Show-Slide {
    param(
        [int]$TargetIndex,
        [bool]$Animate = $true
    )
    if ($TargetIndex -lt 0 -or $TargetIndex -ge $slides.Count) { return }
    $oldIdx = $state.CurrentSlide
    if ($TargetIndex -eq $oldIdx) {
        Update-NavigationUi
        return
    }

    $forward = ($TargetIndex -gt $oldIdx)
    $offset = if ($forward) { 75.0 } else { -75.0 }
    $oldSlide = $slides[$oldIdx]
    $newSlide = $slides[$TargetIndex]
    $newTransform = $slideTransforms[$TargetIndex]
    $state.CurrentSlide = $TargetIndex

    $oldSlide.Visibility = 'Collapsed'
    $newSlide.Visibility = 'Visible'

    if ($Animate) {
        $ease = New-Object System.Windows.Media.Animation.CubicEase
        $ease.EasingMode = [System.Windows.Media.Animation.EasingMode]::EaseOut

        $animX = New-Object System.Windows.Media.Animation.DoubleAnimation
        $animX.From = $offset
        $animX.To = 0.0
        $animX.Duration = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(220))
        $animX.EasingFunction = $ease

        $animOp = New-Object System.Windows.Media.Animation.DoubleAnimation
        $animOp.From = 0.0
        $animOp.To = 1.0
        $animOp.Duration = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds(220))
        $animOp.EasingFunction = $ease

        $newTransform.BeginAnimation([System.Windows.Media.TranslateTransform]::XProperty, $animX)
        $newSlide.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $animOp)
    } else {
        $newTransform.X = 0.0
        $newSlide.Opacity = 1.0
    }

    Update-NavigationUi

    if ($TargetIndex -eq 1 -and -not $state.EnvStatus -and -not $RenderScreenshotsTo) {
        Invoke-EnvScan
    } elseif ($TargetIndex -eq 4) {
        Render-DoneSlide
    }
}

function Save-WindowScreenshot {
    param([string]$OutPath)
    $window.UpdateLayout()
    $w = [int][math]::Ceiling($window.ActualWidth)
    $h = [int][math]::Ceiling($window.ActualHeight)
    if ($w -le 0 -or $h -le 0) { return }
    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($w, $h, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($window)
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))
    $fs = [System.IO.File]::Open($OutPath, [System.IO.FileMode]::Create)
    try { $enc.Save($fs) } finally { $fs.Dispose() }
}

# --- Event Wiring -----------------------------------------------------------
(Find-Ui 'BtnHeaderLangJa').Add_Click({ Set-SetupLanguage 'ja' })
(Find-Ui 'BtnHeaderLangEn').Add_Click({ Set-SetupLanguage 'en' })

$chkAgree = Find-Ui 'ChkAgreeTerms'
$chkAgree.Add_Checked({
    $state.TermsAgreed = $true
    (Find-Ui 'BtnWelcomeStart').IsEnabled = (-not $state.Busy)
})
$chkAgree.Add_Unchecked({
    $state.TermsAgreed = $false
    (Find-Ui 'BtnWelcomeStart').IsEnabled = $false
})

(Find-Ui 'BtnViewTerms').Add_Click({
    $L = $state.Locale
    [System.Windows.MessageBox]::Show(
        $L.welcome.termsBody,
        $L.welcome.termsTitle,
        [System.Windows.MessageBoxButton]::OK,
        [System.Windows.MessageBoxImage]::Information
    ) | Out-Null
})

(Find-Ui 'BtnWelcomeStart').Add_Click({
    if ($state.TermsAgreed) { Show-Slide 1 }
})

(Find-Ui 'BtnBack').Add_Click({
    if ($state.CurrentSlide -gt 0) { Show-Slide ($state.CurrentSlide - 1) }
})
(Find-Ui 'BtnSkip').Add_Click({
    if ($state.CurrentSlide -lt ($slides.Count - 1)) { Show-Slide ($state.CurrentSlide + 1) }
})
(Find-Ui 'BtnNext').Add_Click({
    if ($state.CurrentSlide -eq ($slides.Count - 1)) {
        $window.Close()
    } else {
        Show-Slide ($state.CurrentSlide + 1)
    }
})

for ($i = 0; $i -lt $dots.Count; $i++) {
    $dots[$i].Tag = $i
    $dots[$i].Add_Click({
        param($s, $e)
        $target = [int]$s.Tag
        if ($state.Busy) { return }
        if ($target -gt 0 -and -not $state.TermsAgreed) { return }
        Show-Slide $target
    })
}

(Find-Ui 'BtnEnvRescan').Add_Click({ Invoke-EnvScan })
(Find-Ui 'BtnAgentsRefresh').Add_Click({ Invoke-AgentScan })

(Find-Ui 'BtnUpgradeRefresh').Add_Click({ Invoke-UpgradeScan })
(Find-Ui 'BtnUpgradeToNormal').Add_Click({ Exit-UpgradeMode -Animate $true })
(Find-Ui 'BtnUpgradeClose').Add_Click({ $window.Close() })

(Find-Ui 'BtnUpgradeAll').Add_Click({
    if (-not $state.UpgradeSummary -or -not $state.UpgradeSummary.HasOutdated) { return }
    $targets = @($state.UpgradeSummary.OutdatedAgents | Where-Object { $_.CanInstall } | ForEach-Object { [string]$_.Id })
    if ($targets.Count -eq 0) { return }
    $curL = $state.Locale
    Start-AsyncTask -Title $curL.upgrade.workingAll -Detail $curL.busy.wait -WorkScript {
        param($AgentIds, $Root, $LogCallback)
        $results = [System.Collections.Generic.List[object]]::new()
        foreach ($aid in @($AgentIds)) {
            & $LogCallback "Updating plugin for $aid..."
            $r = Install-SetupPluginForAgent -AgentId $aid -PackageRoot $Root -SourceMode 'local' -LogCallback $LogCallback
            $results.Add([pscustomobject]@{
                AgentId = $aid
                Success = [bool]($r -and $r.Success)
                Message = if ($r) { [string]$r.Message } else { 'Unknown error' }
            })
        }
        return $results.ToArray()
    } -Params @{ AgentIds = $targets; Root = $packageRoot } -OnComplete {
        param($res, $err)
        $failed = @()
        foreach ($item in @($res)) {
            if (-not $item) { continue }
            if ($item.Success) {
                Append-Log "Updated $($item.AgentId): $($item.Message)"
            } else {
                Append-Log "ERROR updating $($item.AgentId): $($item.Message)"
                $failed += $item
            }
        }
        if ($err -or $failed.Count -gt 0) {
            [System.Windows.MessageBox]::Show(
                $state.Locale.upgrade.summaryPartial,
                $state.Locale.errors.genericTitle,
                [System.Windows.MessageBoxButton]::OK,
                [System.Windows.MessageBoxImage]::Warning
            ) | Out-Null
        }
        Invoke-UpgradeScan
    }
})

(Find-Ui 'BtnCopyUpgradePrompt').Add_Click({
    $txt = (Find-Ui 'TxtUpgradePromptBox').Text
    if ($txt) {
        [System.Windows.Clipboard]::SetText($txt)
        (Find-Ui 'TxtUpgradeCopyHint').Text = $state.Locale.upgrade.copied
        (Find-Ui 'TxtUpgradeCopyHint').Foreground = $brushes.Success
        Append-Log 'Copied AI upgrade prompt to clipboard.'
    }
})

(Find-Ui 'ExpDirectInstall').Add_Expanded({
    if (-not $state.AgentStatus) { Invoke-AgentScan }
})

(Find-Ui 'BtnCopyAiSetupPrompt').Add_Click({
    $txt = (Find-Ui 'TxtAiSetupPromptBox').Text
    if ($txt) {
        [System.Windows.Clipboard]::SetText($txt)
        (Find-Ui 'TxtAiCopyHint').Text = $state.Locale.agents.copied
        (Find-Ui 'TxtAiCopyHint').Foreground = $brushes.Success
        Append-Log 'Copied AI self-setup prompt to clipboard.'
    }
})

(Find-Ui 'BtnBrowseProject').Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.ShowNewFolderButton = $false
    if ((Find-Ui 'TxtProjectPath').Text) {
        $dlg.SelectedPath = (Find-Ui 'TxtProjectPath').Text
    }
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        (Find-Ui 'TxtProjectPath').Text = $dlg.SelectedPath
        (Find-Ui 'BtnCheckProject').RaiseEvent((New-Object System.Windows.RoutedEventArgs([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent)))
    }
})

(Find-Ui 'BtnCheckProject').Add_Click({
    $p = (Find-Ui 'TxtProjectPath').Text.Trim()
    if (-not $p) { return }
    $state.ProjectPath = $p
    $L = $state.Locale
    Start-AsyncTask -Title $L.project.checking -Detail $p -WorkScript {
        param($Proj, $Root, $LogCallback)
        & $LogCallback "Inspecting Unity project (read-only): $Proj"
        Get-SetupProjectStatus -ProjectPath $Proj -PackageRoot $Root
    } -Params @{ Proj = $p; Root = $packageRoot } -OnComplete {
        param($res, $err)
        if ($res) {
            $state.ProjectStatus = $res
            Render-ProjectResults
        }
    }
})

(Find-Ui 'CmbStarterPrompts').Add_SelectionChanged({
    $cmb = Find-Ui 'CmbStarterPrompts'
    if ($state.StarterData -and $cmb.SelectedIndex -ge 0 -and $cmb.SelectedIndex -lt $state.StarterData.Prompts.Count) {
        (Find-Ui 'TxtStarterPromptPreview').Text = $state.StarterData.Prompts[$cmb.SelectedIndex].Text
        (Find-Ui 'TxtStarterCopied').Text = ''
    }
})

(Find-Ui 'BtnCopyStarterPrompt').Add_Click({
    $txt = (Find-Ui 'TxtStarterPromptPreview').Text
    if ($txt) {
        [System.Windows.Clipboard]::SetText($txt)
        (Find-Ui 'TxtStarterCopied').Text = $state.Locale.done.copied
        Append-Log 'Copied starter prompt to clipboard.'
    }
})

(Find-Ui 'BtnOpenProjectFolder').Add_Click({
    if ($state.ProjectStatus -and $state.ProjectStatus.ValidProject) {
        Start-Process explorer.exe -ArgumentList $state.ProjectStatus.ProjectPath | Out-Null
    }
})

(Find-Ui 'BtnOpenGithub').Add_Click({
    Open-UrlSafe 'https://github.com/mistraparutenaste/vrc-avatar-ai-supporter'
})

(Find-Ui 'BtnToggleLog').Add_Click({
    $state.LogOpen = -not $state.LogOpen
    (Find-Ui 'LogDrawer').Visibility = if ($state.LogOpen) { 'Visible' } else { 'Collapsed' }
    (Find-Ui 'BtnToggleLog').Content = if ($state.LogOpen) { $state.Locale.nav.logHide } else { $state.Locale.nav.logShow }
})

(Find-Ui 'BtnOpenLogFile').Add_Click({
    if (Test-Path -LiteralPath $logPath -PathType Leaf) {
        Start-Process notepad.exe -ArgumentList $logPath | Out-Null
    }
})

$window.Add_Closed({
    $pollTimer.Stop()
    if ($state.WorkerPs) {
        try { $state.WorkerPs.Stop(); $state.WorkerPs.Dispose() } catch { }
    }
})

# Initialize UI
Apply-Localization
Append-Log "Setup GUI initialized (v$($pkgInfo.Version), lang=$($state.Lang), root=$packageRoot)"

if (-not $RenderScreenshotsTo -and -not $TestExitAfterLoad) {
    try {
        $startupSummary = Get-SetupUpgradeSummary -PackageRoot $packageRoot
        $state.UpgradeSummary = $startupSummary
        $state.AgentStatus = @($startupSummary.Agents)
        if ($ForceUpgradePreview) {
            if (-not $startupSummary.HasOutdated) {
                $state.UpgradeSummary = New-UpgradePreviewSummary
            }
            Enter-UpgradeMode -Animate $false
            Append-Log 'Showing upgrade screen (preview mode).'
        } elseif ($startupSummary.HasOutdated) {
            $names = ($startupSummary.OutdatedAgents | ForEach-Object { "$($_.DisplayName) v$($_.InstalledVersion)" }) -join ', '
            Append-Log "Detected outdated plugin(s): $names (target v$($pkgInfo.Version))"
            Enter-UpgradeMode -Animate $false
        }
    } catch {
        Append-Log "Startup upgrade check skipped: $($_.Exception.Message)"
    }
}

if ($RenderScreenshotsTo) {
    $window.Add_ContentRendered({
        try {
            $null = New-Item -ItemType Directory -Force -Path $RenderScreenshotsTo
            $scrollReport = [ordered]@{}

            # Slide 0 (Upgrade screen preview)
            $state.UpgradeSummary = New-UpgradePreviewSummary
            Enter-UpgradeMode -Animate $false
            Save-WindowScreenshot (Join-Path $RenderScreenshotsTo 'slide0_upgrade.png')
            $scrollReport['SlideUpgrade'] = [math]::Round((Find-Ui 'ScrollSlideUpgrade').ScrollableHeight, 1)

            # Slide 1 (Welcome, agreed so blue CTA is visible)
            Exit-UpgradeMode -Animate $false
            (Find-Ui 'ChkAgreeTerms').IsChecked = $true
            Save-WindowScreenshot (Join-Path $RenderScreenshotsTo 'slide1_welcome.png')

            # Slide 2 (Env with real status)
            $state.EnvStatus = Get-SetupEnvironmentStatus -PackageRoot $packageRoot
            Render-EnvironmentPanel
            Show-Slide -TargetIndex 1 -Animate $false
            Save-WindowScreenshot (Join-Path $RenderScreenshotsTo 'slide2_env.png')
            $scrollReport['Slide2'] = [math]::Round((Find-Ui 'ScrollSlide2').ScrollableHeight, 1)

            # Slide 3 (AI prompt)
            Show-Slide -TargetIndex 2 -Animate $false
            Save-WindowScreenshot (Join-Path $RenderScreenshotsTo 'slide3_agents.png')
            $scrollReport['Slide3'] = [math]::Round((Find-Ui 'ScrollSlide3').ScrollableHeight, 1)

            # Slide 4 (Unity project)
            Show-Slide -TargetIndex 3 -Animate $false
            Save-WindowScreenshot (Join-Path $RenderScreenshotsTo 'slide4_project.png')
            $scrollReport['Slide4'] = [math]::Round((Find-Ui 'ScrollSlide4').ScrollableHeight, 1)

            # Slide 5 (Done)
            Show-Slide -TargetIndex 4 -Animate $false
            Save-WindowScreenshot (Join-Path $RenderScreenshotsTo 'slide5_done.png')
            $scrollReport['Slide5'] = [math]::Round((Find-Ui 'ScrollSlide5').ScrollableHeight, 1)

            $scrollJson = ($scrollReport | ConvertTo-Json -Compress)
            [System.IO.File]::WriteAllText((Join-Path $RenderScreenshotsTo 'scroll_report.json'), $scrollJson, [System.Text.UTF8Encoding]::new($false))
        } finally {
            $window.Close()
        }
    })
} elseif ($TestExitAfterLoad) {
    $window.Add_Loaded({ $window.Close() })
}

$null = $window.ShowDialog()
exit 0
