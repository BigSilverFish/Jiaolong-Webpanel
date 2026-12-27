# 蛟龙游戏控制中心 · 平板网页与副屏控制台 (`web-panel`)

基于机械革命蛟龙系列（`ACPI\PNP0C14\MIFS_0` WMI 接口）构建的独立后台服务 + 局域网平板控制台（支持安卓平板、iPad 浏览器/PWA，以及配套的安卓沉浸式 WebView 副屏 App）。

> **提示**：本服务完全独立运行，**无需打开原版桌面控制中心**，同时运行反而容易发生 WMI / 风扇控制冲突。
>
> **机型兼容说明**：本项目仅在 **机械革命蛟龙 16 Pro（R9-7940HX + RTX 4070 Laptop）** 上实测并正常使用，其他机型是否能够正常使用不做保证。

---

## 目录结构

```text
web-panel/
├── backend/              # ASP.NET Core (.NET 10, WinExe 托盘常驻服务)
├── frontend/             # Vite + React + TypeScript + PWA 平板端页面
├── android-app/          # Android 5.0+ (API 21) 全屏沉浸式 WebView 套壳工程
├── start-panel.ps1       # 一键构建并静默启动 PC 端托盘服务
└── setup-autostart.ps1   # 放行防火墙端口 + 注册开机/解锁/唤醒自启计划任务
```

---

## 核心功能

- **实时硬件遥测（1Hz WebSocket）**：CPU 温度/占用/功耗/频率、NVIDIA GPU 温度/占用/频率/显存/功耗（`NvAPIWrapper.Net` + `nvidia-smi` 流式读取）、双风扇 RPM、内存与磁盘占用，附 60 秒实时趋势折线图。
- **基础硬件控制（PIN 安全锁保护）**：性能模式（安静 / 平衡 / 狂飙）、一键强冷、Logo 氛围灯、RGB 键盘模式/亮度/颜色、Fn 锁、触控板锁、显卡输出模式切换（仅写 WMI，不强制重启）。
- **PC 端托管 7 点风扇曲线**：平板端触控拖拽 7 节点曲线，温控循环与温度迟滞防抖在 PC 后台独立运行（平板熄屏/断开不中断），带高温看门狗兜底与服务退出自动还原。
- **CPU / GPU 超频与场景预设**：CPU 功耗墙/温度墙、Windows 睿频与频率限制、GPU 核心/显存超频与锁频、多套一键场景预设持久化、一键恢复安全默认。
- **PC 端无黑框托盘常驻**：右下角系统托盘图标展示实时温度，支持 Explorer 重启自动重建图标、睡眠唤醒与解锁自动补拉服务、本地滚动日志 `panel-service.log`。
- **平板端与安卓副屏 App**：适配安卓平板与 iPad 横屏；配套的 `android-app` 支持 Android 5.0+、隐藏状态栏与导航栏、仅电脑在线时保持屏幕常亮、每 2 秒自动探测主/备地址重连。

---

## 环境要求

- **PC 端编译/运行**：Windows 10 / 11 x64，[.NET 10 SDK](https://dotnet.microsoft.com/download)，[Node.js](https://nodejs.org/)（用于构建前端）。
- **硬件权限**：真实硬件读写与风扇/超频控制需**以管理员身份运行**；仅调试界面可使用 `--mock` 模拟模式。
- **安卓 App 编译（可选）**：JDK 17 与 Android SDK（`compileSdk 36`，`minSdk 21`）。

---

## 快速开始

### 1. 构建前端并启动 PC 后台服务

```powershell
# 首次运行（自动安装前端依赖、构建并编译 Release 托盘服务，以管理员权限启动）
powershell -ExecutionPolicy Bypass -File ".\start-panel.ps1" -RebuildFrontend -RebuildBackend
```

若仅在无真实硬件或非管理员环境下体验界面与交互：

```powershell
powershell -ExecutionPolicy Bypass -File ".\start-panel.ps1" -Mock
```

启动后查看桌面右下角系统托盘图标，右键可复制局域网访问地址或 USB 有线 `adb reverse` 命令。默认控制解锁 PIN 为 `1234`（可在 `backend/appsettings.json` 中修改）。

### 2. 放行防火墙与配置开机自启（可选）

以**管理员身份**运行 PowerShell：

```powershell
# 放行 TCP 5180 入站并注册「开机登录 + 屏幕解锁 + 睡眠唤醒」自启任务
powershell -ExecutionPolicy Bypass -File ".\setup-autostart.ps1" -OpenFirewall -InstallAutostart
```

卸载自启任务：

```powershell
powershell -ExecutionPolicy Bypass -File ".\setup-autostart.ps1" -UninstallAutostart
```

### 3. 平板端访问

- **浏览器 / PWA（安卓平板 & iPad 通用）**：访问托盘提示的 `http://<电脑局域网IP>:5180`，或点击右上角「扫码 / 连接」扫码打开并添加到主屏幕。
- **安卓沉浸式副屏 App（`android-app/`）**：
  ```powershell
  cd android-app
  .\gradlew.bat assembleDebug
  ```
  生成 `app/build/outputs/apk/debug/app-debug.apk` 安装到平板即可（也支持插上 Type-C 线后电脑端执行 `adb reverse tcp:5180 tcp:5180` 走 USB 零延迟直连）。

---

## 可选组件说明（脱离原控制中心运行时）

本项目已将 `LibreHardwareMonitorLib`、`HidSharp`、`NvAPIWrapper.Net` 切换为标准 NuGet 引用，**克隆本目录即可独立编译运行**。

以下两项增强能力为按需可选（缺少时不影响服务启动及绝大部分功能）：
1. **解除显卡功耗墙（EC `0xE4`）**：需在运行目录放置 `EC-Access-Tool.exe`、`WinRing0x64.dll`、`WinRing0x64.sys`。
2. **AMD Curve Optimizer 全核降压（`set-coall`）与“导入原软件档位”**：当本目录位于原控制中心同级子目录（存在 `../..` 下的原程序集与 `AppMachineInfo`）时自动启用；独立部署时对应按钮会提示未找到原文件。

---

## 安全提醒

- 超频、降压、自定义风扇曲线与解除功耗墙属于硬件级调校操作，服务端已对参数范围做硬性校验，但仍请结合本机散热能力谨慎调整并关注温度变化。
- 公开仓库前请确认 `backend/appsettings.json` 中的 `Pin` 为默认值，切勿提交个人敏感配置。
