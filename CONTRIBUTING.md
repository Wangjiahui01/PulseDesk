# Contributing to PulseDesk

感谢愿意改进 PulseDesk。提交 Issue 或 Pull Request 前，请先阅读以下约定。

## 报告问题

提交 Bug 时请尽量包含：

- Windows 版本与架构（需要 Windows 10/11 x64）
- PulseDesk 版本号（设置页底部或 Release 页面）
- 是否以管理员模式运行，以及本机是否已安装 PawnIO
- 复现步骤、预期结果和实际结果
- 如涉及硬件传感器，请在设置页点击“导出诊断报告”，检查不包含个人敏感信息后附上报告

硬件传感器兼容性问题请同时说明 CPU、主板、显卡和 BIOS 版本。

## 开发环境

- Windows 10/11 x64
- .NET 8 SDK
- 推荐 Visual Studio 2022 或 JetBrains Rider，也可以直接使用 `dotnet` CLI

```powershell
dotnet restore PulseDesk.csproj -r win-x64
dotnet build PulseDesk.csproj -c Release -r win-x64 --no-restore
dotnet run --project tests/PulseDesk.CoreTests/PulseDesk.CoreTests.csproj -c Release
```

UI 冒烟测试：

```powershell
dotnet run --project PulseDesk.csproj -c Release -- --smoke-test .\artifacts\smoke
```

该命令只会写入指定的冒烟测试输出目录，完成后自动退出。测试截图和报告位于输出目录中。

## 提交 Pull Request

- 每个 PR 聚焦一个明确问题，避免混入无关重构或格式化
- 说明改动目的、行为变化、验证命令和结果
- 修改告警、历史、PawnIO 或单实例逻辑时，请同时补充 `tests/PulseDesk.CoreTests/Program.cs` 中的测试
- 修改 UI 时请提供受影响的页面截图，并确认浅色/深色文字在 1260×760 及以上窗口尺寸可读
- 不要在仓库中提交 `bin/`、`obj/`、`artifacts/`、`release/`、ZIP 或数据库文件
- 新增第三方依赖前请先开 Issue 讨论许可证、体积和隐私影响

## 代码约定

- 使用 C# 12 / .NET 8，可空引用类型保持开启
- 保持现有 WPF 代码隐藏结构，不为小改动引入完整 MVVM 框架
- 用户可见文本使用中文；代码标识符使用英文
- 传感器采集失败时返回空值或明确提示，不填入估算或伪造读数
- 新增 P/Invoke 或管理员操作时，必须处理拒绝授权和失败降级
