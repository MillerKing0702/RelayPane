using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CollaborationChatPreview
{
    internal sealed class WorkspaceLayout
    {
        public const double MinWidth = 220, MinHeight = 170, MaxWidth = 2400, MaxHeight = 1800;
        public readonly Dictionary<ChatPane, Rect> Bounds = new Dictionary<ChatPane, Rect>();
        public readonly Dictionary<ChatPane, PanePlacement> Placements = new Dictionary<ChatPane, PanePlacement>();
        public Size Extent;
        public Point Center { get { return new Point(Extent.Width / 2, Extent.Height / 2); } }

        // Clockwise from north. Opposing slots are exact mirrors in world coordinates.
        private static readonly Vector[] Slots = { new Vector(0,-1), new Vector(1,-1), new Vector(1,0), new Vector(1,1),
            new Vector(0,1), new Vector(-1,1), new Vector(-1,0), new Vector(-1,-1) };
        private static readonly int[][] Orders = { new int[0], new[]{2}, new[]{2,6}, new[]{2,6,0}, new[]{2,6,0,4},
            new[]{2,6,0,3,5}, new[]{2,6,1,7,3,5}, new[]{2,6,0,1,7,3,5}, new[]{2,6,0,4,1,7,3,5} };

        public static WorkspaceLayout Arrange(IList<ChatPane> panes, ChatPane main, ChatPane relocated=null, PanePlacement destination=PanePlacement.Auto)
        {
            var result = new WorkspaceLayout();
            var workers = panes.Where(p => p != main).ToList();
            var sizes = panes.ToDictionary(p=>p,p=>new Size(Clamp(p.Width>0?p.Width:p.Hub?610:p==main?560:370,p.Hub?425:MinWidth,MaxWidth),
                Clamp(p.Height>0?p.Height:p.Hub?486:p==main?420:320,p.Hub?410:MinHeight,MaxHeight)));
            var positions = new Dictionary<ChatPane,Vector> { {main,new Vector()} };
            var available = Enumerable.Range(0,8).ToList();
            var order = Orders[workers.Count].Concat(available).Distinct().ToList();
            foreach (var pane in workers.OrderBy(p=>(p==relocated?destination:p.Placement)==PanePlacement.Auto ? 1 : 0))
            {
                var side=pane==relocated?destination:pane.Placement;
                var wanted=side==PanePlacement.Left?6:side==PanePlacement.Right?2:side==PanePlacement.Top?0:4;
                int slot=order.Where(available.Contains).OrderBy(i=>side==PanePlacement.Auto?0:Math.Min(Math.Abs(i-wanted),8-Math.Abs(i-wanted))).First();
                available.Remove(slot);
                positions[pane]=Slots[slot];
                result.Placements[pane]=side!=PanePlacement.Auto?side:
                    slot==0?PanePlacement.Top:slot==4?PanePlacement.Bottom:Slots[slot].X>0?PanePlacement.Right:PanePlacement.Left;
            }
            double w=workers.Count==0?0:workers.Max(p=>sizes[p].Width), h=workers.Count==0?0:workers.Max(p=>sizes[p].Height);
            double dx=Math.Max(w,(sizes[main].Width+w)/2)+96, dy=Math.Max(h,(sizes[main].Height+h)/2)+76;
            double halfW=panes.Max(p=>Math.Abs(positions[p].X*dx)+sizes[p].Width/2)+34;
            double halfH=panes.Max(p=>Math.Abs(positions[p].Y*dy)+sizes[p].Height/2)+34;
            result.Extent=new Size(2*halfW,2*halfH);
            foreach(var p in panes) result.Bounds[p]=new Rect(new Point(halfW+positions[p].X*dx-sizes[p].Width/2,
                halfH+positions[p].Y*dy-sizes[p].Height/2),sizes[p]);
            return result;
        }

        public static PanePlacement EdgeAt(Rect frame, Point pointer)
        {
            double x=(pointer.X-frame.Left)/frame.Width-.5, y=(pointer.Y-frame.Top)/frame.Height-.5;
            if(Math.Max(Math.Abs(x),Math.Abs(y))<.15)return PanePlacement.Auto;
            if(Math.Abs(x)>Math.Abs(y))return x<0?PanePlacement.Left:PanePlacement.Right;
            return y<0?PanePlacement.Top:PanePlacement.Bottom;
        }
        public static double Clamp(double value,double min,double max){return Math.Max(min,Math.Min(value,max));}
    }
}
