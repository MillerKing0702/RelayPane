using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CollaborationChatPreview
{
    [DataContract]
    internal sealed class ChildActivity
    {
        [DataMember] public string Id;
        [DataMember] public string Label;
        [DataMember] public string Phase;
        [DataMember] public string Model;
        [DataMember] public string Task;
        [DataMember] public string Detail;
        [DataMember] public string Action;
        [DataMember] public DateTime Updated;
        public bool Active { get { return Phase == "pendingInit" || Phase == "running" || Phase == "inProgress"; } }
        public string Status {
            get {
                switch (Phase) {
                    case "pendingInit": return "正在启动";
                    case "running": case "inProgress": return "进行中";
                    case "completed": return "已完成";
                    case "failed": case "errored": return "失败";
                    case "interrupted": return "已中断";
                    case "shutdown": return "已关闭";
                    case "notFound": return "未找到";
                    default: return "待核对";
                }
            }
        }
    }

    internal sealed partial class ChatWindow
    {
        private sealed class Satellite
        {
            public Border Panel;
            public Line Wire;
            public StackPanel Rows;
            public ScrollViewer Scroll;
            public Button Toggle;
            public bool Compact;
            public Rect Bounds;
        }
        private readonly Dictionary<ChatPane,Satellite> satellites = new Dictionary<ChatPane,Satellite>();
        private readonly HashSet<ChatPane> dirtyChildren = new HashSet<ChatPane>();
        private DispatcherTimer childRefresh;
        private void ClearSatellites()
        {
            if (childRefresh != null) childRefresh.Stop();
            dirtyChildren.Clear();
            foreach (var card in satellites.Values) { stage.Children.Remove(card.Panel); stage.Children.Remove(card.Wire); }
            satellites.Clear();
        }
        private void ShowChild(PaneView pane, IDictionary<string,object> packet)
        {
            string id = Read(packet,"child");
            if (AgentCatalog.Provider(pane.Data.Agent) != AgentKind.Codex || string.IsNullOrEmpty(id)) return;
            var children = pane.Data.Children ?? (pane.Data.Children = new List<ChildActivity>());
            var row = children.FirstOrDefault(x => x.Id == id);
            if (row == null) row = new ChildActivity { Id=id };
            else children.Remove(row);
            row.Label = Read(packet,"label") ?? row.Label;
            row.Model = Read(packet,"model") ?? row.Model;
            row.Task = Read(packet,"task") ?? row.Task;
            row.Detail = Read(packet,"detail") ?? row.Detail;
            row.Action = Read(packet,"action") ?? row.Action;
            row.Phase = Read(packet,"phase") ?? row.Phase;
            row.Updated = DateTime.UtcNow;
            children.Insert(0,row);
            if (children.Count > 48) children.RemoveAt(children.Count-1);
            dirtyChildren.Add(pane.Data);
            if (childRefresh == null) {
                childRefresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
                childRefresh.Tick += (s,e) => {
                    childRefresh.Stop();
                    foreach (var data in dirtyChildren) if (!data.IsClosed) RenderChildren(data);
                    dirtyChildren.Clear();
                    PlaceSatellites(); UpdateCamera();
                };
            }
            if (!childRefresh.IsEnabled) childRefresh.Start();
        }
        private void RenderChildren(ChatPane data)
        {
            if (data.Children == null || data.Children.Count == 0) return;
            Satellite card;
            if (!satellites.TryGetValue(data,out card)) {
                card = new Satellite();
                card.Wire = new Line { Stroke = new SolidColorBrush(PaneView.Accent(AgentKind.Codex)), StrokeThickness=2, StrokeDashArray=new DoubleCollection{3,3}, IsHitTestVisible=false };
                card.Panel = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush=card.Wire.Stroke, Padding=new Thickness(9) };
                card.Panel.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
                var host = new DockPanel();
                card.Toggle = new Button { Style=(Style)view.Resources["QuietButton"], HorizontalContentAlignment=HorizontalAlignment.Left, Padding=new Thickness(5,3,5,3), MinHeight=27, FontSize=12, ToolTip="折叠或展开 Codex 原生子任务。只读，不会干预执行。" };
                card.Toggle.Click += (s,e) => { card.Compact = !card.Compact; RenderChildren(data); PlaceSatellites(); UpdateCamera(); };
                DockPanel.SetDock(card.Toggle,Dock.Top); host.Children.Add(card.Toggle);
                card.Rows = new StackPanel();
                card.Scroll = new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Content=card.Rows };
                host.Children.Add(card.Scroll); card.Panel.Child=host;
                satellites.Add(data,card);
                stage.Children.Add(card.Wire); stage.Children.Add(card.Panel);
            }
            var rows = data.Children;
            card.Toggle.Content = (card.Compact ? "▸  " : "▾  ") + "Codex 子任务  ·  " + rows.Count(r => r.Active) + " 进行中 / " + rows.Count + "  ·  只读";
            card.Scroll.Visibility = card.Compact ? Visibility.Collapsed : Visibility.Visible;
            card.Rows.Children.Clear();
            if (card.Compact) return;
            foreach (var child in rows.OrderByDescending(r => r.Active)) {
                var block = new StackPanel();
                var heading = new DockPanel();
                var stateText = SurfaceMenus.Text(child.Status,child.Active?"TransferBrush":child.Phase=="completed"?"CompleteBrush":"AttentionBrush",11,true);
                DockPanel.SetDock(stateText,Dock.Right);
                heading.Children.Add(stateText);
                string name = string.IsNullOrWhiteSpace(child.Label) ? "任务 " + child.Id.Substring(0,Math.Min(8,child.Id.Length)) : child.Label;
                var title = SurfaceMenus.Text(name,"TextBrush",13,true);
                title.TextTrimming=TextTrimming.CharacterEllipsis; title.Margin=new Thickness(0,0,6,0);
                heading.Children.Add(title); block.Children.Add(heading);
                string info = child.Detail ?? child.Task ?? child.Action ?? "等待原生事件";
                var detail = SurfaceMenus.Text(info,"TextBrush",12);
                detail.TextWrapping=TextWrapping.Wrap; detail.LineHeight=17; detail.MaxHeight=35;
                detail.TextTrimming=TextTrimming.CharacterEllipsis;detail.Margin=new Thickness(0,5,0,4);
                block.Children.Add(detail);
                var meta = SurfaceMenus.Text(child.Updated.ToLocalTime().ToString("HH:mm:ss") + "  " + (child.Action ?? child.Model ?? "原生事件"),"MutedBrush",11);
                meta.TextTrimming=TextTrimming.CharacterEllipsis;block.Children.Add(meta);
                var tip = SurfaceMenus.Text(string.Join("\n",new[]{name,child.Model,child.Task,child.Action,child.Detail}.Where(t=>!string.IsNullOrWhiteSpace(t))),"TextBrush",13);
                tip.TextWrapping = TextWrapping.Wrap; tip.MaxWidth=430;
                var tooltip = new ToolTip { Content=tip };
                tooltip.SetResourceReference(Control.BackgroundProperty,"MenuBrush");
                var frame = new Border { CornerRadius=new CornerRadius(8), Margin=new Thickness(0,6,0,0), Padding=new Thickness(10,8,10,8), ToolTip=tooltip, Child=block };
                frame.SetResourceReference(Border.BackgroundProperty,"InputBrush");
                card.Rows.Children.Add(frame);
            }
        }

        private void PlaceSatellites()
        {
            foreach (var data in visiblePanes)
                if (data.Children != null && data.Children.Count > 0 && !satellites.ContainsKey(data)) RenderChildren(data);
            foreach (var pair in satellites) {
                var card = pair.Value;
                Rect parent;
                bool show = placement.Bounds.ContainsKey(pair.Key);
                card.Wire.Visibility = card.Panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (!show) continue;
                parent = placement.Bounds[pair.Key];
                Point center = new Point(parent.Left+parent.Width/2,parent.Top+parent.Height/2);
                double w=270, h=card.Compact ? 48 : 54+Math.Min(pair.Key.Children.Count,3)*102;
                bool vertical = Math.Abs(center.X-placement.Center.X)<1 && !pair.Key.IsMain;
                int sign = (vertical ? center.Y < placement.Center.Y : center.X < placement.Center.X) ? -1 : 1;
                double x = center.X-w/2, y=center.Y-h/2;
                if (vertical) y += sign*((parent.Height+h)/2+38);
                else x += sign*((parent.Width+w)/2+38);
                var bounds = new Rect(x,y,w,h);
                if (pair.Key.IsMain) {
                    while (placement.Bounds.Any(kv=>kv.Key!=pair.Key && kv.Value.IntersectsWith(bounds))) bounds.Offset(0,h+28);
                }
                card.Bounds=bounds;
                Place(card.Panel,bounds);
                card.Wire.X1 = center.X + (vertical?0:sign*parent.Width/2);
                card.Wire.Y1 = center.Y + (vertical?sign*parent.Height/2:0);
                card.Wire.X2 = bounds.Left+w/2 - (vertical?0:sign*w/2);
                card.Wire.Y2 = bounds.Top+h/2 - (vertical?sign*h/2:0);
            }
        }

        private Rect SceneBounds()
        {
            var scene = new Rect(new Point(),placement.Extent);
            if (MainPane.Hub && placement.Bounds.Count == 2) {
                scene = Rect.Empty;
                foreach (var bounds in placement.Bounds.Values) scene.Union(bounds);
                scene.Inflate(32,32);
            }
            foreach (var card in satellites.Values) if (card.Panel.Visibility == Visibility.Visible) {
                var r = card.Bounds; r.Inflate(20,20); scene.Union(r);
            }
            return scene;
        }
    }
}
