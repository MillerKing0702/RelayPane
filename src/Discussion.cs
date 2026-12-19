using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CollaborationChatPreview
{
    internal sealed partial class ChatWindow
    {
        private AgentKind BridgeLead { get { return MainPane.Hub ? workspace.Lead : MainPane.Agent; } }
        private readonly List<IDictionary<string, object>> questions = new List<IDictionary<string, object>>();
        private Window questionWindow;
        private readonly Dictionary<AgentKind,string> liveLabels = new Dictionary<AgentKind,string>();
        private string lastMembers;

        private void SetupHub(PaneView hub)
        {
            var starters = (UniformGrid)hub.Container.FindName("Starters");
            foreach (var entry in AgentCatalog.All) {
                var agent = entry.Kind;
                var choice = new Button { Content = SurfaceMenus.AgentRow(agent), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Style = (Style)view.Resources["QuietButton"], Margin = new Thickness(3), Padding = new Thickness(10,4,9,4), MinHeight = 36 };
                choice.SetResourceReference(Button.BackgroundProperty, "InputBrush");
                choice.SetResourceReference(Button.BorderBrushProperty, "LineBrush");
                choice.Click += (s,e) => InsertMention(hub, agent);
                starters.Children.Add(choice);
            }
            var icon = (ContentControl)hub.Container.FindName("ProviderIcon");
            icon.Content = new Image { Source = Icon, Width = 24, Height = 24 };
            icon.Visibility = Visibility.Visible;
            var mention = (Button)hub.Container.FindName("Mention");
            mention.Click += (s,e) => ShowMentions(hub, mention);
            var lead = (Button)hub.Container.FindName("Lead");
            lead.Click += (s,e) => { var menu = CreateMenu(lead); AddLeadMenu(menu); menu.IsOpen = true; };
            ((Button)hub.Container.FindName("Quote")).Click += (s,e) => {
                var prior = hub.Data.Messages.LastOrDefault();
                if (prior == null) return;
                string source = prior.Speaker ?? "你";
                hub.Composer.Text = hub.Composer.Text.TrimEnd() + "\n\n引用 " + source + " 的消息\n> " + prior.Text.Replace("\n","\n> ");
                hub.Composer.CaretIndex = hub.Composer.Text.Length;
                hub.Composer.Focus();
            };
            var suggestions = (WrapPanel)hub.Container.FindName("Suggestions");
            hub.Composer.TextChanged += (s,e) => {
                suggestions.Children.Clear();
                string input = hub.Composer.Text;
                if (input.Length == 0 || input.Length > 160 || (input[0] != '@' && input[0] != '＠')) return;
                int at = Math.Max(input.LastIndexOf('@'),input.LastIndexOf('＠'));
                string prefix = input.Substring(0,at);
                string suffix = input.Substring(at+1);
                if (suffix.Length > 18 || suffix.Any(char.IsWhiteSpace)) return;
                string rest;
                List<AgentKind> prior;
                try { prior = AgentCatalog.Recipients(prefix, out rest); } catch (ArgumentException) { return; }
                if (rest.Length != 0) return;
                foreach (var person in AgentCatalog.All.Where(a => !prior.Contains(a.Kind) &&
                    new[] { a.Name,a.Kind.ToString() }.Concat(a.Aliases).Any(n => n.StartsWith(suffix,StringComparison.OrdinalIgnoreCase)))) {
                    var option = new Button { Content=person.Name, Style=(Style)view.Resources["QuietButton"], FontSize=11, MinHeight=22,
                        Padding=new Thickness(6,2,6,2), Margin=new Thickness(2), ToolTip=person.FullName };
                    option.BorderBrush=PaneView.Identity(person.Kind);
                    option.Click += (sender,args) => {hub.Composer.Text=prefix+"@"+person.Name+" ";hub.Composer.CaretIndex=hub.Composer.Text.Length;hub.Composer.Focus();};
                    suggestions.Children.Add(option);
                }
            };
            hub.Composer.PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Tab && Keyboard.Modifiers==ModifierKeys.None && suggestions.Children.Count != 0) {
                    e.Handled=true; ((Button)suggestions.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return;
                }
                if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ShowMentions(hub, mention); }
            };
        }

        private void InsertMention(PaneView hub, AgentKind agent)
        {
            string original = hub.Composer.Text;
            string token = "@" + PaneView.AgentName(agent) + " ";
            string payload;
            try {
                var selected = AgentCatalog.Recipients(original,out payload);
                if (!selected.Contains(agent)) selected.Add(agent);
                token = string.Join(" ", selected.Select(a => "@" + PaneView.AgentName(a))) + " ";
            } catch (ArgumentException) {
                payload = Regex.Replace(original, @"^\s*[@＠][^\s@＠]*\s*", "");
            }
            hub.Composer.Text = token + payload;
            hub.Composer.CaretIndex = token.Length;
            hub.Composer.Focus();
        }

        private void ShowMentions(PaneView hub, Button button)
        {
            var menu = CreateMenu(button);
            menu.Placement = PlacementMode.Top;
            menu.Tag = SurfaceMenus.Heading("点名讨论", "可重复选择，发送时才连接");
            foreach (var agent in Agents) {
                var peer = FindPane(agent);
                var item = new MenuItem { Header = SurfaceMenus.AgentRow(agent, peer == null || peer.Data.IsClosed ? "打开" : "已加入") };
                item.Click += (s,e) => InsertMention(hub, agent);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private void AddLeadMenu(ContextMenu menu)
        {
            var group = new MenuItem { Header = "项目负责人", ToolTip = "只改变默认收件人和讨论职责，保留各自的会话。" };
            foreach (var agent in Agents) {
                var item = new MenuItem { Header = SurfaceMenus.AgentRow(agent), IsCheckable = true, IsChecked = agent == BridgeLead };
                item.Click += (s,e) => SetLead(agent);
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }

        private void SetLead(AgentKind kind)
        {
            if (connectionRun != null) { SetStatus("请等连接检测结束后再切换。"); return; }
            OpenPeers(new[] { kind }, true);
            SetStatus("项目负责人 · " + PaneView.AgentName(kind) + "，原会话各自保留。");
            SelectPane(MainPane);
        }

        private void OpenPeers(IList<AgentKind> agents, bool assign)
        {
            bool changed = false;
            foreach (var agent in agents) {
                var data = workspace.Panes.FirstOrDefault(p => !p.Hub && p.Agent == agent);
                if (data == null) { data = new ChatPane { Agent = agent }; workspace.Panes.Add(data); changed = true; }
                if (data.IsClosed) { data.IsClosed = false; changed = true; }
            }
            if (workspace.Lead == AgentKind.None || assign) { workspace.Lead = agents[0]; changed = true; }
            if (changed) { UpdatePanes(); RememberWorkspace(); }
        }

        private void RefreshHub()
        {
            if (workspace == null || workspace.Panes == null || !MainPane.Hub) return;
            PaneView center;
            if (!views.TryGetValue(MainPane, out center)) return;
            var lead = (Button)center.Container.FindName("Lead");
            lead.Content = BridgeLead == AgentKind.None ? "选负责人  ▾" : "负责人 · " + PaneView.AgentName(BridgeLead) + "  ▾";
            foreach (var item in views.Where(v => !v.Key.Hub && !v.Key.IsClosed)) {
                var pane = item.Value.Container;
                ((Border)pane.FindName("MainTag")).Visibility = item.Key.Agent == BridgeLead ? Visibility.Visible : Visibility.Collapsed;
                ((TextBlock)pane.FindName("RoleTag")).Text = "负责人";
            }
            int running = liveTurns.Count;
            if (questions.Count > 0) center.SetActivity(questions.Count + " 条待答", "AttentionBrush");
            else if (running > 0) center.SetActivity(running + " 位进行中", "TransferBrush", string.Join("、", liveTurns.Keys.Select(PaneView.AgentName)));
            else if (pendingFollowups.Count != 0) center.SetActivity("有消息排队", "AttentionBrush");
            else center.SetActivity(null, "MutedBrush");
            DisplayMembers(center);
        }

        private void DisplayMembers(PaneView center)
        {
            var strip = (WrapPanel)center.Container.FindName("LiveMembers");
            var labels = new Dictionary<AgentKind,string>();
            foreach (var member in visiblePanes.Where(p => !p.Hub)) {
                AgentKind code = member.Agent;
                string statusLabel;
                if (questions.Any(q=>Read(q,"agent")==code.ToString())) statusLabel = "等你答复";
                else if (member.UncertainRuns != null && member.UncertainRuns.Count > 0) statusLabel = "待核对";
                else if (liveTurns.ContainsKey(code)) {
                    if (!liveLabels.TryGetValue(code,out statusLabel)) statusLabel = "连接中";
                } else if (pendingFollowups.Contains(code)) statusLabel = "排队中";
                else continue;
                labels[code]=statusLabel;
            }
            string signature=string.Join("|",labels.Select(l=>l.Key+"="+l.Value));
            if (signature == lastMembers) return;
            lastMembers=signature;
            strip.Children.Clear();
            strip.Visibility = labels.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var pair in labels) {
                var agent=pair.Key;
                var member=FindPane(agent);
                string title=member.Name + " · " + pair.Value;
                var label = new TextBlock {Text=title, TextTrimming=TextTrimming.CharacterEllipsis, MaxWidth=187};
                var pill=new Button {Content=label, FontSize=11, Style=(Style)view.Resources["QuietButton"],
                    ToolTip=title+"。点击定位面板。", Margin=new Thickness(2), MinHeight=24, Padding=new Thickness(7,2,7,2),
                    BorderBrush=PaneView.Identity(agent)};
                pill.Click += (s,e) => {
                    Rect rect;
                    if (placement.Bounds.TryGetValue(member.Data,out rect)) {
                        autoFit=false;zoom=Math.Max(1,zoom);
                        cameraCenter=new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2)-placement.Center;
                        UpdateCamera();RememberCamera();SelectPane(member.Data);
                    }
                };
                strip.Children.Add(pill);
            }
        }

        private void SendDiscussion(PaneView from, string original)
        {
            DispatchDiscussion(from, original, bridge.Send);
        }

        private void DispatchDiscussion(PaneView from, string original, Action<object> deliver)
        {
            if (original.Length > 12000) { SetStatus("每次最多发送 12000 个字符，原文已保留。"); return; }
            string text;
            List<AgentKind> agents;
            var everyone = Regex.Match(original,@"^\s*[@＠](?:全部|全体|所有人|all)(?=$|[\s,，:：、])[\s,，:：、]*",RegexOptions.IgnoreCase);
            try {
                if (everyone.Success) {
                    agents = visiblePanes.Where(p=>!p.Hub).Select(p=>p.Agent).ToList();
                    if (agents.Count==0) { SetStatus("还没有加入讨论的 Agent，请先点名。"); return; }
                    text = original.Substring(everyone.Length);
                } else agents = AgentCatalog.Recipients(original, out text);
            }
            catch (ArgumentException error) { SetStatus(error.Message); return; }
            bool named = agents.Count > 0;
            if (!named) {
                var to = from.Data.Hub ? BridgeLead : from.Data.Agent;
                if (to == AgentKind.None) { SetStatus("请先用 @ 点名，或选择项目负责人。"); ShowMentions(from, (Button)from.Container.FindName("Mention")); return; }
                agents.Add(to);
            }
            bool assign = named && agents.Count == 1 && Regex.IsMatch(text,
                @"^(?:请|这次|现在|接下来|本次|本轮|从现在起|就|由|让|[，,：:\s])*(?:你(?:来|将|是|作为|来当|担任|负责|当|来做|做|就是|来担任|负责担任|来负责)?(?:这个|本|该)?(?:项目)?(?:的)?(?:负责人|主持人|牵头人)|你(?:来)?(?:负责|接管|主持)(?:这个|本|该)?项目|接管(?:后续工作|项目)|担任项目负责人)(?=$|[\s,，。！!：:、；;])");
            if (agents.Any(a => pendingAgentSettings.ContainsKey(a))) { SetStatus("正在切换模型，请稍后再发。原文已保留。"); return; }
            OpenPeers(agents, assign);
            if (string.IsNullOrWhiteSpace(text)) {
                SetStatus("已打开 " + string.Join("、",agents.Select(PaneView.AgentName)) + "。写好消息后再发送。");
                return;
            }
            bool toHub = from.Data.Hub || named;
            string group = toHub ? Guid.NewGuid().ToString("N") : null;
            var entries = new Dictionary<ChatPane, PendingSubmission>();
            foreach (var a in agents) {
                var data = FindPane(a).Data;
                var entry = new PendingSubmission { Id = Guid.NewGuid().ToString("N"), Text = text, Group = group,
                    Recipients = agents.Count > 1 ? agents.Select(person => person.ToString()).ToArray() : null };
                if (data.Outbox == null) data.Outbox = new List<PendingSubmission>();
                data.Outbox.Add(entry);
                entries.Add(data,entry);
            }
            var center = views[MainPane];
            string names = string.Join("、", agents.Select(PaneView.AgentName));
            if (toHub) {
                center.AddMessage(new ChatMessage { FromUser = true, Speaker = "你 → " + names, Text = text, CreatedAt = DateTime.UtcNow });
                if (workspace.Title == "新对话") {
                    var title = new System.Globalization.StringInfo(text.Trim().Split('\n')[0].Trim());
                    workspace.Title = title.LengthInTextElements > 28 ? title.SubstringByTextElements(0,28) + "…" : title.String;
                }
            }
            workspace.UpdatedAt = DateTime.UtcNow;
            if (!Persist()) {
                foreach (var pair in entries) pair.Key.Outbox.Remove(pair.Value);
                if (toHub) center.RemoveUnsent();
                SetStatus("未能保存任务，未发送。原文已保留。"); return;
            }
            from.Composer.Clear();
            connectNeeded = true;
            reconnects = 0;
            try {
                var settings = BridgeSettings();
                foreach (var pair in entries) {
                    var agent = pair.Key.Agent;
                    var entry = pair.Value;
                    if (!liveTurns.ContainsKey(agent) && !pendingFollowups.Contains(agent) &&
                        (pair.Key.UncertainRuns == null || pair.Key.UncertainRuns.Count == 0)) {
                        liveTurns[agent] = entry.Id;
                        connectionResults.Remove(agent);
                        views[pair.Key].SetBusy(true);
                        views[pair.Key].SetActivity("连接中","TransferBrush");
                    }
                    deliver(new {type = "send", workspace = settings, agent = agent.ToString(), text, id = entry.Id, group, recipients=entry.Recipients });
                }
                SetStatus("已提交给 " + names);
            } catch (Exception error) {
                if (!IsBridgeError(error)) throw;
                BridgeOffline();
                SetStatus("消息已保存，等待重连。" + error.Message);
            }
            UpdateConnectButton();
            if (toHub) SelectPane(MainPane);
        }

        private bool HandleDiscussionEvent(PaneView pane, IDictionary<string,object> packet, string type, string run, string text)
        {
            if (type == "childActivity") { ShowChild(pane, packet); return true; }
            if (!MainPane.Hub) return false;
            var center = views[MainPane];
            var agent = pane.Data.Agent;
            if (type == "running" || type == "start" || type == "nativeRetry" || type == "nativeFeed" || type == "progressState") {
                string label = type == "start" ? "连接中" : type == "nativeRetry" ? text : "处理中";
                if (type == "nativeFeed") {
                    var row=Objects(packet,"items").LastOrDefault();
                    if (row != null) label = Read(row,"label") + " " + Read(row,"status");
                }
                if (type == "progressState") {
                    if (Read(packet,"activity")=="stream") label="正在回复";
                    else if (Read(packet,"activity")=="tool") label="调用工具";
                }
                string prior;
                if (!liveLabels.TryGetValue(agent,out prior) || prior != label) {
                    liveLabels[agent]=label; DisplayMembers(center);
                }
            }
            if (type=="finish" || type=="error") liveLabels.Remove(agent);
            if (type == "ownerQuestion") {
                string current;
                if (!liveTurns.TryGetValue(agent,out current) || current!=run) return true;
                if (questions.Any(q => Read(q,"id") == Read(packet,"id"))) return true;
                questions.Add(packet);
                Append(center, text, pane.Name + "  @主人", false);
                pane.SetActivity("等你答复","AttentionBrush");
                UpdateQuestions(); return true;
            }
            if (type == "ownerClosed") {
                string id = Read(packet,"id");
                bool current = questions.Count > 0 && Read(questions[0],"id") == id;
                questions.RemoveAll(q => Read(q,"id") == id);
                if (current && questionWindow != null) questionWindow.Close();
                if (!string.IsNullOrEmpty(text)) {
                    center.AddMessage(new ChatMessage { Text=text, Speaker="你 → " + pane.Name, FromUser=true, CreatedAt=DateTime.UtcNow });
                    Persist();
                }
                else Append(center,"提问已结束，未确认任何操作。",pane.Name,false);
                UpdateActivity(agent); UpdateQuestions(); return true;
            }
            bool direct = !string.IsNullOrEmpty(Read(packet,"group"));
            if (type == "start" && direct) connections.Set(agent,"running");
            if (type == "queued" && direct) connections.Set(agent,"queued");
            if (type == "queueCleared" || type == "submissionError") connections.Set(agent,"cancelled");
            if (type == "submissionError" && direct) Append(center, text, pane.Name + " · 未提交", false);
            if (type != "finish" && type != "restored" && type != "error") return false;
            string phase = Read(packet,"phase") ?? "failed";
            bool calling = !string.IsNullOrEmpty(text) && Regex.IsMatch(text, @"^\s*[@＠](主人|我|用户)(?:[\s，,：:。！？!?]|$)");
            if (direct || calling || (ReadFlag(packet,"automaticReply") && agent == BridgeLead) || type == "error") {
                if (!string.IsNullOrEmpty(text) && MarkRun(center,run + "/" + phase)) {
                    string label = pane.Name + (calling ? "  @主人" : phase == "done" ? "" : " · " + ExchangeState(phase));
                    center.AddMessage(new ChatMessage { Text = text, Speaker = label, CreatedAt = DateTime.UtcNow, Author = agent, IsFinalReply = calling });
                    workspace.UpdatedAt = DateTime.UtcNow;
                    if (calling) {
                        SetStatus(pane.Name + " 在主对话中 @你，请点名回复。"); RevealPane(MainPane);
                        questions.Add(new Dictionary<string,object> {{"agent",agent.ToString()},{"text",text},{"id","text-"+run},{"plain",true}});
                        UpdateQuestions();
                    }
                    if (type == "error") Persist();
                }
                if (direct) connections.Set(agent,phase == "done" ? "returning" : phase);
            }
            return false;
        }

        private void ClearQuestions()
        {
            liveLabels.Clear();
            lastMembers=null;
            questions.Clear();
            if (questionWindow != null) questionWindow.Close();
            Element<Button>("QuestionBanner").Visibility = Visibility.Collapsed;
        }

        private void UpdateQuestions()
        {
            var button = Element<Button>("QuestionBanner");
            button.Visibility = questions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (questions.Count != 0) {
                button.Content = "@主人  ·  " + Read(questions[0],"agent") + " 等你答复  ·  " + questions.Count + " 条待处理  ›";
                button.ToolTip = Read(questions[0],"text");
            }
            RefreshHub();
        }

        private void AnswerOwner()
        {
            if (questions.Count == 0 || questionWindow != null) return;
            var request = questions[0];
            if (ReadFlag(request,"plain")) {
                AgentKind target;
                if (!Enum.TryParse(Read(request,"agent"),out target)) return;
                var hub = views[MainPane];
                if (!string.IsNullOrWhiteSpace(hub.Composer.Text)) { SetStatus("请先处理主输入框里的草稿，再点这里回复。"); SelectPane(MainPane); return; }
                hub.Composer.Text="@"+PaneView.AgentName(target)+" ";
                hub.Composer.CaretIndex=hub.Composer.Text.Length;
                questions.RemoveAt(0); UpdateQuestions(); SelectPane(MainPane); return;
            }
            var dialog = SurfaceDialog.NewWindow(this, "答复 Agent", 510);
            questionWindow = dialog;
            var frame = SurfaceDialog.Frame();
            var body = new StackPanel();
            body.Children.Add(SurfaceMenus.Text(Read(request,"agent") + "  @主人","AttentionBrush",16,true));
            var prompt = SurfaceMenus.Text(Read(request,"text"),"TextBrush",14);
            prompt.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(new ScrollViewer { Content = prompt, MaxHeight = 162, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0,12,0,12) });
            var answer = new TextBox { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = 3000, MinHeight = 76, MaxHeight = 126,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Style = (Style)dialog.FindResource("EditorTextBox") };
            answer.SetResourceReference(Control.BackgroundProperty,"InputBrush");
            answer.SetResourceReference(Control.ForegroundProperty,"TextBrush");
            body.Children.Add(answer);
            var buttons = new StackPanel {Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0)};
            var later = new Button { Content = "稍后", IsCancel = true, Style = (Style)dialog.FindResource("QuietButton") };
            var decline = new Button {Content = "不执行", Style = (Style)dialog.FindResource("QuietButton"), Margin = new Thickness(6,0,6,0)};
            var send = new Button { Content = "答复提问者", Style = (Style)dialog.FindResource("AccentButton"), IsEnabled = false };
            answer.TextChanged += (s,e) => send.IsEnabled = !string.IsNullOrWhiteSpace(answer.Text);
            Action<string> reply = value => {
                if (!questions.Contains(request)) return;
                BridgeNotify(new {type="ownerAnswer", workspace=workspace.Id, agent=Read(request,"agent"), run=Read(request,"run"), id=Read(request,"id"), text=value });
                if (dialog.IsVisible) dialog.Close();
            };
            send.Click += (s,e) => reply(answer.Text);
            decline.Click += (s,e) => reply("不同意执行。请停下这项操作，说明替代方案。");
            buttons.Children.Add(later); buttons.Children.Add(decline); buttons.Children.Add(send);
            body.Children.Add(buttons); frame.Child = body; dialog.Content = frame;
            dialog.Loaded += (s,e) => answer.Focus();
            try { dialog.ShowDialog(); } finally { questionWindow = null; }
        }
    }
}
