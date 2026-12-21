# Security Policy

## Supported Versions

| Version | Supported |
|---|---|
| 1.1.x | Yes |
| 1.0.x | No |

## Reporting a Vulnerability

请不要在公开 Issue 中披露未修复的安全问题。请通过 GitHub 仓库的 **Security → Report a vulnerability** 私下提交：

https://github.com/Wangjiahui01/PulseDesk/security/advisories/new

报告中请包含影响版本、复现步骤、潜在影响和建议修复方式。维护者会在确认后通过私密公告同步进展。

## Security Model

PulseDesk 的预期安全边界：

- 程序默认以标准权限运行，只有用户主动点击管理员模式时才请求 UAC
- 所有采集和保存在本机完成，程序不发起网络请求
- PawnIO 安装程序来自官方 GitHub Release，内置固定 SHA-256 校验；安装前会先弹窗说明并由用户确认
- 历史数据库位于 `%LOCALAPPDATA%\PulseDesk\pulsedesk.db`，不包含进程命令行、用户名或网络内容
- 诊断报告只包含硬件型号、读数、权限与驱动状态，不包含账号令牌或用户文档

以下情况属于已知设计范围：

- 程序未做代码签名，Windows SmartScreen 可能显示未知发布者
- 管理员模式和 PawnIO 属于内核级传感器访问能力，应由用户在了解用途后自行确认
- 本地拥有管理员权限的恶意程序可以修改本程序的配置或数据库，这不在本程序防护范围内
