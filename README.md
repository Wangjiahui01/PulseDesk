# PulseDesk

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)
![License](https://img.shields.io/badge/license-MIT-2EA043)
![Version](https://img.shields.io/badge/version-v1.1.0-0848AF)

**PulseDesk** 是一个本地离线运行的 Windows 硬件监控桌面面板，使用原生 WPF 与 .NET 8 开发。它把 CPU、GPU、内存、风扇、电压、温度、存储健康、磁盘和网络吞吐集中在一个实时界面里，并提供告警、历史记录、CSV 导出、诊断报告与系统托盘功能。

项目不发起网络请求，不上传遥测，也不要求注册账号。所有采集和存储都在本机完成。

![PulseDesk 总览面板](docs/screenshots/overview.png)

## 功能亮点

- **总览面板**：CPU、GPU、内存环形仪表，实时负载/温度曲线，温度榜、风扇、关键电压、系统健康、磁盘读写与网络吞吐
- **每核心负载热力图**：按物理核心显示当前负载和逻辑线程明细，低/中/高负载自动着色
- **完整硬件传感器**：CPU 封装温度、核心温度、功耗、电压、主板风扇、供电轨、SSD 温度/健康状态等（取决于硬件与驱动支持）
- **NVIDIA 显卡监控**：核心温度、热点/显存温度、负载、功耗、显存占用、核心/显存频率、风扇转速与占空比
- **告警系统**：5 条规则可逐条开关，各自设置阈值、持续时间和重复提醒间隔；支持严重级别、提示音、托盘通知和“静音 1 小时”
- **历史与诊断**：SQLite 历史采样（每 5 秒，默认保留 14 天）、CSV 导出、可独立打开的 HTML 诊断报告
- **桌面体验**：单实例唤醒、系统托盘、关闭到托盘、开机启动、启动最小化、窗口置顶
- **低开销设计**：按需渲染当前页面，隐藏到托盘后暂停界面刷新；本机实测隐藏后单核等效 CPU 约 0.04%，私有内存约 133 MB

## 截图

| 总览 | 显卡 |
|---|---|
| ![](docs/screenshots/overview.png) | ![](docs/screenshots/gpu.png) |

| 处理器与每核心热力图 | 硬件传感器 |
|---|---|
| ![](docs/screenshots/cpu.png) | ![](docs/screenshots/sensors.png) |

![诊断报告](docs/screenshots/diagnostic-report.png)

## 下载

请前往 [GitHub Releases](https://github.com/Wangjiahui01/PulseDesk/releases/latest) 下载最新版本。

| 文件 | 说明 |
|---|---|
| `PulseDesk.exe` | **独立便携版**，约 78 MB，自带 .NET 运行时，目标电脑无需安装依赖 |
| `PulseDesk-Lite.exe` | **轻量版**，约 12 MB，需要已安装 .NET 8 Desktop Runtime x64，内存占用更低 |
| `PulseDesk-win-x64.zip` | 完整压缩包，包含两个版本、说明、许可证、校验值和截图 |

系统要求：Windows 10/11 x64。当前构建未做代码签名，首次运行时 Windows SmartScreen 可能提示未知发布者。

## 完整传感器与 PawnIO

程序默认以标准权限运行，可直接读取 CPU 负载/频率、NVIDIA 显卡传感器、内存、磁盘卷、进程与网络数据。

要读取 CPU 封装温度、每核心温度、CPU 功耗、Vcore、主板风扇转速和主板供电轨，请点击左下角 **“启用完整传感器”** 或总览页的 **“管理员模式”**，确认 Windows UAC。程序会以管理员身份重新启动自身。

LibreHardwareMonitor 0.9.6 通过 [PawnIO](https://github.com/namazso/PawnIO) 内核驱动访问这些硬件寄存器。管理员实例检测到驱动缺失时，会在总览页和侧栏提示安装：

1. 点击“安装传感器驱动”并阅读确认说明
2. PulseDesk 从内置资源取出官方签名的 PawnIO 2.2.0 安装包，校验固定 SHA-256 后使用官方参数 `-install -silent` 安装
3. 安装成功后自动重启并加载完整传感器

拒绝安装不影响其他监控功能，依赖 PawnIO 的读数会显示为 `--`。不会在未经确认的情况下运行安装程序。校验值与许可证见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

> 传感器是否可见取决于 CPU、主板、BIOS、驱动和权限。不同主板的 Super I/O 芯片差异较大，程序只显示硬件实际暴露的读数，不填入推测值。

## 告警规则

| 规则 | 默认阈值 | 默认持续时间 | 回差 |
|---|---:|---:|---:|
| CPU 温度 | 90°C | 5 秒 | 3°C |
| GPU 温度 | 83°C | 5 秒 | 3°C |
| CPU 负载 | 95% | 5 秒 | 5% |
| GPU 负载 | 98% | 5 秒 | 5% |
| 内存占用 | 90% | 5 秒 | 3% |

- 每条规则可独立启用、设置阈值和 1–120 秒的持续时间
- 默认每 10 分钟重复提醒一次；设为 0 表示一次连续超限只提醒一次
- 当前值低于“阈值 - 回差”后才会重置告警状态
- 超过阈值 5 个单位（°C 或百分点）记为“严重”，否则为“警告”
- 事件页支持静音 1 小时、导出 CSV 和清空记录

## 隐私与权限

- 无网络请求、无遥测、无账号、无云端同步
- 数据目录：`%LOCALAPPDATA%\PulseDesk\`
  - `settings.json`：用户设置
  - `pulsedesk.db`：SQLite 历史采样和告警事件
  - `errors.log`：仅出现未处理异常时写入
- 仅在用户主动点击管理员模式时请求 UAC
- 第一版只做监测，不提供风扇调速、超频、降压或 BIOS 修改

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows x64）：

```powershell
git clone https://github.com/Wangjiahui01/PulseDesk.git
cd PulseDesk

dotnet restore PulseDesk.csproj -r win-x64
dotnet build PulseDesk.csproj -c Release -r win-x64 --no-restore

dotnet publish PulseDesk.csproj -c Release -r win-x64 --no-restore `
  --self-contained true -o artifacts/portable `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false
```

运行核心测试：

```powershell
dotnet run --project tests/PulseDesk.CoreTests/PulseDesk.CoreTests.csproj -c Release
```

GitHub Actions 工作流位于 `.github/workflows/`：

- `build.yml`：每次推送到 `main`/`master`、PR 和手动触发时运行测试并构建两个版本
- `release.yml`：推送到 `main`/`master`、推送 `v*` 标签或手动触发时运行测试、构建两个版本、生成 ZIP/校验值，并按 `PulseDesk.csproj` 中的版本号创建 GitHub Release；已存在同一版本 Release 时自动跳过

> `Assets/PawnIO_setup.exe` 是官方签名的未修改安装包，已固定 SHA-256：`1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032`。

## 项目结构

```text
├─ App.xaml / App.xaml.cs         应用启动、单实例与全局异常处理
├─ MainWindow.xaml(.cs)           主窗口、页面交互和告警 UI
├─ Controls/                      RingGauge、MetricChart 自绘控件
├─ Models/                        快照与传感器数据模型
├─ Services/
│  ├─ SystemMonitorService.cs     采集调度与快照组装
│  ├─ HardwareSensorProvider.cs   LibreHardwareMonitor 封装
│  ├─ NvidiaProvider.cs           NVML 显卡指标
│  ├─ WindowsMetricsProvider.cs   CPU/内存/磁盘/网络/进程/卷
│  ├─ AlertEngine.cs              告警状态机、回差、冷却、静音
│  ├─ HistoryRepository.cs        SQLite 历史记录与 CSV 导出
│  ├─ DiagnosticsService.cs       HTML 诊断报告
│  ├─ PawnIoService.cs            PawnIO 校验、安装与检测
│  └─ SingleInstanceService.cs    命名互斥量、唤醒事件、实例交接
├─ Themes/Theme.xaml              深色主题、控件模板和数据模板
├─ Assets/                        图标与固定版本的 PawnIO 官方安装包
├─ tests/PulseDesk.CoreTests/     56 项核心逻辑与集成测试
├─ docs/screenshots/              界面与诊断报告截图
├─ licenses/                      第三方许可证全文
└─ .github/workflows/             GitHub Actions 构建与发布
```

## 验证情况

- Release 干净构建：0 警告、0 错误
- 核心测试：56 项全部通过
- UI 冒烟测试：通过（`RESULT=PASS`），覆盖 7 个页面、实时 GPU 读数、每核心负载、图表、告警、静音、诊断报告、SQLite、CSV 和设置解析
- 单实例端到端测试：隐藏实例被成功唤醒，第二实例正常退出
- 独立版与轻量版发布产物均通过冒烟测试
- 本机标准权限、16 线程、RTX 3080 实测（轻量版）：
  - 总览页可见：工作集约 194 MB，私有内存约 142 MB，单核等效 CPU 约 0.09%
  - 隐藏到托盘：工作集约 177 MB，私有内存约 133 MB，单核等效 CPU 约 0.04%

自动化验证在标准权限环境下完成。管理员模式下的完整 CPU/主板传感器读数取决于具体硬件和驱动，建议通过设置页的“导出诊断报告”核对目标机器状态。

## 已知限制

- 仅支持 Windows 10/11 x64
- 当前以第一块 NVIDIA 显卡作为主 GPU 汇总；多 NVIDIA 显卡和 AMD/Intel 独显的完整专用读数尚未做多卡适配
- 每核心热力图依赖 LibreHardwareMonitor 的 `CPU Core #n Thread #m` 负载传感器命名
- 物理磁盘健康状态依赖 Windows `MSFT_PhysicalDisk` 数据；系统不提供时只显示卷容量
- 不提供风扇控制、超频、降压、驱动更新或 BIOS 修改
- 尚未进行代码签名

## 参与贡献

欢迎提交 Issue 和 Pull Request。请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。报告硬件兼容问题时，附上在设置页导出的诊断报告会很有帮助。安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。

## 许可证

PulseDesk 自身代码采用 [MIT License](LICENSE)。第三方组件、内置 PawnIO 安装包及 PawnIO.Modules 分别遵循其原许可证，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 `licenses/` 目录。

版本变更见 [CHANGELOG.md](CHANGELOG.md)。

## English Overview

PulseDesk is a local, privacy-first Windows hardware monitoring dashboard built with WPF and .NET 8. It monitors CPU, NVIDIA GPU, memory, temperatures, fan speeds, voltages, storage health, disk and network throughput, with per-core load heatmaps, configurable alerts, SQLite history, CSV export, HTML diagnostics, and system tray support. No telemetry or network access is used. Prebuilt binaries are available on the Releases page.
