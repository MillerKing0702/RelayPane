using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace CollaborationChatPreview
{
    internal sealed partial class ChatWindow
    {
        private readonly Dictionary<AgentKind, string> liveTurns = new Dictionary<AgentKind, string>();
        private readonly HashSet<AgentKind> pendingFollowups = new HashSet<AgentKind>();
        private readonly HashSet<AgentKind> pendingConnections = new HashSet<AgentKind>();
        private readonly Dictionary<AgentKind, ConnectionResult> connectionResults = new Dictionary<AgentKind, ConnectionResult>();
        private LiveBridge bridge;
        private Connections connections;
        private Button connectButton;
        private string connectionRun;
        private int reconnects;
        private int missedPongs;
        private bool connectNeeded;
        private bool shuttingDown;
        private bool exitAfterStop;
        private bool stopRecorded;
        private System.Windows.Threading.DispatcherTimer monitor;
        private DateTime retryAfter;
        private static readonly int MaxReconnects = ReadReconnects();

        private static int ReadReconnects()
        {
            int value;
            return int.TryParse(Environment.GetEnvironmentVariable("RELAYPANE_RECONNECTS"), out value)
                ? Math.Max(0, Math.Min(8, value)) : 3;
        }

        private void RecoverBridge()
        {
            if (workspace == null || BridgeLead == AgentKind.None || shuttingDown) return;
            var settings = BridgeSettings();
            if (workspace.StopOnReconnect) { bridge.Send(new { type = "stopWorkspace", workspace = settings }); return; }
            bridge.Send(new { type = "recover", workspace = settings });
            foreach (ChatPane pane in visiblePanes.Where(p => p.Outbox != null))
                foreach (var entry in pane.Outbox.ToArray())
                    bridge.Send(new { type = "send", workspace = settings, agent = pane.Agent.ToString(), id = entry.Id, text = entry.Text, target = entry.Target, group = entry.Group, recipients=entry.Recipients });
        }

        private void MonitorBridge()
        {
            if (shuttingDown || workspace == null || BridgeLead == AgentKind.None) return;
            try
            {
                if (bridge.IsRunning)
                {
                    if (++missedPongs >= 5) { missedPongs = 0; bridge.Reset(); return; }
                    bridge.Send(new { type = "ping" });
                }
                else if (connectNeeded && reconnects < MaxReconnects && DateTime.UtcNow >= retryAfter)
                {
                    reconnects++;
                    SetStatus("正在重新连接本机桥接 · " + reconnects + "/" + MaxReconnects);
                    retryAfter = DateTime.UtcNow.AddSeconds(Math.Min(60, Math.Pow(2, reconnects)));
                    RecoverBridge();
                }
            }
            catch (Exception error) { if (!IsBridgeError(error)) throw; SetStatus(error.Message); }
        }

        private void RestorePending()
        {
            if (BridgeLead == AgentKind.None) return;
            string ledger = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CollaborationChatPreview", "bridge-1.01", "tasks", workspace.Id);
            if (!workspace.StopOnReconnect && !Directory.Exists(ledger) && !workspace.Panes.Any(p => p.Outbox != null && p.Outbox.Count > 0)) return;
            connectNeeded = true;
            try { RecoverBridge(); }
            catch (Exception error) { if (!IsBridgeError(error)) throw; SetStatus(error.Message); }
        }

        private sealed class ConnectionResult
        {
            public bool Success;
            public bool Missing;
            public string Details;
        }

        private void InitializeLive()
        {
            bridge = new LiveBridge(Dispatcher, BridgeEvent);
            connections = new Connections();
            Panel.SetZIndex(connections, -1);
            stage.Children.Add(connections);
            Element<Button>("ProjectButton").Click += (sender, args) => ShowProjectMenu();
            Element<Button>("QuestionBanner").Click += (sender,args) => AnswerOwner();
            connectButton = Element<Button>("ConnectButton");
            connectButton.Click += (sender, args) => ConnectAgents();
            Element<Button>("AgentInventoryButton").Click += (sender, args) => ShowAgentInventory();
            monitor = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            monitor.Tick += (sender, args) => MonitorBridge();
            monitor.Start();
            Closing += ConfirmClose;
            Closed += (sender, args) => { shuttingDown = true; monitor.Stop(); bridge.Dispose(); connections.Dispose(); };
        }

        private void ConfirmClose(object sender, CancelEventArgs args)
        {
            if (stopRecorded || (liveTurns.Count == 0 && pendingFollowups.Count == 0 && !workspace.Panes.Any(p => p.Outbox != null && p.Outbox.Count > 0))) return;
            if (!SurfaceDialog.Confirm(this, "任务正在运行", "可以最小化窗口，让任务继续在后台运行。", null,
                "停止并退出", "后台继续"))
            {
                args.Cancel = true;
                WindowState = WindowState.Minimized;
                return;
            }
            args.Cancel = true;
            workspace.StopOnReconnect = true;
            if (!Persist()) return;
            exitAfterStop = true;
            connectNeeded = true;
            try { RecoverBridge(); }
            catch (Exception error) { if (!IsBridgeError(error)) throw; SetStatus("停止请求已保存，等待桥接确认。"); }
        }

        private void SetStatus(string text)
        {
            status.Text = text;
            status.ToolTip = text;
        }

        private void RestoreConnections()
        {
            connectionResults.Clear();
            connections.Reset();
            if (workspace.Exchanges == null) workspace.Exchanges = new List<CollaborationExchange>();
            foreach (CollaborationExchange item in workspace.Exchanges)
            {
                if (item.Status == "returning") item.Status = "completed";
                if (item.Status == "sending" || item.Status == "running") item.Status = "interrupted";
            }
            foreach (var p in workspace.Panes.Where(p => p.Children != null))
                foreach (var child in p.Children.Where(c => c.Active)) child.Phase = "unknown";
            SetStatus(workspace.ProjectDirectory == null ? "本机连接" : "项目 · " + workspace.ProjectDirectory);
        }

        private CollaborationExchange LastExchange(AgentKind agent)
        {
            return workspace.Exchanges.LastOrDefault(item => item.Target == agent);
        }

        private void UpdateActivity(AgentKind agent)
        {
            PaneView pane = FindPane(agent);
            if (pane == null) return;
            CollaborationExchange recent = LastExchange(agent);
            string state = recent == null ? null : recent.Status;
            if (pane.Data.UncertainRuns != null && pane.Data.UncertainRuns.Count != 0) pane.SetActivity("等待核对", "AttentionBrush");
            else if (liveTurns.ContainsKey(agent) || state == "sending" || state == "running") pane.SetActivity("处理中", "TransferBrush");
            else if (pendingConnections.Contains(agent)) pane.SetActivity("检测中", "TransferBrush");
            else if (connectionResults.ContainsKey(agent))
            {
                ConnectionResult result = connectionResults[agent];
                pane.SetActivity(result.Success ? "已连接" : result.Missing ? "未安装" : "检测失败",
                    result.Success ? "CompleteBrush" : "AttentionBrush", result.Details);
            }
            else if (state == "completed") pane.SetActivity("已完成", "CompleteBrush");
            else if (state == "interrupted" || state == "unknown") pane.SetActivity("等待核对", "AttentionBrush");
            else if (state == "failed" || state == "cancelled") pane.SetActivity(state == "failed" ? "失败" : "已停止", "AttentionBrush");
            else if (state == "returning") pane.SetActivity("回信中", "TransferBrush");
            else pane.SetActivity(null, "MutedBrush");
        }

        private PaneView FindPane(AgentKind agent)
        {
            ChatPane data = workspace.Panes.FirstOrDefault(pane => pane.Agent == agent);
            PaneView view;
            return data != null && views.TryGetValue(data, out view) ? view : null;
        }

        private void UpdateConnectButton()
        {
            RefreshHub();
            connectButton.IsEnabled = BridgeLead != AgentKind.None && connectionRun == null && liveTurns.Count == 0
                && pendingFollowups.Count == 0 && pendingAgentSettings.Count == 0;
            connectButton.Content = connectionRun != null ? "检测中…" : connectionResults.Count == 0 ? "一键连接" : "检测连接";
            connectButton.ToolTip = BridgeLead == AgentKind.None ? "先选择主 Agent" :
                connectionResults.Count == 0 ? "连接已打开的 Agent，不发送消息" : ConnectionSummary();
        }

        private string ConnectionSummary()
        {
            return string.Join("\n", connectionResults.OrderBy(item => item.Key).Select(item =>
                PaneView.AgentName(item.Key) + " · " + item.Value.Details));
        }

        private void ConnectAgents()
        {
            if (!connectButton.IsEnabled) return;
            connectionRun = Guid.NewGuid().ToString("N");
            connectionResults.Clear();
            foreach (ChatPane pane in visiblePanes.Where(p => !p.Hub)) pendingConnections.Add(pane.Agent);
            foreach (AgentKind agent in pendingConnections) {
                UpdateActivity(agent);
                if (agent != MainPane.Agent) connections.Set(agent, "connecting", MainPane.Agent);
            }
            addButton.IsEnabled = false;
            UpdateConnectButton();
            SetStatus("正在检测已打开的 Agent · 不发送消息");
            try { bridge.Send(new { type = "connect", id = connectionRun, workspace = BridgeSettings() }); }
            catch (Exception error)
            {
                if (!IsBridgeError(error)) throw;
                FailPendingConnectionChecks(error.Message);
            }
        }

        private void SaveConnectionResult(AgentKind agent, bool success, string details, bool missing = false)
        {
            if (!pendingConnections.Remove(agent)) return;
            if (agent != MainPane.Agent) connections.Set(agent, success ? "completed" : "failed", MainPane.Agent);
            connectionResults[agent] = new ConnectionResult { Success = success, Details = details, Missing = missing };
            UpdateActivity(agent);
            if (pendingConnections.Count != 0) return;

            connectionRun = null;
            addButton.IsEnabled = (MainPane.Hub || MainPane.Agent != AgentKind.None) && visiblePanes.Count < PaneLimit;
            UpdateConnectButton();
            SetStatus(string.Format("连接检测完成 · {0}/{1} 已连接", connectionResults.Values.Count(result => result.Success), connectionResults.Count));
            status.ToolTip = ConnectionSummary();
        }

        private void FailPendingConnectionChecks(string error)
        {
            foreach (AgentKind agent in pendingConnections.ToArray()) SaveConnectionResult(agent, false, error);
        }

        private void ShowProjectMenu()
        {
            var anchor = Element<Button>("ProjectButton");
            var menu = CreateMenu(anchor);
            menu.Tag = SurfaceMenus.Heading("项目目录", workspace.ProjectDirectory ?? "默认使用独立工作目录");
            bool changeable = liveTurns.Count == 0 && pendingAgentSettings.Count == 0 && connectionRun == null && workspace.Panes.All(pane => string.IsNullOrEmpty(pane.SessionId));
            if (changeable)
            {
                AddMenuItem(menu, "为未单独设置的面板选择共用目录…", ChooseProjectDirectory);
                if (workspace.ProjectDirectory != null) AddMenuItem(menu, "恢复默认目录", () => SetProjectDirectory(null));
            }
            else menu.Items.Add(new MenuItem { Header = "已绑定会话使用原目录", IsEnabled = false });
            menu.Items.Add(new Separator());
            foreach (var pane in visiblePanes.Where(p => p.Agent != AgentKind.None)) AddPaneDirectoryMenu(menu, pane);
            menu.IsOpen = true;
        }

        private string PaneDirectory(ChatPane pane)
        {
            if (!string.IsNullOrEmpty(pane.Directory)) return pane.Directory;
            string root = DirectoryForTurn();
            if (!workspace.SeparateDirectories || workspace.ProjectDirectory != null) return root;
            string directory = Path.Combine(root, pane.IsMain ? "main" : pane.Agent.ToString());
            Directory.CreateDirectory(directory);
            return directory;
        }

        private void AddPaneDirectoryMenu(ContextMenu menu, ChatPane pane)
        {
            var item = new MenuItem { Header = PaneView.AgentName(pane.Agent) + " · 选择工作目录…",
                ToolTip = PaneDirectory(pane), IsEnabled = string.IsNullOrEmpty(pane.SessionId) && connectionRun == null &&
                !liveTurns.ContainsKey(pane.Agent) && !pendingAgentSettings.ContainsKey(pane.Agent) };
            item.Click += (sender, args) =>
            {
                using (var picker = new Forms.FolderBrowserDialog { Description = item.Header.ToString(), SelectedPath = PaneDirectory(pane) })
                {
                    if (picker.ShowDialog() != Forms.DialogResult.OK) return;
                    pane.Directory = picker.SelectedPath;
                    connectionResults.Remove(pane.Agent);
                    RememberWorkspace();
                    SyncVisibleAgents();
                    SetStatus(PaneView.AgentName(pane.Agent) + " · " + pane.Directory);
                }
            };
            menu.Items.Add(item);
        }

        private void ChooseProjectDirectory()
        {
            using (var picker = new Forms.FolderBrowserDialog { Description = "选择这次对话使用的项目目录", ShowNewFolderButton = false })
            {
                if (workspace.ProjectDirectory != null) picker.SelectedPath = workspace.ProjectDirectory;
                if (picker.ShowDialog() == Forms.DialogResult.OK) SetProjectDirectory(picker.SelectedPath);
            }
        }

        private void SetProjectDirectory(string directory)
        {
            workspace.ProjectDirectory = directory;
            connectionResults.Clear();
            foreach (ChatPane pane in visiblePanes) UpdateActivity(pane.Agent);
            UpdateConnectButton();
            SetStatus(directory == null ? "本机连接" : "项目 · " + directory);
            RememberWorkspace();
        }

        private string DirectoryForTurn()
        {
            if (workspace.ProjectDirectory != null) return workspace.ProjectDirectory;
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CollaborationChatPreview", "workspaces", workspace.Id);
            Directory.CreateDirectory(directory);
            return directory;
        }

        private void SendLive(PaneView pane, string original)
        {
            if (connectionRun != null) { SetStatus("连接检测正在进行，请稍等。"); return; }
            if (MainPane.Hub) { SendDiscussion(pane, original); return; }
            AgentKind agent = pane.Data.Agent;
            AgentKind target = AgentKind.None;
            string text = original;
            if (original[0] == '@')
            {
                int end;
                target = AgentCatalog.MentionedAgent(original, out end);
                if (target == MainPane.Agent && visiblePanes.Any(p => p.Agent == AgentCatalog.Peer(target)) && agent != AgentCatalog.Peer(target))
                    target = AgentCatalog.Peer(target);
                if (target == agent) target = AgentKind.None;
                if (target != AgentKind.None)
                {
                    int payload = end + 1;
                    if (end < original.Length && original[end] == '\r' && payload < original.Length && original[payload] == '\n') payload++;
                    text = end >= original.Length ? "" : original.Substring(payload);
                    if (!visiblePanes.Any(item => item.Agent == target) || string.IsNullOrWhiteSpace(text))
                    { SetStatus("请打开目标聊天框，并在 Agent 名称后输入要发的内容。"); return; }
                }
            }
            AgentKind receiver = target == AgentKind.None ? agent : target;
            if (pendingAgentSettings.ContainsKey(receiver)) { SetStatus("正在切换这个 Agent 的设置，请稍等。"); return; }
            bool followingUp = liveTurns.ContainsKey(receiver) || pendingFollowups.Contains(receiver);
            if (target != AgentKind.None && text.Length > 10000) { SetStatus("直接派发的内容最多 10000 个字符。"); return; }
            if (target == AgentKind.None && text.Length > 12000) { SetStatus("每次发送最多 12000 个字符，长文还在输入框里。"); return; }

            string id = Guid.NewGuid().ToString("N");
            var entry = new PendingSubmission { Id = id, Text = text, Target = target == AgentKind.None ? null : target.ToString() };
            if (pane.Data.Outbox == null) pane.Data.Outbox = new List<PendingSubmission>();
            pane.Data.Outbox.Add(entry);
            RememberWorkspace();
            if (!Persist()) { pane.Data.Outbox.Remove(entry); SetStatus("未能保存待发送任务。"); return; }
            connectNeeded = true;
            reconnects = 0;
            PaneView receiverView = FindPane(receiver);
            if (!followingUp)
            {
                liveTurns[receiver] = id;
                connectionResults.Remove(receiver);
                UpdateConnectButton();
                receiverView.SetBusy(true);
                receiverView.SetActivity("连接中", "TransferBrush");
            }
            pane.Composer.Clear();
            try
            {
                bridge.Send(new { type = "send", id, workspace = BridgeSettings(), agent = agent.ToString(),
                    target = target == AgentKind.None ? null : target.ToString(), text });
                SetStatus((followingUp ? "正在提交插话给 " : "正在连接 ") + PaneView.AgentName(receiver));
            }
            catch (Exception error)
            {
                if (!IsBridgeError(error)) throw;
                if (!followingUp)
                {
                    liveTurns.Remove(receiver);
                    UpdateConnectButton();
                    receiverView.SetBusy(false);
                    receiverView.SetActivity("连接失败", "AttentionBrush");
                }
                SetStatus("消息已保存，等待重新连接。" + error.Message);
            }
        }

        private object BridgeSettings()
        {
            return new
            {
                id = workspace.Id, main = BridgeLead.ToString(), roundtable = MainPane.Hub, directory = DirectoryForTurn(), collaboration = true,
                delegationLimit = workspace.DelegationLimit,
                filePolicies = visiblePanes.Where(p => p.Agent != AgentKind.None && p.FilePolicy != null).ToDictionary(p => p.Agent.ToString(), p => p.FilePolicy),
                directories = visiblePanes.Where(p => p.Agent != AgentKind.None).ToDictionary(p => p.Agent.ToString(), PaneDirectory),
                agents = visiblePanes.Where(p => !p.Hub).Select(item => item.Agent.ToString()).ToArray(),
                rosterNotice = workspace.RosterNotice,
                confirmBinding = true,
                missingBindings = workspace.Panes.Where(pane => pane.Agent != AgentKind.None && string.IsNullOrEmpty(pane.SessionId) &&
                    pane.Messages.Any(message => !message.FromUser && (message.Speaker == PaneView.AgentName(pane.Agent) ||
                        message.Speaker == PaneView.AgentName(pane.Agent) + " · 进展")))
                    .Select(pane => pane.Agent.ToString()).ToArray(),
                preferences = workspace.Panes.Where(item => item.Agent != AgentKind.None && item.Preferences != null && item.Preferences.Count != 0)
                    .ToDictionary(item => item.Agent.ToString(), item => item.Preferences),
                sessionIds = workspace.Panes.Where(item => item.Agent != AgentKind.None && item.SessionId != null)
                    .ToDictionary(item => item.Agent.ToString(), item => item.SessionId)
            };
        }

        private static string RosterAgentName(AgentKind agent)
        {
            switch (agent)
            {
                case AgentKind.Codex: return "Codex（GPT）";
                case AgentKind.Dsh: return "DSH（DeepSeek）";
                case AgentKind.Antigravity: return "Antigravity（Gemini）";
                default: return PaneView.AgentName(agent);
            }
        }

        private void RecordRosterChange(AgentKind agent, bool added)
        {
            if (liveTurns.Count == 0 && !HasConversationMessages())
            {
                RememberWorkspace();
                return;
            }
            DateTimeOffset time = DateTimeOffset.Now;
            string[] names = workspace.Panes.Where(pane => !pane.IsMain && !pane.IsClosed)
                .Select(pane => RosterAgentName(pane.Agent)).ToArray();
            string update = "用户已" + (added ? "添加 " : "移除 ") + RosterAgentName(agent)
                + "。当前辅助 Agent：" + (names.Length == 0 ? "无" : string.Join("、", names)) + "。";
            workspace.RosterNotice = time.ToString("yyyy-MM-dd HH:mm:ss zzz") + "　" + update
                + "\n\n此消息由协作工具根据用户操作自动生成，无需向用户回复。请以最新名单为准。";
            Append(FindPane(MainPane.Agent), update, "协作工具", false);
        }

        private void SyncVisibleAgents()
        {
            if (!bridge.IsRunning || BridgeLead == AgentKind.None) return;
            try { BridgeNotify(new { type = "sync", workspace = BridgeSettings() }); }
            catch (Exception error) { if (!IsBridgeError(error)) throw; SetStatus(error.Message); }
        }

        private static bool IsBridgeError(Exception error)
        {
            return error is IOException || error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is UnauthorizedAccessException;
        }

        private void StopLive(PaneView pane)
        {
            if (!liveTurns.ContainsKey(pane.Data.Agent) && !pendingFollowups.Contains(pane.Data.Agent)) return;
            pane.SetActivity("正在停止", "AttentionBrush");
            BridgeNotify(new { type = "stop", workspace = workspace.Id, agent = pane.Data.Agent.ToString() });
        }

        private void BridgeNotify(object packet)
        {
            try { if (bridge.IsRunning) bridge.Send(packet); }
            catch (Exception error)
            {
                if (!IsBridgeError(error)) throw;
                BridgeOffline();
            }
        }

        private static string Read(IDictionary<string, object> packet, string field)
        {
            object value;
            return packet.TryGetValue(field, out value) ? value as string : null;
        }

        private static bool ReadFlag(IDictionary<string, object> packet, string field)
        {
            object value;
            return packet.TryGetValue(field, out value) && Equals(value, true);
        }

        private void BridgeEvent(IDictionary<string, object> packet)
        {
            string type = Read(packet, "type");
            if (type == "stopRecorded" && Read(packet, "workspace") == workspace.Id && workspace.StopOnReconnect)
            {
                workspace.StopOnReconnect = false;
                foreach (var data in workspace.Panes) if (data.Outbox != null) data.Outbox.Clear();
                if (!Persist()) { workspace.StopOnReconnect = true; return; }
                if (exitAfterStop) { stopRecorded = true; Dispatcher.BeginInvoke((Action)Close); }
                return;
            }
            if (type == "ready")
            {
                missedPongs = 0;
                if (connectNeeded) RestorePending();
                return;
            }
            if (type == "pong") { missedPongs = 0; reconnects = 0; return; }
            if (type == "pipeClosed") { if (bridge.IsRunning) bridge.Reset(); return; }
            if (type == "recoveryError") { SetStatus(Read(packet, "text")); return; }
            if (type == "offline") { missedPongs = 0; BridgeOffline(); return; }
            if (type == "installationResult") { ReceiveInstallations(packet); return; }
            AgentKind agent;
            if (Read(packet, "workspace") != workspace.Id || !Enum.TryParse(Read(packet, "agent"), out agent)) return;
            PaneView pane = FindPane(agent);
            if (pane == null) return;
            string run = Read(packet, "run");
            string text = Read(packet, "text");
            string source = Read(packet, "source");
            AgentKind senderAgent;
            string senderName = Enum.TryParse(source, out senderAgent) ? PaneView.AgentName(senderAgent) : null;
            if (HandleDiscussionEvent(pane, packet, type, run, text)) return;
            if (type == "received")
            {
                if (pane.Data.Outbox != null && pane.Data.Outbox.RemoveAll(e => e.Id == run) > 0) ScheduleHistorySave();
                return;
            }
            if (type == "nativeRetry")
            {
                pane.SetActivity(text, "TransferBrush", Read(packet, "detail"));
                if (connectionRun != null && agent != MainPane.Agent) connections.Set(agent, "connecting", MainPane.Agent);
                return;
            }
            if (type == "agentOnline") { pane.SetActivity("原会话已连接", "CompleteBrush"); return; }
            if (type == "agentOffline") { connectionResults.Remove(agent); pane.SetActivity("原生连接已关闭", "AttentionBrush", text); return; }
            if (type == "tracking") { liveTurns[agent] = run; pane.SetBusy(true); pane.SetActivity("已接回原回合", "TransferBrush"); return; }
            if (type == "restored") { ApplyRecovered(pane, run, packet); return; }
            if (type == "agentSettings") { ReceiveAgentSettings(pane, packet); return; }
            if (type == "approval") { QueueAgentApproval(packet); return; }
            if (type == "connectionResult")
            {
                if (connectionRun != null && connectionRun == run) SaveConnectionResult(agent, ReadFlag(packet, "ok"), text, ReadFlag(packet, "notInstalled"));
                return;
            }
            if (type == "delivery") {
                var exchange = workspace.Exchanges.LastOrDefault(item => item.Id == run);
                if (exchange != null) { exchange.Delivery = Read(packet, "phase"); ScheduleHistorySave(); }
                return;
            }
            if (type == "link") { ReceiveLink(agent, senderAgent, run, Read(packet, "phase"), text); return; }
            object remaining;
            if (packet.TryGetValue("remaining", out remaining) && remaining is int)
            {
                if ((int)remaining > 0) pendingFollowups.Add(agent);
                else pendingFollowups.Remove(agent);
                if (!liveTurns.ContainsKey(agent)) pane.SetBusy(pendingFollowups.Contains(agent));
                UpdateConnectButton();
            }
            if (type == "queued")
            {
                string pending;
                if (liveTurns.TryGetValue(agent, out pending) && pending == run) { liveTurns.Remove(agent); UpdateConnectButton(); }
                AppendInput(pane, run, text, senderName);
                SetStatus(pane.Data.UncertainRuns != null && pane.Data.UncertainRuns.Count > 0 ? "消息已排队。请在面板菜单核对旧回合后放行。" :
                    AgentCatalog.Provider(pane.Data.Agent) == AgentKind.Codex ? "追加消息已提交，等待插话或自动续发。" : "追加消息已排队，本轮结束后自动发送。");
                return;
            }
            if (type == "steered")
            {
                if (!liveTurns.ContainsKey(agent) && !pendingFollowups.Contains(agent)) pane.SetActivity("已回复", "CompleteBrush");
                SetStatus("插话已进入 " + pane.Name + " 的当前轮。");
                return;
            }
            if (type == "queueCleared" || type == "submissionError")
            {
                string notice = type == "queueCleared" ? "已取消等待发送的追加消息。" : text;
                if (type == "queueCleared" && !liveTurns.ContainsKey(agent)) pane.SetActivity("已停止", "AttentionBrush");
                string draft = Read(packet, "draft");
                if (!string.IsNullOrEmpty(draft))
                {
                    if (string.IsNullOrWhiteSpace(pane.Composer.Text)) pane.Composer.Text = draft;
                    else Append(pane, draft, "你 · 未发送", true);
                }
                Append(pane, notice, "连接状态", false);
                SetStatus(notice);
                return;
            }
            if (type == "start")
            {
                liveTurns[agent] = run;
                connectionResults.Remove(agent);
                UpdateConnectButton();
                pane.SetBusy(true);
                pane.SetActivity("连接中", "TransferBrush");
                if (!ReadFlag(packet, "queued"))
                    AppendInput(pane, run, text, senderName);
                return;
            }
            string active;
            if (!liveTurns.TryGetValue(agent, out active) || active != run) return;
            if (type == "nativeFeed")
            {
                pane.SetNativeFeed(Objects(packet,"items").Select(row => new NativeRow {
                    Kind=Read(row,"kind"), Label=Read(row,"label"), Text=Read(row,"text"), Status=Read(row,"status") }).ToList());
                return;
            }
            if (type == "progressState")
            {
                if (questions.Any(q => Read(q,"agent") == agent.ToString() && !ReadFlag(q,"plain"))) return;
                string detail = Read(packet, "activity") == "tool" ? "工具活动" : "原生会话活动";
                pane.SetActivity("处理中", "TransferBrush", detail + " · " + DateTime.Now.ToString("HH:mm:ss"));
                return;
            }
            if (type == "settingsPreview")
            {
                var fields = VisibleSettings(packet);
                pane.SetSettingsAvailability(fields.Count != 0);
                pane.SetSettingsCaption(SettingsSummary(fields));
            }
            if (type == "session")
            {
                string sessionId = Read(packet, "sessionId");
                bool ok = false;
                if (!string.IsNullOrEmpty(sessionId) && (string.IsNullOrEmpty(pane.Data.SessionId) || pane.Data.SessionId == sessionId))
                {
                    string previous = pane.Data.SessionId;
                    pane.Data.SessionId = sessionId;
                    ok = Persist();
                    if (!ok) pane.Data.SessionId = previous;
                }
                if (ReadFlag(packet, "confirm")) BridgeNotify(new { type = "sessionBound", workspace = workspace.Id,
                    agent = agent.ToString(), run, sessionId, ok });
            }
            if (type == "running")
            {
                pane.SetNativeIdentity(Read(packet,"nativeIdentity"));
                pane.SetActivity("处理中", "TransferBrush");
                if (source != null)
                {
                    CollaborationExchange item = workspace.Exchanges.LastOrDefault(e => e.Target == agent && e.Id == run);
                    if (item != null) { item.Status = "running"; connections.Set(agent, "running", item.Source); }
                }
                SetStatus(PaneView.AgentName(agent) + " 正在回复");
            }
            if (type == "reply") pane.SetStream(text);
            if (type == "finish" || type == "error")
            {
                string phase = Read(packet, "phase");
                if (phase != null) { MarkRun(pane, run + "/" + phase); NoteUncertain(pane.Data, run, phase); }
                bool success = ReadFlag(packet, "ok");
                liveTurns.Remove(agent);
                UpdateConnectButton();
                pane.FinishStream(text, success, Read(packet, "progress"));
                pane.SetBusy(pendingFollowups.Contains(agent));
                if (success) pane.SetActivity(pendingFollowups.Contains(agent) ? "等待续发" : "已回复",
                    pendingFollowups.Contains(agent) ? "TransferBrush" : "CompleteBrush");
                else
                {
                    pane.SetActivity(phase == "unknown" ? "等待核对" : ReadFlag(packet, "cancelled") ? "已停止" : "失败", "AttentionBrush");
                    Append(pane, text, "连接状态", false);
                }
                SetStatus(liveTurns.Count != 0 ? "Agent 正在处理请求" :
                    pendingFollowups.Count != 0 ? "追加消息等待续发" : success ? "回复已完成" : text);
                if (pane.Data.UncertainRuns != null && pane.Data.UncertainRuns.Count > 0) {
                    pane.SetActivity("等待核对", "AttentionBrush");
                    SetStatus("有消息送达不明。请在面板菜单核对原回合，后续消息已暂停。");
                }
                if (Persist() && phase != null) AckRun(pane, run, phase);
            }
        }

        private static void NoteUncertain(ChatPane pane, string run, string phase)
        {
            if (phase == "unknown")
            {
                if (pane.UncertainRuns == null) pane.UncertainRuns = new List<string>();
                if (!pane.UncertainRuns.Contains(run)) pane.UncertainRuns.Add(run);
            }
            else if (pane.UncertainRuns != null) pane.UncertainRuns.Remove(run);
        }

        private bool MarkRun(PaneView pane, string key)
        {
            if (pane.Data.DeliveredRuns == null) pane.Data.DeliveredRuns = new List<string>();
            if (pane.Data.DeliveredRuns.Contains(key)) return false;
            pane.Data.DeliveredRuns.Add(key);
            return true;
        }

        private void AppendInput(PaneView pane, string run, string text, string sender)
        {
            if (MarkRun(pane, run + "/input")) Append(pane, text, sender == null ? null : sender + " → " + pane.Name, true);
        }

        private void AckRun(PaneView pane, string run, string phase)
        {
            BridgeNotify(new { type = "ack", workspace = workspace.Id, agent = pane.Data.Agent.ToString(), run, phase });
        }

        private void ApplyRecovered(PaneView pane, string run, IDictionary<string, object> packet)
        {
            string phase = Read(packet, "phase");
            string active;
            NoteUncertain(pane.Data, run, phase);
            var exchange = workspace.Exchanges.LastOrDefault(item => item.Id == run);
            if (exchange != null) exchange.Status = phase == "done" ? "completed" : phase;
            if (phase == "unknown") SetStatus("消息是否送达尚未确认。请在本轮结束后打开面板菜单核对。");
            bool tracking = liveTurns.TryGetValue(pane.Data.Agent, out active) && active == run;
            if (tracking) { liveTurns.Remove(pane.Data.Agent); pane.SetBusy(pendingFollowups.Contains(pane.Data.Agent)); }
            if (MarkRun(pane, run + "/" + phase))
            {
                string progress = Read(packet, "progress");
                if (!string.IsNullOrEmpty(progress)) pane.AddMessage(new ChatMessage { Text = progress, Speaker = pane.Name + " · 已保存进展", CreatedAt = DateTime.UtcNow });
                if (phase == "done")
                    pane.AddMessage(new ChatMessage { Text = Read(packet, "text"), Speaker = pane.Name, CreatedAt = DateTime.UtcNow, IsFinalReply = pane.Data.IsMain });
                else Append(pane, Read(packet, "text"), "连接状态", false);
            }
            if (Persist()) AckRun(pane, run, phase);
            if (!liveTurns.ContainsKey(pane.Data.Agent)) pane.SetActivity(phase == "done" ? "已恢复结果" : phase == "unknown" ? "等待核对" : "已结束", phase == "done" ? "CompleteBrush" : "AttentionBrush");
            UpdateConnectButton();
        }

        private void ReceiveLink(AgentKind target, AgentKind senderAgent, string id, string phase, string text)
        {
            PaneView main = FindPane(senderAgent);
            if (main == null) return;
            if (phase == "sending")
            {
                if (workspace.Exchanges.Any(old => old.Id == id)) return;
                workspace.Exchanges.Add(new CollaborationExchange { Id = id, Target = target, Source = senderAgent, Status = phase });
                Append(main, text, main.Name + " → " + PaneView.AgentName(target), true);
            }
            else
            {
                CollaborationExchange item = workspace.Exchanges.LastOrDefault(old => old.Target == target && old.Id == id);
                if (item == null) return;
                item.Status = phase == "returning" ? "completed" : phase;
                if (phase == "returning" || phase == "failed" || phase == "cancelled") item.FinishedAt = DateTime.UtcNow;
            }
            connections.Set(target, phase, senderAgent);
            UpdateActivity(target);
            Persist();
        }

        private static string ExchangeState(string phase)
        {
            switch (phase)
            {
                case "sending": return "派发中";
                case "queued": return "排队中";
                case "running": return "处理中";
                case "done": case "completed": return "已完成";
                case "cancelled": return "已停止";
                case "failed": return "失败";
                case "resolved": return "已核对";
                default: return "待核对";
            }
        }

        private string CollaborationSummary()
        {
            var lines = workspace.Exchanges.Select((item, n) => {
                string stamp = item.FinishedAt.HasValue ? " · " + item.FinishedAt.Value.ToLocalTime().ToString("MM-dd HH:mm:ss") : "";
                string receipt = string.IsNullOrEmpty(item.Delivery) ? "" : " · 回信" + ExchangeState(item.Delivery);
                string id = item.Id ?? "";
                return "#" + (n + 1) + "  " + PaneView.AgentName(item.Source) + " → " + PaneView.AgentName(item.Target) +
                    " · " + ExchangeState(item.Status) + stamp + receipt + "  [" + id.Substring(0, Math.Min(8, id.Length)) + "]";
            }).Reverse();
            return string.Join(Environment.NewLine, lines);
        }

        private void AddCollaborationMenu(ContextMenu menu)
        {
            AddMenuItem(menu, "协作任务概览", () => {
                var dialog = SurfaceDialog.NewWindow(this, "协作任务概览", 650);
                var panel = SurfaceDialog.Frame();
                var layout = new StackPanel();
                layout.Children.Add(SurfaceMenus.Text("协作任务概览", "TextBrush", 16, true));
                var hint = SurfaceMenus.Text("按派发顺序编号，新任务在前。时间为任务结束时间。回信已完成表示接收方已处理。", "MutedBrush", 12);
                hint.Margin = new Thickness(0, 8, 0, 12);
                hint.TextWrapping = TextWrapping.Wrap;
                layout.Children.Add(hint);
                var rows = SurfaceMenus.Text(workspace.Exchanges.Count == 0 ? "当前对话还没有委派记录。" : CollaborationSummary(), "TextBrush", 13);
                rows.TextWrapping = TextWrapping.Wrap;
                rows.LineHeight = 25;
                layout.Children.Add(new ScrollViewer { Content = rows, MaxHeight = Math.Max(72, dialog.MaxHeight - 205),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                var close = new Button { Content = "关闭", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right,
                    Style = (Style)dialog.FindResource("QuietButton"), Margin = new Thickness(0, 12, 0, 0) };
                layout.Children.Add(close);
                panel.Child = layout;
                dialog.Content = panel;
                dialog.ShowDialog();
            });
            var limit = new MenuItem { Header = "每轮委派上限", InputGestureText = workspace.DelegationLimit == 0 ? "不限" : workspace.DelegationLimit + " 次",
                ToolTip = "从一次用户请求开始，主框和子框共享委派次数。自动回信和重试不重复计数。", IsEnabled = liveTurns.Count == 0 && pendingFollowups.Count == 0 };
            foreach (int value in new[] { 0, 3, 6, 12, 24 }) {
                int count = value;
                var option = new MenuItem { Header = count == 0 ? "不限" : count + " 次", IsCheckable = true, IsChecked = workspace.DelegationLimit == count };
                option.Click += (sender, args) => {
                    if (liveTurns.Count != 0 || pendingFollowups.Count != 0) return;
                    int previous = workspace.DelegationLimit;
                    workspace.DelegationLimit = count;
                    if (!state.Conversations.Contains(workspace)) RememberWorkspace();
                    if (!Persist()) { workspace.DelegationLimit = previous; return; }
                    SyncVisibleAgents();
                    SetStatus("每轮委派上限 · " + option.Header);
                };
                limit.Items.Add(option);
            }
            menu.Items.Add(limit);
        }

        private void Append(PaneView pane, string text, string speaker, bool outgoing)
        {
            if (pane == null || string.IsNullOrEmpty(text)) return;
            pane.AddMessage(new ChatMessage { Text = text, Speaker = speaker, FromUser = outgoing, CreatedAt = DateTime.UtcNow });
            RememberMessage(pane);
        }

        private void BridgeOffline()
        {
            foreach (var connected in connectionResults.Keys.ToArray())
            {
                var pane = FindPane(connected);
                if (pane != null) pane.SetActivity("桥接已断开", "AttentionBrush");
            }
            connectionResults.Clear();
            if (inventory != null && installationRun != null)
            {
                installationRun = null;
                inventory.Complete(Enumerable.Empty<IDictionary<string, object>>(), "本机连接中断，请重新检测。");
            }
            if (pendingAgentSettings.Count != 0)
            {
                foreach (AgentKind agent in pendingAgentSettings.Keys)
                {
                    var pane = FindPane(agent);
                    var menu = pane == null ? null : pane.SettingsButton.ContextMenu;
                    if (menu != null) menu.IsOpen = false;
                }
                pendingAgentSettings.Clear();
                UpdateConnectButton();
                SetStatus("本机连接中断，请重新打开 Agent 设置。");
            }
            ClearQuestions();
            approvalRequests.Clear();
            if (connectionRun != null) FailPendingConnectionChecks("本机连接进程已中断。可以重新检测。");
            if (liveTurns.Count == 0 && pendingFollowups.Count == 0) return;
            foreach (AgentKind agent in liveTurns.Keys.Concat(pendingFollowups).Distinct().ToArray())
            {
                PaneView pane = FindPane(agent);
                if (pane != null)
                {
                    pane.FinishStream(null, false);
                    pane.SetBusy(false);
                    pane.SetActivity("连接中断", "AttentionBrush");
                    Append(pane, "本机连接已中断，已保存的任务将按原会话核对。", "连接状态", false);
                }
                CollaborationExchange item = LastExchange(agent);
                if (item != null && (item.Status == "running" || item.Status == "sending"))
                { item.Status = "failed"; connections.Set(agent, "failed", item.Source); }
            }
            liveTurns.Clear();
            pendingFollowups.Clear();
            UpdateConnectButton();
            SetStatus("本机 Agent 连接已中断");
            Persist();
        }
    }
}
