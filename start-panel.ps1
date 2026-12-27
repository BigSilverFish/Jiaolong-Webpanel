param(
    [switch]$Mock,
    [switch]$RebuildFrontend,
    [switch]$RebuildBackend
)

$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$FrontendDir = Join-Path $RootDir "frontend"
$BackendDir = Join-Path $RootDir "backend"
$WwwrootIndex = Join-Path $BackendDir "wwwroot\index.html"
$ExePath = Join-Path $BackendDir "bin\Release\net10.0-windows\JiaoLongWebPanel.exe"

if ($RebuildFrontend -or -not (Test-Path $WwwrootIndex)) {
    Write-Host "[1/3] 构建平板端前端..." -ForegroundColor Cyan
    Push-Location $FrontendDir
    try {
        if (-not (Test-Path (Join-Path $FrontendDir "node_modules"))) {
            npm.cmd install
        }
        npm.cmd run build
    }
    finally {
        Pop-Location
    }
}

if ($RebuildBackend -or -not (Test-Path $ExePath)) {
    Write-Host "[2/3] 编译静默托盘后端 (Release)..." -ForegroundColor Cyan
    dotnet build (Join-Path $BackendDir "JiaoLongWebPanel.csproj") -c Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$argList = @()
if ($Mock) { $argList += "--mock" }

Write-Host "[3/3] 后台静默启动蛟龙平板控制中心（右下角托盘图标）..." -ForegroundColor Green
if (-not $Mock -and -not $isAdmin) {
    if ($argList.Count -gt 0) {
        Start-Process -FilePath $ExePath -ArgumentList $argList -WorkingDirectory $BackendDir -Verb RunAs
    } else {
        Start-Process -FilePath $ExePath -WorkingDirectory $BackendDir -Verb RunAs
    }
} else {
    if ($argList.Count -gt 0) {
        Start-Process -FilePath $ExePath -ArgumentList $argList -WorkingDirectory $BackendDir
    } else {
        Start-Process -FilePath $ExePath -WorkingDirectory $BackendDir
    }
}
