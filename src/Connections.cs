using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace CollaborationChatPreview
{
    internal sealed class Connections : FrameworkElement, IDisposable
    {
        private sealed class Signal { public string Phase; public long Since; }
        private sealed class Flow { public PathGeometry Path; public bool Back; public Color Color; public long Since; public double Lane; }
        private readonly Dictionary<Tuple<AgentKind,AgentKind>,Signal> links = new Dictionary<Tuple<AgentKind,AgentKind>,Signal>();
        private readonly Dictionary<Tuple<AgentKind,AgentKind>,PathGeometry> paths = new Dictionary<Tuple<AgentKind,AgentKind>,PathGeometry>();
        private Dictionary<AgentKind,Rect> cards=new Dictionary<AgentKind,Rect>();
        private readonly List<Flow> flows=new List<Flow>();
        private ConnectionRouter router;
        private AgentKind main;
        private DrawingGroup tracks;
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly DispatcherTimer timer;
        private bool suspended;
        private static readonly Color Error=Color.FromRgb(248,155,128);
        private static readonly Pen Arrow=PenOf(Colors.WhiteSmoke,3.0);

        public Connections()
        {
            IsHitTestVisible=false;
            timer=new DispatcherTimer(DispatcherPriority.Background){ Interval=TimeSpan.FromMilliseconds(40) };
            timer.Tick+=(s,e)=>{
                Expire();
                if (flows.Count!=0 || tracks==null) InvalidateVisual();
                RefreshTimer();
            };
        }

        private static bool Active(string p){return p=="connecting" || p=="running" || p=="sending" || p=="returning";}
        private bool Visible(Tuple<AgentKind,AgentKind> k) {return cards.ContainsKey(k.Item1==AgentKind.None?main:k.Item1) && cards.ContainsKey(k.Item2);}
        private void RefreshTimer()
        {
            bool needed=!suspended && links.Any(e=>Visible(e.Key) && (!Active(e.Value.Phase) || e.Value.Phase=="returning" || SystemParameters.ClientAreaAnimation));
            if(needed && !timer.IsEnabled)timer.Start(); else if(!needed && timer.IsEnabled)timer.Stop();
        }
        private void Expire()
        {
            long now=clock.ElapsedMilliseconds;
            if (!links.Values.Any(s => s.Phase=="returning" ? now-s.Since>=1100 : !Active(s.Phase) && now-s.Since>=3200)) return;
            foreach(var pair in links.ToArray())
            {
                long age=now-pair.Value.Since;
                if(pair.Value.Phase=="returning" && age>=1100){pair.Value.Phase="completed";tracks=null;}
                if(!Active(pair.Value.Phase) && age>=3200){links.Remove(pair.Key); tracks=null;}
            }
        }
        public void SetSuspended(bool value){suspended=value; Expire(); RefreshTimer(); if(!value)InvalidateVisual();}
        public void Theme(bool darkMode){InvalidateVisual();}
        public void Reset(){links.Clear();paths.Clear();flows.Clear();cards.Clear();router=null;tracks=null;timer.Stop();InvalidateVisual();}
        public void Dispose(){timer.Stop();}
        public void Reposition(Rect center,AgentKind coordinator,IDictionary<AgentKind,Rect> workers)
        {
            var next=new Dictionary<AgentKind,Rect>(workers); next[coordinator]=center;
            if(router!=null && main==coordinator && next.Count==cards.Count && next.All(e=>cards.ContainsKey(e.Key)&&cards[e.Key]==e.Value))return;
            main=coordinator;cards=next;paths.Clear();router=new ConnectionRouter(cards);tracks=null;RefreshTimer();InvalidateVisual();
        }
        public void Set(AgentKind target,string phase,AgentKind source=AgentKind.None)
        {
            links[Tuple.Create(source,target)]=new Signal{Phase=phase,Since=clock.ElapsedMilliseconds};
            tracks=null;RefreshTimer();InvalidateVisual();
        }
        private static Tuple<AgentKind,AgentKind> Pair(AgentKind a,AgentKind b)
        {return a<b?Tuple.Create(a,b):Tuple.Create(b,a);}
        private static Pen PenOf(Color color,double width)
        {
            var p=new Pen(new SolidColorBrush(color),width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
            p.Freeze();return p;
        }

        private void BuildTracks()
        {
            var groups=new Dictionary<Tuple<AgentKind,AgentKind>,List<Flow>>();
            var colors=new Dictionary<Tuple<AgentKind,AgentKind>,Color>();
            flows.Clear();
            foreach(var worker in cards.Keys.Where(a=>a!=main))groups[Pair(main,worker)]=new List<Flow>();
            foreach(var e in links.OrderBy(e=>e.Value.Since))
            {
                AgentKind a=e.Key.Item1==AgentKind.None?main:e.Key.Item1,b=e.Key.Item2;
                if(a==b || !Visible(e.Key))continue;
                var key=Pair(a,b); List<Flow> group;
                if(!groups.TryGetValue(key,out group))groups[key]=group=new List<Flow>();
                string p=e.Value.Phase;
                Color c=p=="failed" || p=="unknown" || p=="cancelled" || p=="interrupted"?Error:PaneView.Accent(p=="returning" || a==main ? b : a);
                colors[key]=c;
                if(Active(p))
                {
                    bool back=(a!=key.Item1)^(p=="returning");
                    group.RemoveAll(f=>f.Back==back);
                    group.Add(new Flow{Back=back, Since=e.Value.Since, Color=c});
                }
            }
            tracks=new DrawingGroup();
            using(var dc=tracks.Open())foreach(var e in groups.OrderBy(e=>e.Value.Count))
            {
                PathGeometry route;
                if(!paths.TryGetValue(e.Key,out route))paths[e.Key]=route=router.Route(e.Key.Item1,e.Key.Item2);
                if(route==null)continue;
                bool active=e.Value.Count!=0;
                Color color;
                if(!colors.TryGetValue(e.Key,out color)) {
                    var accent=PaneView.Accent(e.Key.Item1==main ? e.Key.Item2:e.Key.Item1);
                    color=Color.FromArgb(136,accent.R,accent.G,accent.B);
                }
                if(active) {color=e.Value.Last().Color;dc.DrawGeometry(null,PenOf(Color.FromArgb(56,color.R,color.G,color.B),10),route);}
                dc.DrawGeometry(null,PenOf(color,active?4:2.3),route);
                Point p,q,dir;route.GetPointAtFractionLength(0,out p,out dir); route.GetPointAtFractionLength(1,out q,out dir);
                var brush=new SolidColorBrush(color); double radius=active?4.5:3;
                dc.DrawEllipse(brush,null,p,radius,radius);dc.DrawEllipse(brush,null,q,radius,radius);
                foreach(var f in e.Value){f.Path=route;f.Lane=e.Value.Count>1?(f.Back?3.2:-3.2):0;flows.Add(f);}
            }
            tracks.Freeze();
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc); if(router==null)return;
            if(tracks==null)BuildTracks();
            dc.DrawDrawing(tracks);
            foreach(var f in flows)
            {
                double t=SystemParameters.ClientAreaAnimation && !suspended ? ((clock.ElapsedMilliseconds-f.Since)%1100)/1100.0 : .62;
                Point tip,d;f.Path.GetPointAtFractionLength(f.Back? .92-.84*t : .08+.84*t,out tip,out d);
                var v=new Vector(d.X,d.Y);if(v.LengthSquared<.0001)continue;v.Normalize();
                var n=new Vector(-v.Y,v.X);tip+=n*f.Lane;if(f.Back)v=-v;
                dc.DrawLine(Arrow,tip-v*8+n*4.3,tip);dc.DrawLine(Arrow,tip,tip-v*8-n*4.3);
            }
        }
    }
}
