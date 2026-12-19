using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace CollaborationChatPreview
{
    // Orthogonal visibility grid. The same grid serves every connection in one layout.
    internal sealed class ConnectionRouter
    {
        private const double Clearance = 11;
        private readonly double[] xs, ys;
        private readonly bool[] open;
        private readonly List<int>[] neighbors;
        private readonly Dictionary<AgentKind, Rect> cards;
        private readonly Rect[] obstacles;

        public ConnectionRouter(IDictionary<AgentKind, Rect> bounds)
        {
            cards = new Dictionary<AgentKind, Rect>(bounds);
            obstacles = cards.Values.Select(r => { r.Inflate(Clearance, Clearance); return r; }).ToArray();
            xs = obstacles.SelectMany(r => new[] { r.Left, r.Left + r.Width / 2, r.Right }).Distinct().OrderBy(x => x).ToArray();
            ys = obstacles.SelectMany(r => new[] { r.Top, r.Top + r.Height / 2, r.Bottom }).Distinct().OrderBy(y => y).ToArray();
            open = new bool[xs.Length * ys.Length];
            neighbors = new List<int>[open.Length];
            for (int y = 0; y < ys.Length; y++)
                for (int x = 0; x < xs.Length; x++)
                {
                    int id = y * xs.Length + x;
                    neighbors[id] = new List<int>(4);
                    open[id] = Clear(xs[x], ys[y]);
                    if (!open[id]) continue;
                    if (x > 0) Join(id, id - 1);
                    if (y > 0) Join(id, id - xs.Length);
                }
        }

        private bool Clear(double x, double y)
        {
            const double eps = .001;
            return !obstacles.Any(r => x > r.Left + eps && x < r.Right - eps && y > r.Top + eps && y < r.Bottom - eps);
        }

        private Point At(int id) { return new Point(xs[id % xs.Length], ys[id / xs.Length]); }

        private void Join(int a, int b)
        {
            if (!open[b]) return;
            Point p = At(a), q = At(b);
            if (!Clear((p.X + q.X) / 2, (p.Y + q.Y) / 2)) return;
            neighbors[a].Add(b);
            neighbors[b].Add(a);
        }

        private Dictionary<int, Point> Ports(Rect rect)
        {
            var ports = new Dictionary<int, Point>();
            Rect outer = rect; outer.Inflate(Clearance, Clearance);
            double cx = outer.Left + outer.Width / 2, cy = outer.Top + outer.Height / 2;
            AddPort(ports, outer.Left, cy, rect.Left - 2, cy);
            AddPort(ports, outer.Right, cy, rect.Right + 2, cy);
            AddPort(ports, cx, outer.Top, cx, rect.Top - 2);
            AddPort(ports, cx, outer.Bottom, cx, rect.Bottom + 2);
            return ports;
        }

        private void AddPort(Dictionary<int, Point> ports, double x, double y, double px, double py)
        {
            int i = Array.BinarySearch(xs,x), j = Array.BinarySearch(ys,y);
            if (i >= 0 && j >= 0 && open[j * xs.Length + i]) ports[j * xs.Length + i] = new Point(px,py);
        }

        private static Point Port(Rect card, Vector toward)
        {
            double scale = Math.Min(toward.X == 0 ? double.PositiveInfinity : (card.Width / 2 + 3) / Math.Abs(toward.X),
                toward.Y == 0 ? double.PositiveInfinity : (card.Height / 2 + 3) / Math.Abs(toward.Y));
            return new Point(card.Left + card.Width / 2,card.Top + card.Height / 2) + toward * scale;
        }

        private static bool Crosses(Rect rect, Point start, Point end)
        {
            if (rect.Contains(start) || rect.Contains(end)) return true;
            double lo=0, hi=1;
            return ClipAxis(start.X,end.X-start.X,rect.Left,rect.Right,ref lo,ref hi) &&
                ClipAxis(start.Y,end.Y-start.Y,rect.Top,rect.Bottom,ref lo,ref hi);
        }

        private static bool ClipAxis(double p,double v,double min,double max,ref double lo,ref double hi)
        {
            if (Math.Abs(v)<.0001) return p>=min && p<=max;
            double a=(min-p)/v, b=(max-p)/v;
            lo=Math.Max(lo,Math.Min(a,b)); hi=Math.Min(hi,Math.Max(a,b)); return lo<=hi;
        }

        private PathGeometry Direct(AgentKind from, AgentKind to)
        {
            Rect a=cards[from], b=cards[to];
            Vector v=new Vector(b.Left+b.Width/2-a.Left-a.Width/2,b.Top+b.Height/2-a.Top-a.Height/2);
            if (v.LengthSquared < .01) return null;
            Point start=Port(a,v), end=Port(b,-v);
            foreach (var other in cards)
            {
                if (other.Key==from || other.Key==to) continue;
                var box=other.Value; box.Inflate(Clearance,Clearance);
                if (Crosses(box,start,end)) return null;
            }
            var g=new PathGeometry(new[]{ new PathFigure(start,new[]{new LineSegment(end,true)},false) });
            g.Freeze(); return g;
        }

        // Give facing peers an even arch above/beside intervening panels. Accept it
        // only when the flattened curve clears every card; the visibility grid handles tight docks.
        private PathGeometry Arch(AgentKind from,AgentKind to)
        {
            Rect a=cards[from], b=cards[to];
            Point ca=new Point(a.Left+a.Width/2,a.Top+a.Height/2), cb=new Point(b.Left+b.Width/2,b.Top+b.Height/2);
            bool horizontal=Math.Abs(ca.X-cb.X)>=Math.Abs(ca.Y-cb.Y);
            if(horizontal ? Math.Abs(ca.Y-cb.Y)>1 : Math.Abs(ca.X-cb.X)>1)return null;
            foreach(int sign in new[]{-1,1})
            {
                var normal=horizontal?new Vector(0,sign):new Vector(sign,0);
                Point start=Port(a,normal), end=Port(b,normal);
                var across=end-start;
                for(int extra=0;extra<3;extra++)
                {
                    double depth=72 + extra*68 + (horizontal?Math.Max(a.Height,b.Height):Math.Max(a.Width,b.Width))*.28;
                    var mid=start+across*.5+normal*depth;
                    var figure=new PathFigure{StartPoint=start,IsFilled=false};
                    figure.Segments.Add(new BezierSegment(start+normal*depth,mid-across*.22,mid,true));
                    figure.Segments.Add(new BezierSegment(mid+across*.22,end+normal*depth,end,true));
                    var g=new PathGeometry(new[]{figure});
                    bool clear=ClearCubic(from,to,start,start+normal*depth,mid-across*.22,mid)
                        && ClearCubic(from,to,mid,mid+across*.22,end+normal*depth,end);
                    if(clear){g.Freeze();return g;}
                }
            }
            return null;
        }
        private bool ClearCubic(AgentKind from,AgentKind to,Point a,Point b,Point c,Point d)
        {
            Point prev=a;
            for(int i=1;i<=48;i++)
            {
                double t=i/48.0,u=1-t;
                Point p=new Point(u*u*u*a.X+3*u*u*t*b.X+3*u*t*t*c.X+t*t*t*d.X,
                    u*u*u*a.Y+3*u*u*t*b.Y+3*u*t*t*c.Y+t*t*t*d.Y);
                foreach(var entry in cards)
                    if(entry.Key!=from && entry.Key!=to && Crosses(Inflated(entry.Value),prev,p))return false;
                prev=p;
            }
            return true;
        }
        private PathGeometry Corridor(AgentKind from, AgentKind to)
        {
            Rect a=cards[from], b=cards[to];
            Point ca=new Point(a.Left+a.Width/2,a.Top+a.Height/2), cb=new Point(b.Left+b.Width/2,b.Top+b.Height/2);
            bool horizontal=Math.Abs(ca.Y-cb.Y)<1;
            if (!horizontal && Math.Abs(ca.X-cb.X)>=1) return null;
            var between=cards.Values.Where(r=>Crosses(r,ca,cb)).ToArray();
            foreach (int sign in new[]{-1,1})
            {
                Vector normal=horizontal?new Vector(0,sign):new Vector(sign,0);
                Point p=Port(a,normal), q=Port(b,normal);
                double lane=horizontal?(sign<0?between.Min(r=>r.Top):between.Max(r=>r.Bottom)):
                    (sign<0?between.Min(r=>r.Left):between.Max(r=>r.Right));
                lane+=sign*34;
                Point x=horizontal?new Point(p.X,lane):new Point(lane,p.Y);
                Point y=horizontal?new Point(q.X,lane):new Point(lane,q.Y);
                if(cards.Where(e=>e.Key!=from && e.Key!=to).Any(e=>{
                    Rect guard=e.Value;guard.Inflate(21,21);
                    return Crosses(guard,p,x)||Crosses(guard,x,y)||Crosses(guard,y,q);
                })) continue;
                return RoundCorners(new List<Point>{p,x,y,q},20);
            }
            return null;
        }

        private static Rect Inflated(Rect rect){rect.Inflate(Clearance,Clearance);return rect;}
        public PathGeometry Route(AgentKind from, AgentKind to)
        {
            if (from == to || !cards.ContainsKey(from) || !cards.ContainsKey(to)) return null;
            var straight=Direct(from,to);
            if (straight != null) return straight;
            var arch=cards.Count>3 ? Corridor(from,to) ?? Arch(from,to) : Arch(from,to);
            if(arch!=null)return arch;
            var starts = Ports(cards[from]);
            var ends = Ports(cards[to]);
            // Distinguish incoming horizontal and vertical directions to charge for each bend.
            var costs = Enumerable.Repeat(double.PositiveInfinity, open.Length * 2).ToArray();
            var parent = Enumerable.Repeat(-1, costs.Length).ToArray();
            var queue = new SortedSet<Tuple<double,int>>();
            foreach (var port in starts)
            {
                int state = port.Key * 2 + (port.Value.X == At(port.Key).X ? 1 : 0);
                costs[state] = 0; queue.Add(Tuple.Create(0.0, state));
            }
            double best = double.PositiveInfinity;
            int end = -1;
            while (queue.Count > 0)
            {
                var entry = queue.Min; queue.Remove(entry);
                int state = entry.Item2, id = state / 2;
                if (entry.Item1 != costs[state]) continue;
                if (entry.Item1 > best) break;
                Point at = At(id), port;
                if (ends.TryGetValue(id, out port))
                {
                    double total = costs[state] + ((port.X == at.X ? 1 : 0) == state % 2 ? 0 : 18);
                    if (total < best) { best = total; end = state; }
                }
                foreach (int next in neighbors[id])
                {
                    Point p = At(next);
                    int direction = p.X == at.X ? 1 : 0, nextState = next * 2 + direction;
                    double cost = costs[state] + Math.Abs(p.X - at.X) + Math.Abs(p.Y - at.Y) + (state % 2 == direction ? 0 : 18);
                    if (cost >= costs[nextState]) continue;
                    if (!double.IsInfinity(costs[nextState])) queue.Remove(Tuple.Create(costs[nextState],nextState));
                    parent[nextState] = state; costs[nextState] = cost; queue.Add(Tuple.Create(cost,nextState));
                }
            }
            if (end < 0) return null;
            var points = new List<Point> { ends[end / 2] };
            for (int state = end; state >= 0; state = parent[state])
            {
                points.Add(At(state / 2));
                if (parent[state] < 0) points.Add(starts[state / 2]);
            }
            points.Reverse();
            return RoundCorners(points);
        }

        private static PathGeometry RoundCorners(List<Point> points, double maxRadius=8)
        {
            var line = new List<Point>();
            foreach (Point p in points)
            {
                if (line.Count > 0 && (p - line.Last()).Length < .001) continue;
                if (line.Count > 1 && Math.Abs(Vector.CrossProduct(line.Last() - line[line.Count-2], p - line.Last())) < .001)
                    line.RemoveAt(line.Count-1);
                line.Add(p);
            }
            var figure = new PathFigure { StartPoint = line[0], IsFilled = false };
            for (int i = 1; i + 1 < line.Count; i++)
            {
                Vector a = line[i-1] - line[i], b = line[i+1] - line[i];
                double radius = Math.Min(maxRadius, Math.Min(a.Length,b.Length) / 2);
                a.Normalize(); b.Normalize();
                figure.Segments.Add(new LineSegment(line[i] + radius * a, true));
                figure.Segments.Add(new QuadraticBezierSegment(line[i], line[i] + radius * b, true));
            }
            figure.Segments.Add(new LineSegment(line.Last(), true));
            var geometry = new PathGeometry(new[] { figure }); geometry.Freeze(); return geometry;
        }
    }
}
