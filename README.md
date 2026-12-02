# Time Saver

<img src="launcher/assets/icon-v1/time-saver-icon.png" width="96" alt="Time Saver icon">

几个主流网课平台脚本的懒人整合包，为了方便管理加了一个启动器。

启动器支持集中管理本地工具的启动、环境检查、常用配置、日志和备份。

## 功能

- 四个内置适配：Autovisor、UnipusAI、domooc、学习通工具；也可用本地 `launcher/tools.json` 添加启动入口。
- 现代双栏界面：左侧工具列表与状态点 + 全局「工具箱 / 启动器设置」，右侧单页卡片式工作区，支持**深色 / 浅色主题一键切换**（自动持久化）。
- 启动 / 一键停止（支持连同子进程树一并清理，可在设置切换）；只管理启动器自己启动的进程。
- Autovisor INI、UnipusAI JSON 与学习通 JSON 配置表单统一保存，修改后底部浮现「放弃 / 保存配置 / 保存并启动」，无冗余二次确认弹窗；保存前自动备份并保留未知字段。
- **多账号预设切换**：Autovisor、UnipusAI、学习通支持本地保存多套账号预设（保存在本机 `launcher/account-profiles.json`，不提交 Git），一键切换并支持密码明文显示/隐藏切换。
- UnipusAI 内置常用 AI 接口快捷预设（DeepSeek / 硅基流动 / OpenAI），并提供 `dump-text` 增量补抓与使用说明直达入口；domooc 支持一键清理残留 `parent.lock` 锁文件与随包 Firefox 网页登录。
- “探测启动路径”检查入口文件、发现改名目录，支持选择文件夹和记住路径；启动和账号设置会同步使用所选目录，探测不执行脚本。
- 原有秒表与闪电图标继续嵌入 EXE、窗口、侧栏与托盘；支持托盘驻留与窗口位置记忆。

## 项目来源

| 接入工具 | 原项目仓库或名称 |
| --- | --- |
| Autovisor | [CXRunfree/Autovisor](https://github.com/CXRunfree/Autovisor) |
| UnipusAI | [Zzj-klwgxdz/UnipusAI](https://github.com/Zzj-klwgxdz/UnipusAI) |
| 学习通刷课脚本 | [Mortal004/Xuexitong_shuake](https://github.com/Mortal004/Xuexitong_shuake) |
| domooc 本机版 | domooc |

本启动器负责本地工具的启动与配置管理，相关工具由原项目各自维护。完整整合包包含各工具的许可证与对应源码归档；学习通脚本仅限非商业用途。

## 获取与构建

发行包与版本说明见 [Releases](https://github.com/Takiyu0928/Course-Boost-Script-Pack/releases)。

v0.1.2 完整包已包含最新启动器、四工具、U 校园使用说明及增量补抓 CMD。已有旧完整包的用户，可下载 `TimeSaver-v0.1.2-launcher-update.zip`，先从托盘退出启动器，再解压到原根目录并合并覆盖。

用法见 [账号配置](docs/launcher/accounts.md)、[启动路径探测](docs/launcher/path-probe.md)、[UnipusAI 使用说明](docs/unipus/U校园使用说明.md)。补抓不解决服务端权限与限流问题。

需要 Windows x64、.NET Framework 4.8 及其 `Framework64` 编译器。本项目使用系统编译器构建，不需要 .NET SDK、Visual Studio 或 NuGet 包。

在仓库根目录执行：

```powershell
.\launcher\build.cmd
```

双击根目录生成的 `TimeSaver.exe`。构建同时保留 `launcher/build/TimeSaver.exe`。程序正在运行时先从托盘退出，再重新构建。

## 配置本地工具

Release 分为仅启动器包与 `full` 完整整合包。完整包已包含四个工具与干净配置；选择仅启动器包时，请自行准备对应工具，将文件夹放在同级目录：

```text
time-saver/
  TimeSaver.exe
  launcher/
  Autovisor-3.18.4-windows-amd64/
  UnipusAI-v3.6-windows-x86-64/
  domooc_free/
  xuexitong_shuake26.10/
```

启动器会显示缺失文件和环境依赖。domooc 本地题库模式另需 Node.js；手动使用其 Python 自动化程序时另需 Python。第三方工具的授权与运行要求由各自项目决定。

在各工具工作区直接编辑账号与常用设置，底部浮条点击“保存配置”或“保存并启动”；密码与密钥支持点击“显示 / 隐藏”切换，留空默认保留已存值，点右侧“清除”可删除。配置备份、账号预设、状态和日志位于本地 `launcher/` 下，已加入 `.gitignore`。

关闭窗口默认隐藏到托盘；从托盘菜单退出，或在左侧底部「启动器设置」中关闭“关闭窗口时最小化到系统托盘”。

## 测试

```powershell
.\launcher\test.cmd
```

最近验证共 398 项通过，包括核心 317 项和离屏界面 81 项。测试使用合成配置、可控辅助进程和离屏窗口。

测试覆盖参数转义、路径解析、进程所有权、INI/JSON 保存、密钥保留与清除、多账号预设、深浅主题持久化、UnipusAI 统一保存、domooc 锁文件清理、备份恢复、端口身份、日志脱敏，以及下拉框连续重建和改回原值。

## 当前限制

- 真实平台运行、AI 供应商连接及代理/TUN 兼容性需使用具体第三方工具另行验证。
- 学习通工具的 `start.exe` / `main.exe` 实际入口尚需人工确认，界面会提示。
- 启动器不提供第三方工具未公开的课程进度与暂停接口。
- 停止只作用于已记录的所属进程，不结束其浏览器等子进程。
- 修改后改回文件原值，仍可能显示未保存提示；显示和保存值一致。

图标由内置图像生成工具制作，提示词保存在 `launcher/assets/icon-v1/prompt.txt`。
