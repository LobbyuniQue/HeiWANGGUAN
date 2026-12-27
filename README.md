# 网管 · HeiWANGGUAN

以前断网靠喊，现在双击就行。

网管是面向 Windows 10 / 11 x64 的本机网络管理应用。可以先看系统出口，再检查网关、DNS 和网页访问，或到专业工作台核对网卡、方案与变更记录。网络写入有中断连接的风险，请先准备本地恢复方式。

## 1.0 Beta

此版本用于验证同一 EXE 的安装、免安装、修复、替换旧版和用户资料接替。首次启动会检查当前用户的旧应用资料。程序保留原件，暂停接替的规则，清除原授权。详情见[使用说明](使用说明.md)。

演示程序使用模拟网卡和诊断结果，可用于试用界面。正式程序可以修改真实网络，请在本机控制台操作。

在 Windows PowerShell 5.1 中，于仓库根目录运行以下命令。需要 x64 系统和 .NET Framework 4.8。

```powershell
.\开发\build.ps1
.\开发\tests\test.ps1 -PortableDemo
.\开发\tests\TransferChecks.ps1
.\开发\tests\InstallerChecks.ps1
.\开发\build\HeiWANGGUAN.Demo.exe
```

- Alt+1、Alt+2、Alt+3 分别进入综合概览、专业工作台与快捷面板。
- F2 打开配置中心，F1 查看离线说明。
- 选中网卡只会改变工作目标。系统选路按不同目的地址单独核对。
- 快捷方案先显示差异。自动化默认仅提醒，使用执行权限需要逐条验证和授权。

[使用说明](使用说明.md) · [程序与字体许可](NOTICE.md) · [GPL-3.0-only](LICENSE)
