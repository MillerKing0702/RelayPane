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
        private void StyleProvider()
        {
            if(styledAgent==Data.Agent)return;
            styledAgent=Data.Agent;
            var kind=AgentCatalog.Provider(Data.Agent);
            Color color;
            switch(kind) {
                case AgentKind.Dsh: color=Color.FromRgb(91,143,246); break;
                case AgentKind.Antigravity: color=Color.FromRgb(137,155,250);break;
                case AgentKind.ClaudeCode: color=Color.FromRgb(208,140,109);break;
                case AgentKind.GeminiCli: color=Color.FromRgb(103,161,240);break;
                case AgentKind.Hermes: color=Color.FromRgb(207,172,101);break;
                case AgentKind.OpenCode: color=Color.FromRgb(165,179,191);break;
                case AgentKind.QwenCode: color=Color.FromRgb(165,134,242);break;
                default:color=Color.FromRgb(102,196,171);break;
            }
            providerAccent=new SolidColorBrush(color);providerAccent.Freeze();
            var stripe=Element<Border>("ProviderStripe");stripe.Background=providerAccent;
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
            liveDetails.Header=Name+" · "+(thinking!=null && thinking!=last ? thinking.Label+" · " : "")+last.Label+(last.Kind=="tool" && !string.IsNullOrEmpty(last.Status)?" · "+last.Status:"");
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
