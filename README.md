# Time Saver · 网课工具启动器 & 懒人整合包

<p align="left">
  <img src="launcher/assets/icon-v1/time-saver-icon.png" width="84" alt="Time Saver icon">
</p>

**Time Saver** 是一个面向 Windows 的轻量级本地启动器，用于把几个主流开源/社区网课辅助工具整合到同一套干净、顺手的桌面界面里，解决多工具分散配置、手动改 INI/JSON 易出错、多账号难切换和进程难清理的问题。

> **声明与致谢**：本仓库仅开发与维护 **Time Saver 本地启动器** 及干净打包脚本，**所有网课平台的核心刷课、答题与自动化能力均归功于各原项目作者**。整合包完整保留各上游项目的许可证与对应版本源码归档，严格遵守原项目授权协议（包含非商业用途限制），不移除原作者署名或赞赏入口。如果你觉得工具好用，请务必前往下方原仓库点 Star、阅读原版文档并支持原作者；如任何原作者对收录有异议，欢迎提 Issue，我们将第一时间下架。

---

## 原项目来源与致谢

| 接入工具 | 适用平台 | 收录版本 | 原项目仓库与作者 | 授权与说明 |
| --- | --- | --- | --- | --- |
| **Autovisor** | 智慧树 | `3.18.4` | [CXRunfree/Autovisor](https://github.com/CXRunfree/Autovisor) | 随包附上游源码与许可证；完整保留原版配置项及赞赏码选项 |
| **UnipusAI** | U 校园 | `3.7` | [Zzj-klwgxdz/UnipusAI](https://github.com/Zzj-klwgxdz/UnipusAI) | 随包附上游源码与许可证；脚本本体问题请反馈至原仓库 |
| **学习通刷课脚本** | 超星学习通 | `26.11.29` | [Mortal004/Xuexitong_shuake](https://github.com/Mortal004/Xuexitong_shuake) | **仅限非商业用途**，严禁倒卖或商业分发；随包附许可证与源码 |
| **domooc 本机版** | 中国大学 MOOC | 本机化整合版 | domooc（社区原项目） | 使用随包独立 Firefox 网页登录，完整保留原版使用文档与说明 |

- 本项目**完全开源免费**，仅用于学习交流与个人本地环境管理，禁止任何形式的打包售卖或商业用途。
- 工具本身的功能适配、平台风控或账号登录问题由各自原项目决定，请优先查阅对应原仓库文档与 Issues。

---

## 启动器核心特点（v0.2.3）

- **原生轻量，开箱即用**：基于 Windows 内置 `.NET Framework 4.8` 原生 WPF 构建，**零第三方运行时依赖**，单文件秒开，并支持**深色 / 浅色主题一键切换**（自动持久化）。
- **无冗余打扰的双栏工作区**：左侧直观展示四工具状态点与全局「工具箱 / 启动器设置」，右侧顶部固定「启动 / 停止 / 目录 / 更多」操作栏，下方单页卡片直接编辑配置；修改后底部浮现 **「放弃 / 保存配置 / 保存并启动」**，告别反复切页签与繁琐的二次确认弹窗。
- **多账号预设一键切换**：Autovisor、UnipusAI、学习通均支持在本机保存多套账号预设（存储于本地 `launcher/account-profiles.json`，不随包分发、不入 Git），切换账号时自动清理旧会话与课程残留；密码与 API Key 支持 **显示 / 隐藏** 切换与一键清除。
- **贴合实际场景的效率增强**：
  - **Autovisor（智慧树）**：课程链接置顶必填（账号密码可留空扫码登录），内置 **「打开智慧树 ↗」** 与 **「从剪贴板粘贴」** 自动提取课程链接，启动前拦截空配置并自动保存启动，避免首次打开直接报错。
  - **UnipusAI（3.7）**：兼容 3.7 嵌套配置与 3.6 旧配置，账号与 AI 参数统一保存；启动与增量补抓前自动校验登录凭证防止无账号闪退；内置常用模型接口快捷预设（DeepSeek / 硅基流动 / OpenAI），切换接口时自动隔离旧 API Key；内置 `dump-text` **增量补抓缺失单元** 与使用说明直达入口。
  - **domooc 本机版**：可视化三模式卡片切换（默认推荐「浏览器 + 本地题库」）、一键打开随包 Firefox 网页登录、后台异步检测 8791 题库服务、**一键清理残留 `parent.lock` 锁文件**。
  - **学习通刷课（26.11.29）**：自动兼容 `xuexitong_shuake26.11.29` / `26.10` 目录与 `task/main.exe`（并修正工作目录），遇到需要管理员权限的 `start.exe` 自动通过 UAC 提权启动，启动前自动修复损坏配置，内置启动路径探测。
- **无损配置与安全边界**：
  - 每次写入 INI / JSON 前自动备份（每个工具保留最近 30 份），可在「工具箱」一键恢复；原文件注释、键顺序与未知字段原样保留。
  - 支持可选**连同子进程树一并停止**（解决 PyInstaller 壳进程关不干净的问题），同时严格校验进程归属，绝不误杀非启动器启动的外部实例。
  - 日志自动脱敏（屏蔽密码、API Key、Token、Cookie 等），本地状态文件与日志均不落盘明文凭证。
  - 支持最小化到系统托盘与窗口尺寸位置记忆，也可通过 `launcher/tools.json` 自行扩展外部工具。

---

## 下载与快速开始

前往 [Releases](https://github.com/Takiyu0928/Course-Boost-Script-Pack/releases) 获取最新 **v0.2.3** 发行包：

1. **首次使用（推荐）**：下载 `Course-Boost-Script-Pack-v0.2.3-windows-x64-full.zip`，解压后直接双击根目录 `TimeSaver.exe`。
   - 完整包已内置最新启动器、四个工具（含 UnipusAI `3.7`、学习通 `26.11.29`）的干净初始配置、U 校园使用说明、增量补抓脚本，以及各上游项目的许可证与源码归档。
2. **老用户升级启动器**：已有完整整合包的用户只需下载 `TimeSaver-v0.2.3-launcher-update.zip`，先从系统托盘退出旧版启动器，再解压到原整合包根目录覆盖即可（不会覆盖你的账号与工具配置）。
3. **仅用启动器**：若你已自行从原仓库下载了对应工具，将各工具文件夹放在 `TimeSaver.exe` 同级目录（或点击启动器内的「探测启动路径」指定目录）：

```text
time-saver/
  TimeSaver.exe
  launcher/
  Autovisor-3.18.4-windows-amd64/
  UnipusAI-v3.7-windows-amd64/
  domooc_free/
  xuexitong_shuake26.11.29/
```

> 环境提示：运行启动器需 Windows x64 + 系统内置 .NET Framework 4.8；使用 domooc 本地题库模式需本机安装 Node.js，手动运行其 Python 自动化脚本时另需 Python。更多细则见 [账号配置说明](docs/launcher/accounts.md)、[路径探测说明](docs/launcher/path-probe.md)、[U 校园使用说明](docs/unipus/U校园使用说明.md)。

---

## 本地构建与测试

无需安装 Visual Studio、.NET SDK 或任何 NuGet 包，直接调用 Windows 系统自带的 `.NET Framework 4.8`（`Framework64`）编译器：

```powershell
# 构建启动器（产物输出到根目录 TimeSaver.exe 及 launcher/build/TimeSaver.exe）
.\launcher\build.cmd

# 运行全部单元测试与离屏界面测试
.\launcher\test.cmd
```

当前版本已通过 **450 项自动化测试**（核心与安全逻辑 **369 项** + 离屏界面与草稿回归 **81 项**），覆盖参数安全转义、路径解析与探测、进程归属与管理员提权/进程树停止、INI/JSON 无损读写、多账号预设、深浅主题持久化、Autovisor 链接提取与开箱预检、UnipusAI 3.7/3.6 统一保存与凭证预检、学习通配置自动修复、domooc 锁清理、备份恢复、端口身份识别与日志脱敏。

> 若重新构建时 `TimeSaver.exe` 正在运行，请先从系统托盘退出。

---

## 注意事项

- 本启动器仅管理本地进程启动、停止与配置文件读写，**不代替第三方工具刷课或读取课程进度**，真实运行状态请以各工具自身窗口及平台页面为准。
- 账号密码、API Key、多账号预设及配置备份均仅保存在你的本机目录（已列入 `.gitignore`），**请勿将个人配置目录或备份文件夹直接打包分享给他人**。
- 真实平台登录、AI 供应商网络连通性及代理/TUN 环境兼容性请结合对应原工具自行验证。

---

<details>
<summary>图标与资源说明</summary>

应用图标（书页化作秒表）嵌入于 `TimeSaver.exe`、窗口、侧栏与系统托盘，源文件位于 `launcher/assets/icon-v1/`。

</details>
