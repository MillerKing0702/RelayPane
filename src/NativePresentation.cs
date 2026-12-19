using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CollaborationChatPreview
{
    internal sealed class NativeRow { public string Kind,Label,Text,Status; }
    internal sealed partial class PaneView
    {
        private Expander liveDetails;
        private List<NativeRow> nativeRows;
        private DateTime nativeStarted;
        private Brush providerAccent;
        private AgentKind styledAgent=(AgentKind)(-1);
        private double configuredWidth=-1;
        private bool configuredCompact;
        private int remainingHistory;
        private Button earlier;

        internal static bool TerminalStyle(AgentKind kind)
        {
            return kind==AgentKind.Dsh || kind==AgentKind.OpenCode || kind==AgentKind.Hermes || kind==AgentKind.QwenCode || kind==AgentKind.GeminiCli || kind==AgentKind.ClaudeCode;
        }
        internal static Color Accent(AgentKind agent)
        {
            switch(AgentCatalog.Provider(agent)) {
                case AgentKind.Codex: return Color.FromRgb(123,196,255);
                case AgentKind.Dsh: return Color.FromRgb(79,125,255);
                case AgentKind.Antigravity: return Color.FromRgb(248,145,80);
                case AgentKind.ClaudeCode: return Color.FromRgb(225,121,91);
                case AgentKind.GeminiCli: return Color.FromRgb(153,140,255);
                case AgentKind.Hermes: return Color.FromRgb(234,189,91);
                case AgentKind.OpenCode: return Color.FromRgb(186,200,222);
                case AgentKind.QwenCode: return Color.FromRgb(171,110,249);
                default: return Color.FromRgb(141,159,202);
            }
        }
        internal static Brush Identity(AgentKind agent)
        {
            if (AgentCatalog.Provider(agent)==AgentKind.Antigravity) {
                var gradient = new LinearGradientBrush();
                gradient.StartPoint=new Point(0,0);gradient.EndPoint=new Point(.02,1);
                gradient.GradientStops.Add(new GradientStop(Color.FromRgb(240,96,78),0));
                gradient.GradientStops.Add(new GradientStop(Color.FromRgb(255,195,67),.3));
                gradient.GradientStops.Add(new GradientStop(Color.FromRgb(78,197,174),.6));
                gradient.GradientStops.Add(new GradientStop(Color.FromRgb(88,148,255),1));
                gradient.Freeze();return gradient;
            }
            var solid=new SolidColorBrush(Accent(agent));solid.Freeze();return solid;
        }
        private void StyleProvider()
        {
            if(styledAgent==Data.Agent)return;
            styledAgent=Data.Agent;
            var kind=AgentCatalog.Provider(Data.Agent);
            var color=Accent(kind);
            providerAccent=new SolidColorBrush(color);providerAccent.Freeze();
            var stripe=Element<Border>("ProviderStripe");stripe.Background=Identity(kind);stripe.Width=4;
            if (kind!=AgentKind.None) {
                var border=new SolidColorBrush(Color.FromArgb(150,color.R,color.G,color.B));border.Freeze();
                Container.BorderBrush=border;
                Element<Border>("PaneHeader").Background=new SolidColorBrush(Color.FromArgb(24,color.R,color.G,color.B));
                sendButton.Background=new SolidColorBrush(Color.FromRgb((byte)(color.R*.53),(byte)(color.G*.53),(byte)(color.B*.53)));
            }
            stripe.Visibility=kind==AgentKind.None?Visibility.Collapsed:Visibility.Visible;
            Element<TextBlock>("Heading").FontFamily=new FontFamily(TerminalStyle(kind)?"Cascadia Mono, Consolas, Microsoft YaHei UI":"Segoe UI, Microsoft YaHei UI");
            Element<TextBlock>("Heading").ToolTip=kind==AgentKind.None?null:AgentCatalog.Get(kind).FullName;
        }

        private void LoadHistory()
        {
            remainingHistory=Data.Messages.Count;
            if(remainingHistory>32) {
                earlier=new Button{Content="显示更早的消息",HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,4,0,8)};
                earlier.SetResourceReference(Button.StyleProperty,"QuietButton");
                earlier.Click+=(s,e)=>{
                    double offset=scroll.VerticalOffset, height=scroll.ExtentHeight;
                    AddHistoryBatch(); scroll.UpdateLayout(); scroll.ScrollToVerticalOffset(offset+scroll.ExtentHeight-height);
                };
                messages.Children.Add(earlier);
            }
            AddHistoryBatch();
        }
        private void AddHistoryBatch()
        {
            int first=Math.Max(0,remainingHistory-32),index=earlier==null?0:1;
            for(int i=first;i<remainingHistory;i++)
                if(ShowsMessage(Data.Messages[i]))AddPresentation(Data.Messages[i],index++);
            remainingHistory=first;
            if(earlier!=null && first==0){messages.Children.Remove(earlier);earlier=null;}
        }
        private void AddPresentation(ChatMessage message,int index=-1)
        {
            FrameworkElement control;
            if(message.NativeActivity) {
                var details=NewDetails(message.Speaker ?? Name+" · 原生活动");
                details.Expanded+=(s,e)=>{if(details.Content==null)details.Content=DetailText(message.Text);};
                control=details;
            } else {
                var bubble=new MessageBubble(message,Data.IsMain,onRead,Data.Agent);
                if(Container.ActualWidth>0)bubble.Configure(Math.Max(80,Container.ActualWidth-(compact?24:40)),compact);
                control=bubble;
            }
            if(index<0)messages.Children.Add(control);else messages.Children.Insert(index,control);
        }
        private Expander NewDetails(string header)
        {
            var element=new Expander { Header=header,Margin=new Thickness(2,4,2,9),FontSize=12 };
            element.SetResourceReference(Control.ForegroundProperty,"TextBrush");
            element.BorderBrush=providerAccent;element.BorderThickness=new Thickness(2,0,0,0);element.Padding=new Thickness(6,0,0,0);
            return element;
        }
        private TextBox DetailText(string value)
        {
            var text=new TextBox{Text=value,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=260,BorderThickness=new Thickness(0),
                Padding=new Thickness(6),Background=Brushes.Transparent,FontSize=12,
                FontFamily=new FontFamily(TerminalStyle(AgentCatalog.Provider(Data.Agent))?"Cascadia Mono, Consolas, Microsoft YaHei UI":"Segoe UI, Microsoft YaHei UI")};
            text.SetResourceReference(Control.ForegroundProperty,"TextBrush");return text;
        }
        private static string FormatRows(IEnumerable<NativeRow> rows)
        {return string.Join("\n\n",rows.Select(r=>r.Label+(string.IsNullOrEmpty(r.Status)?"":" · "+r.Status)+"\n"+r.Text));}
        public void SetNativeFeed(List<NativeRow> rows)
        {
            if(rows.Count==0)return;
            bool follow=AtEnd();
            nativeRows=rows;
            if(liveDetails==null){
                nativeStarted=DateTime.UtcNow;
                var details=NewDetails("");liveDetails=details;
                details.Expanded+=(s,e)=>{
                    var entries=details.Tag as List<NativeRow>;
                    if(entries!=null)details.Content=DetailText(FormatRows(entries));
                };
                details.Collapsed+=(s,e)=>details.Content=null;
                int index=streamingBubble==null?-1:messages.Children.IndexOf(streamingBubble);
                if(index<0)messages.Children.Add(details);else messages.Children.Insert(index,details);
            }
            liveDetails.Tag=rows;
            var last=rows.Last();
            var thinking=rows.LastOrDefault(r=>r.Kind=="thought" || r.Kind=="summary");
            string title=Name+" · "+(thinking!=null && thinking!=last ? thinking.Label+" · " : "")+last.Label+(last.Kind=="tool" && !string.IsNullOrEmpty(last.Status)?" · "+last.Status:"");
            liveDetails.Header = title.Length > 35 ? title.Substring(0,34)+"…" : title;
            liveDetails.ToolTip=title;
            if(liveDetails.IsExpanded) {
                var body=liveDetails.Content as TextBox;
                if(body==null)liveDetails.Content=DetailText(FormatRows(rows));else body.Text=FormatRows(rows);
            }
            if(follow)ScrollToEnd();
        }
        public void SetNativeIdentity(string name)
        {
            if (!string.IsNullOrWhiteSpace(name)) Element<TextBlock>("Heading").ToolTip=name;
        }
        private void FinishNativeFeed()
        {
            if(liveDetails==null)return;
            var keep=nativeRows.Where(r=>r.Kind!="thought").ToList();
            if(keep.Count>0)Data.Messages.Add(new ChatMessage{NativeActivity=true,Speaker=Name+" · 原生活动",
                Text=FormatRows(keep.Select(r=>r.Kind=="tool" ? new NativeRow{Label=r.Label,Text=r.Status ?? ""} : r)),CreatedAt=nativeStarted});
            liveDetails=null;nativeRows=null;
        }
    }
}
