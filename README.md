# RelayPane 1.1

**简体中文** · [English](README.en.md)

一个 Windows 桌面应用，让多个 AI Agent 在同一个工作区里分工。你选一个主 Agent，由它分派工作和汇总结果，也可以随时点名让某个辅助 Agent 接手。

![主对话派发任务，两个子 Agent 直接通信](docs/media/workspace-1.1.png)

> 图中为 1.1 示例对话。[八个子 Agent 的全景](docs/media/workspace-1.1-overview.png) · [旧版界面演示](docs/media/workspace-demo.gif) · [深色工作区](docs/media/workspace-dark.png) · [安装检测](docs/media/install-check.png)

## 能做什么

- **同屏协作。** 一个主对话可同时打开全部八种子 Agent。主对话和同名子面板各用自己的会话。青绿色连线显示主辅协作，紫色连线显示子 Agent 之间的通信，箭头沿线指示派发和回信方向。
- **调整面板。** 主框居中，最多八个子框围绕主框排列。空白处按住左键拖动画布，滚轮以指针为中心缩放，Shift + 滚轮可翻阅框内历史。右下角「全景」显示所有面板，点击百分比以原尺寸回到主框。拖各框右下角调整宽高，标题栏可换位。
- **原生活动。** 各面板沿用所选原生后端。折叠区展示实际收到的思考片段（ACP）、思考摘要（Codex）、计划、工具名称和状态。仅在接口提供时显示；思考片段和原始工具输出仅供当前窗口查看，不写入本地任务日志或发给其他 Agent。
- **独立工作目录。** 可在「项目」或面板菜单里为每个 Agent 选择原生工作目录。新对话默认按面板分目录，已有会话继续使用原目录。Hermes 在 WSL 中使用对应的挂载路径。
- **保留原生会话。** 停止当前轮后可以在原会话继续。模型、思考强度和模式按原生接口支持情况显示。
- **检测安装。** 一次检查八种 Agent 的本机入口，并打开各自的官方教程。

## 快速上手

1. 在 Windows 上准备 .NET Framework 4.8 和 Node.js 20 或更新版本。
2. 使用 1.1 Windows ZIP（公开版本见 [Releases](https://github.com/MillerKing0702/RelayPane/releases)），解压后打开 `RelayPane-1.1` 文件夹，运行 `RelayPane.exe`。也可以按下文从源码构建。
3. 打开「安装检测」，安装并登录你需要的 Agent。「一键检测」检查本机入口，聊天页的连接检测会与所选 Agent 握手。
4. 新建对话，选主 Agent 和辅助 Agent，在「项目」选择工作目录。可以直接聊天，也可以用 `@Agent名称` 点名派发。

## 长任务和恢复

主对话负责沟通、派发和汇总。子 Agent 可用 `send_to_agent` 互相追加有署名的消息。它立即返回任务编号，结果会追加到发起面板；`task_status` 可按编号读回完整结果。短咨询仍可使用 `ask_agent`。同一发送重试时沿用同一 requestKey。

默认没有回合总时限或静默时限。窗口最小化时继续运行。电源、网络、原生进程和服务商仍影响任务能否完成。连接失败后使用原会话核对；已提交且无法核实的任务显示待确认。可以在面板菜单重新核对；本人确认原回合已结束后，可放行尚未提交的排队消息。原生应用是否在历史列表显示 ACP 会话由对应客户端决定。

可通过 Windows 用户环境变量调整策略，重开 RelayPane 生效。`RELAYPANE_TURN_MS` 和 `RELAYPANE_IDLE_MS` 默认 0（无限），`RELAYPANE_RPC_MS` 默认 120000，`RELAYPANE_BIND_MS` 默认 60000，`RELAYPANE_CANCEL_GRACE_MS` 默认 15000，`RELAYPANE_RECONNECTS` 默认 3（0–8）。`RELAYPANE_APPROVAL_MS` 默认 0，审批可一直等待用户决定；`RELAYPANE_STEER_MS` 默认 30000。程序路径探测和安装扫描可分别设置 `RELAYPANE_PROBE_MS`（20000）和 `RELAYPANE_DISCOVERY_MS`（120000）。短 RPC 的时限仅用于握手及协议响应。Codex 的同步工具等待可用 `RELAYPANE_TOOL_SECONDS` 设置（默认 30 天），跨天委派优先使用立即返回的 `send_to_agent`。

任务输入、公开进展和结果存于本机 `%LOCALAPPDATA%\CollaborationChatPreview\bridge-1.01\tasks`，按任务原子保存。连接诊断位于同级 `logs` 目录和 `desktop.log`，记录分类、退出码和关联编号。保留这些本地文件，才能在重启后恢复。

## Agent 接入

| Agent | 原生入口 |
| --- | --- |
| [OpenAI Codex](https://developers.openai.com/codex/quickstart/) | Codex App Server |
| [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) | DSH ACP profile |
| [Google Antigravity](https://antigravity.google/docs/ide/extensions/acp/) | Antigravity CLI 的 `agy acp` |
| [Hermes Agent](https://hermes-agent.nousresearch.com/docs/getting-started/installation) | WSL2 中的 `hermes acp` |
| [Claude Code](https://github.com/agentclientprotocol/claude-agent-acp) | Claude Agent ACP 适配器 |
| [Google Gemini CLI](https://github.com/google-gemini/gemini-cli) | Gemini CLI 的 `--acp` |
| [OpenCode](https://opencode.ai/docs/cli/acp/) | 支持 ACP 的 OpenCode CLI |
| [Qwen Code](https://github.com/QwenLM/qwen-code) | Qwen Code 的 `--acp` |

1.0 已在 Windows 对 Codex、DSH、Antigravity 和 Hermes 做过原生连接验证。其余四项完成了本地协议测试，仍需在安装并登录后验证实际收发。Claude Code 还需要对应的 ACP 适配器。

## 从源码构建

在 Windows PowerShell 里进入源码目录，运行：

```powershell
node --test
.\Build.ps1
.\tests\HistoryCompatibility.ps1
.\tests\PaneLayout.ps1
```

产物为 `bin/RelayPane.exe`。构建脚本获取固定版本的 NuGet 依赖，并校验 SHA-256。

## 仓库结构

| 目录 | 用途 |
| --- | --- |
| src | 窗口、会话和 Agent 连接代码 |
| tests | 连接、设置和协作的自动化测试 |
| assets | 应用图标 |
| docs | 界面演示和第三方许可 |
| scripts | 依赖下载与 Windows 打包脚本 |

Build.ps1 和 Export-Source.ps1 保留在根目录。构建完成后，运行 scripts/Package-Windows.ps1 可以生成 Windows ZIP。解压时只会创建一个 RelayPane-1.1 顶层文件夹。

## 本机数据与权限

RelayPane 在当前用户的本机应用数据目录保存历史和设置。模型请求通过各 Agent 的原生连接发送，请按各自的服务条款和数据政策使用。Agent 之间通过带随机令牌的本机回环连接协作；交给另一个 Agent 的任务内容会由该 Agent 处理。

每个主、子面板都可在「⋯ → 文件权限」独立设置。Codex 默认只读；需要写文件时可选工作目录可写或显式允许完全访问。旧版模型偏好内保存的高权限不会自动生效。

Windows 原生 ACP 默认只读，也可选择工作目录可写。官方 DSH 安装使用其自身支持的文件权限预设，以保留原生会话存储。其他 Windows ACP 入口使用文件沙箱。沙箱需要本机支持 `codex sandbox -P` 的 Codex CLI；沙箱保留原生模型与本机协作所需的网络连接，并遵守本机管理策略。系统临时区用于运行时缓存；部分原生软件需要写入自身数据目录，受限时可能无法登录或启动。失败会显示错误。可在面板里显式切换到原生 ACP 逐次询问、拒绝授权或信任模式。原生审批只覆盖适配器主动请求授权的操作。Hermes 在 WSL 内运行，首次使用需选择原生审批策略。反馈问题时，可以提供版本和复现步骤，并把密钥、个人路径与私人对话从示例里删掉。

`Export-Source.ps1` 按 `ReleaseFiles.txt` 导出发布源码。发布目录包含源码、文档和演示图，依赖许可见 [MarkdownNotices.txt](docs/MarkdownNotices.txt)。

## 为什么做这个项目

我是本科生，RelayPane 由我与 Codex 共同完成。最近用 ChatGPT 6 系列处理一些任务时，我发现来回澄清经常比预想中更费力。我想把擅长规划、执行和复核的 Agent 放到一个窗口里，像小型研发团队一样分工，也给自己多留一些工具选择。这个想法依赖各 Agent 继续提供原生接口，今后的兼容性也会随上游变化。

平时课业占用不少时间，项目难免有疏漏。遇到问题，欢迎在仓库的 **Issues** 说明复现过程；想一起改进，也欢迎先开 Issue 讨论，或提交 **Pull Request**。

## 许可证

[MIT](LICENSE)
