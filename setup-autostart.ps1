param(
    [int]$Port = 5180,
    [switch]$InstallAutostart,
    [switch]$UninstallAutostart,
    [switch]$OpenFirewall
)

$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$BackendDir = Join-Path $RootDir "backend"
$ExePath = Join-Path $BackendDir "bin\Release\net10.0-windows\JiaoLongWebPanel.exe"
if (-not (Test-Path $ExePath)) {
    $ExePath = Join-Path $BackendDir "bin\Debug\net10.0-windows\JiaoLongWebPanel.exe"
}

$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "请右键 PowerShell 选择「以管理员身份运行」后再执行防火墙放行或开机自启配置。"
    exit 1
}

$TaskName = "JiaoLongWebPanel"
$RuleName = "JiaoLongWebPanel-TCP-$Port"

if ($OpenFirewall) {
    $existing = Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue
    if (-not $existing) {
        New-NetFirewallRule -DisplayName $RuleName -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow -Profile Private,Domain | Out-Null
        Write-Host "已添加防火墙入站放行规则: $RuleName (TCP $Port)" -ForegroundColor Green
    } else {
        Write-Host "防火墙规则已存在: $RuleName" -ForegroundColor Yellow
    }
}

if ($InstallAutostart) {
    if (-not (Test-Path $ExePath)) {
        Write-Error "未找到后端可执行文件，请先运行 start-panel.ps1 或 dotnet build。"
        exit 1
    }

    $currentUser = if ($env:USERDOMAIN) { "$env:USERDOMAIN\$env:USERNAME" } else { $env:USERNAME }
    $action = New-ScheduledTaskAction -Execute $ExePath -Argument "--silent-dup" -WorkingDirectory $BackendDir

    # 1) 登录时触发（延迟 15 秒等待托盘与显卡驱动就绪）
    $logonTrigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
    $logonTrigger.Delay = "PT15S"

    # 2) 屏幕解锁时自动补拉（StateChange 8 = SessionUnlock）
    $unlockTriggerClass = Get-CimClass -Namespace "Root/Microsoft/Windows/TaskScheduler" -ClassName "MSFT_TaskSessionStateChangeTrigger"
    $unlockTrigger = New-CimInstance -CimClass $unlockTriggerClass -ClientOnly
    $unlockTrigger.StateChange = [uint32]8
    $unlockTrigger.UserId = $currentUser
    $unlockTrigger.Delay = "PT5S"
    $unlockTrigger.Enabled = $true

    # 3) 系统睡眠唤醒时自动补拉（Power-Troubleshooter EventID 1）
    $eventTriggerClass = Get-CimClass -Namespace "Root/Microsoft/Windows/TaskScheduler" -ClassName "MSFT_TaskEventTrigger"
    $wakeTrigger = New-CimInstance -CimClass $eventTriggerClass -ClientOnly
    $wakeTrigger.Subscription = "<QueryList><Query Id='0' Path='System'><Select Path='System'>*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and (EventID=1)]]</Select></Query></QueryList>"
    $wakeTrigger.Delay = "PT8S"
    $wakeTrigger.Enabled = $true

    $principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet `
        -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries `
        -StartWhenAvailable `
        -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -RestartCount 999 `
        -RestartInterval (New-TimeSpan -Minutes 1)

    Register-ScheduledTask `
        -TaskName $TaskName `
        -Action $action `
        -Trigger @($logonTrigger, $unlockTrigger, $wakeTrigger) `
        -Principal $principal `
        -Settings $settings `
        -Force | Out-Null

    Write-Host "已注册管理员权限开机自启任务（含登录 15s 延迟 + 解锁/唤醒补拉 + 异常自动重启）: $TaskName ($ExePath)" -ForegroundColor Green
}

if ($UninstallAutostart) {
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "已移除开机自启任务: $TaskName" -ForegroundColor Yellow
}

if (-not $OpenFirewall -and -not $InstallAutostart -and -not $UninstallAutostart) {
    Write-Host "用法示例:" -ForegroundColor Cyan
    Write-Host "  放行防火墙 + 注册自启: .\setup-autostart.ps1 -OpenFirewall -InstallAutostart"
    Write-Host "  卸载自启任务:          .\setup-autostart.ps1 -UninstallAutostart"
}
