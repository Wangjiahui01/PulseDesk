# Third-Party Notices

PulseDesk 使用以下第三方组件。各组件按其各自许可证分发；以下信息仅作归属说明，不替代各项目随附的完整许可证文本。

| 组件 | 版本 | 许可证 | 项目主页 |
|---|---:|---|---|
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp | 2.6.4 | Apache-2.0 | https://software.seekye.com/hidsharp |
| PawnIO | 2.2.0 | GPL-2.0 | https://github.com/namazso/PawnIO |
| PawnIO.Modules（由 LibreHardwareMonitor 内嵌） | 随 LHM 0.9.6 内嵌 | LGPL-2.1 | https://github.com/namazso/PawnIO.Modules |
| Microsoft.Data.Sqlite | 8.0.11 | MIT | https://learn.microsoft.com/dotnet/standard/data/sqlite/ |
| SQLitePCLRaw | 2.1.6 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| System.Diagnostics.PerformanceCounter | 8.0.1 | MIT | https://dotnet.microsoft.com/ |
| System.Management | 10.0.2 | MIT | https://dotnet.microsoft.com/ |
| .NET Runtime (仅独立便携版内置) | 8.0.x | MIT | https://github.com/dotnet/runtime |

## LibreHardwareMonitor / DiskInfoToolkit / RAMSPDToolkit-NDD

这些组件按 Mozilla Public License 2.0（MPL-2.0）提供。PulseDesk 通过 NuGet 原样引用它们，未修改其源代码。MPL-2.0 全文可从以下地址获取：

https://www.mozilla.org/MPL/2.0/

对应源代码可从表中项目主页获取。

## Apache-2.0 组件

HidSharp、SQLitePCLRaw 及其捆绑的 SQLite 组件按 Apache License 2.0 提供：

https://www.apache.org/licenses/LICENSE-2.0

## MIT 组件

Microsoft.Data.Sqlite、.NET 运行时和 Microsoft 系统库按 MIT License 提供：

https://opensource.org/license/mit

## PawnIO 2.2.0（传感器驱动）

PulseDesk 在用户主动确认后，可以安装内置的 PawnIO 2.2.0 官方安装程序，用于让 LibreHardwareMonitor 读取 CPU 温度、主板风扇转速、供电电压等传感器。

- 官方发布页：https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0
- 源代码：https://github.com/namazso/PawnIO
- 许可证：GNU General Public License v2.0（全文见 `licenses/PawnIO-COPYING.txt`）
- 内置文件：`PawnIO_setup_2.2.0.exe`（运行时从程序资源释放到临时目录）
- 文件大小：3,410,960 字节
- SHA-256：`1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032`
- Authenticode 签名者：`CN=namazso.eu, O=namazso, L=Debrecen, C=HU`（构建时验证为 Valid）
- PulseDesk 在每次执行前都会重新计算内置安装资源的 SHA-256，不匹配时停止安装

安装过程使用官方参数 `-install -silent`。该驱动为内核级组件，PulseDesk 只有在用户阅读说明并点击“是”后才会启动它；拒绝安装不影响其他监控功能。

## PawnIO.Modules

LibreHardwareMonitor 0.9.6 在其程序集内嵌了 PawnIO 模块二进制（如 `IntelMSR`、`LpcIO`、`RyzenSMU`、`SmbusI801` 等）。这些模块按 GNU Lesser General Public License v2.1 提供：

- 源代码：https://github.com/namazso/PawnIO.Modules
- 许可证全文：`licenses/PawnIO.Modules-COPYING.txt`

## 许可证全文

`licenses` 目录包含本项目分发组件所涉许可证的全文：

- `MPL-2.0.txt`
- `Apache-2.0.txt`
- `MIT.txt`
- `PawnIO-COPYING.txt`（GPL-2.0）
- `PawnIO.Modules-COPYING.txt`（LGPL-2.1）

## 说明

- 发行包中的 `PulseDesk-Lite.exe` 不包含 .NET 运行时，需要目标系统另行安装 .NET 8 Desktop Runtime。
- 发行包中的 `PulseDesk.exe` 为自包含单文件，内含 .NET 8 Runtime 与上表所列托管/本地组件。
- LibreHardwareMonitorLib 及其依赖的 NuGet 包元数据、许可证文件和项目声明是许可证合规信息的主要来源。
