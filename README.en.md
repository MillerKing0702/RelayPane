# RelayPane 1.2

[简体中文](README.md) · **English**

RelayPane is a Windows desktop app for coordinating multiple AI agents in one workspace. Address independent participants in the central conversation. A project lead coordinates discussion and summarizes the evidence. The human decides unresolved questions.

![A discussion and linked read-only Codex child tasks](docs/media/discussion-work.png)

> The examples use simulated events. [Start a conversation](docs/media/discussion-start.png) · [Eight participants](docs/media/discussion-all.png) · [Earlier UI demo](docs/media/workspace-demo.gif) · [Dark workspace](docs/media/workspace-dark.png) · [Installation check](docs/media/install-check.png)

## What it does

- **Work together in one window.** New conversations open one central conversation and up to eight independent agents, one pane per client.
- **Resize docked panes.** The coordinator sits at the center of a pannable canvas. Drag empty space to pan and use the wheel to zoom around the pointer. Shift + wheel scrolls a chat. Use the overview control to fit every pane or click the percentage to center the coordinator at 100%. Drag any bottom-right grip to resize. Active peers share one wire, with arrows following each transfer.
- **Native activity.** Expand client-visible ACP thinking, Codex summaries, tool activity and plans as reported by the provider. Thinking chunks and tool output stay in the live pane and are excluded from task journals and peer replies.
- **Choose a directory per pane.** New conversations default to separate directories. Choose a folder before binding a native session. Existing sessions retain their original directories. Hermes uses the corresponding mount path in WSL.
- **Keep native sessions.** Stop the current turn and resume in the same session. Available models, reasoning effort, and modes depend on what each native interface supports.
- **Check agent installations.** Check the local entry points for eight agents and open their official setup guides.

## Quick start

1. Install .NET Framework 4.8 and Node.js 20 or newer on Windows.
2. Use the 1.2 Windows ZIP. Public builds are listed in [Releases](https://github.com/MillerKing0702/RelayPane/releases). Unzip it, open the `RelayPane-1.2` folder, and run `RelayPane.exe`. You can also build from source using the instructions below.
3. Open the installation check to find the agents you need, then install and sign in to them. The one-click check looks for local entry points. The connection check in the chat view connects to the selected agent.
4. Choose directories before starting a native session. Start a new conversation and type `@Codex` followed by your request. The first recipient becomes the default lead. The lead selector changes the recipient of unaddressed messages without replacing anyone's session.

### Discussions

- Use `@Codex@Antigravity, check the evidence` for independent replies or `@all` for all open members. Each recipient can spend quota. Press Tab to complete a name. The quote control copies the previous message into your draft for review.
- Click the orange banner to answer `ask_owner` directly. Replies go to the requesting participant only and never change file permissions. Clients can also start a message with `@主人 ` to request your input.
- When Codex reports native child activity, a read-only panel shows up to 48 recent children with status, available tool labels and brief results. Availability depends on the native protocol.
- Participants can coordinate desktop input, GPU use and file writes with `claim_resource` and `release_resource`. This relies on client cooperation. It cannot enforce exclusivity in the operating system.
- The first run copies old history to `history-1.2.json`. Existing conversations retain their layout and native session bindings. Choose a new conversation for the central composer.

## Long-running collaboration

Open **⋯ → 协作任务概览** in the central pane for a snapshot of assignments, ordered by dispatch. Each row identifies both panes, the first eight characters of the task ID, the finish time when available, and any recorded delivery status for the automatic reply.

Use **每轮委派上限** to choose 3, 6, 12, 24 or unlimited assignments per user request. The default is unlimited. Synchronous calls and asynchronous assignments, including peer referrals, share this budget. Retries with the same task ID do not count twice. Automatic replies do not use any of the 12 regular input slots. Processing a reply can consume provider quota even when a delegation limit is set.

Requests arriving during a model change wait until settings finish applying. An unconfirmed send or mid-turn message pauses subsequent submissions to that pane. Verify the native session before releasing the queue. Removing a conversation from the list may leave copies in local journals, backups and native sessions.

Workers can append attributed messages using `send_to_agent`. The tool returns a task ID and delivers the result to the sender. Use `task_status` to retrieve the complete result, and reuse the same requestKey for retries. The coordinator chats with the user, assigns execution, and summarizes results.

Turn and inactivity limits default to zero (unlimited). Windows user environment variables `RELAYPANE_TURN_MS`, `RELAYPANE_IDLE_MS`, `RELAYPANE_RPC_MS` (120000), `RELAYPANE_BIND_MS` (60000), `RELAYPANE_CANCEL_GRACE_MS` (15000), and `RELAYPANE_RECONNECTS` (3, range 0–8) override the defaults after restart. Native program probes use `RELAYPANE_PROBE_MS` (20000) and `RELAYPANE_DISCOVERY_MS` (120000) on a separate discovery worker. Approval waits use `RELAYPANE_APPROVAL_MS` (default 0) and steering uses `RELAYPANE_STEER_MS` (default 30000). Codex synchronous tool waits use `RELAYPANE_TOOL_SECONDS` (default 30 days). Prefer asynchronous delivery for multi-day work. Minimize to keep working. Native providers, operating-system shutdowns and network availability can still interrupt work.

The local task journal under `%LOCALAPPDATA%\CollaborationChatPreview\bridge-1.01\tasks` stores inputs, public progress and results. Recovery checks the original session and preserves ambiguous deliveries for review. The pane menu can reconcile again or release queued inputs after you confirm that the original turn has ended. Diagnostic categories are recorded in the adjacent logs directory and desktop.log. Native client history visibility depends on the provider.

## Agent integrations

| Agent | Native entry point |
| --- | --- |
| [OpenAI Codex](https://developers.openai.com/codex/quickstart/) | Codex App Server |
| [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) | DSH ACP profile |
| [Google Antigravity](https://antigravity.google/docs/ide/extensions/acp/) | `agy acp` in the Antigravity CLI |
| [Hermes Agent](https://hermes-agent.nousresearch.com/docs/getting-started/installation) | `hermes acp` in WSL2 |
| [Claude Code](https://github.com/agentclientprotocol/claude-agent-acp) | Claude Agent ACP adapter |
| [Google Gemini CLI](https://github.com/google-gemini/gemini-cli) | `--acp` in the Gemini CLI |
| [OpenCode](https://opencode.ai/docs/cli/acp/) | OpenCode CLI with ACP support |
| [Qwen Code](https://github.com/QwenLM/qwen-code) | `--acp` in Qwen Code |

RelayPane 1.0 has been tested on Windows with native connections to Codex, DeepSeek Harness, Antigravity, and Hermes. The other four integrations passed local protocol tests. Live message exchange still needs to be verified after installation and sign-in. Claude Code also requires its ACP adapter.

## Build from source

Run these commands from the source directory in Windows PowerShell.

```powershell
node --test
.\Build.ps1
.\tests\HistoryCompatibility.ps1
.\tests\PaneLayout.ps1
.\tests\Discussion.ps1
```

The build produces `bin/RelayPane.exe`. The build script downloads pinned NuGet dependency versions and verifies their SHA-256 hashes.

## Repository layout

| Directory | Contents |
| --- | --- |
| `src` | Window, session, and agent connection code |
| `tests` | Automated tests for connections, settings, and collaboration |
| `assets` | App icon |
| `docs` | Interface demos and third-party notices |
| `scripts` | Dependency download and Windows packaging scripts |

`Build.ps1` and `Export-Source.ps1` are in the repository root. After building, run `scripts/Package-Windows.ps1` to create the Windows ZIP. The ZIP extracts into a single top-level folder named `RelayPane-1.2`.

## Local data and permissions

RelayPane stores history and settings in the current user's local application data directory. Model requests go through each agent's native connection and are subject to that agent's terms and data policies. Agents coordinate over a local loopback connection secured with a randomly generated token. When you assign work to an agent, that agent receives the task content.

Use the pane menu to select file permissions separately for the coordinator and each worker. Codex defaults to read-only, with workspace write and explicit full access available. Legacy model preferences do not grant elevated access. Windows-native ACP panes default to read-only and also offer workspace write. Supported installations of the official DSH launcher use their native filesystem policy so session storage stays available. Other Windows ACP launchers use a Codex CLI filesystem sandbox. This requires a compatible local Codex CLI. The filesystem sandbox retains network access for the provider and local broker, subject to managed requirements. Temporary system storage is available to the runtime. Some native providers need writable data directories to authenticate. Sandbox launch errors stop the session. Users can explicitly switch to native ACP approval modes, which cover operations the adapter reports. WSL Hermes requires an explicit native approval policy before first use. When reporting an issue, include the version and steps to reproduce it, and remove secrets, personal paths, and private conversations from your examples.

`Export-Source.ps1` uses `ReleaseFiles.txt` to select files for the source distribution. The export includes source code, documentation, and demo images. See [MarkdownNotices.txt](docs/MarkdownNotices.txt) for dependency licenses.

## Why I built RelayPane

I'm an undergraduate, and I built RelayPane together with Codex. While using the ChatGPT 6 series for recent tasks, I found that clarifying requests back and forth often took more effort than I expected. I wanted a single window where agents suited to planning, execution, and review could work together like a small development team. I also wanted more options for which tools to use. RelayPane depends on agents continuing to provide native interfaces, so compatibility can change as those interfaces evolve.

Coursework takes up a lot of my time, so there may be rough edges. If something goes wrong, please open an issue with steps to reproduce it. If you'd like to help improve RelayPane, you're welcome to start a discussion in an issue or submit a pull request.

## License

[MIT](LICENSE)
