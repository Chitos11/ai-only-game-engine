    // Intersect each edge, then choose the shortest visible chain of corners.
    static bool Visible(V a, V b)
    {
        static bool Face(float x, float y, float dx, float dy, float wall, float min, float max)
        {
            if (dx == 0) return x == wall && Math.Min(y, y+dy) <= max && Math.Max(y, y+dy) >= min;
            float t = (wall-x)/dx;
            return t >= 0 && t <= 1 && y+t*dy >= min && y+t*dy <= max;
        }
        V v = b-a;
        return !Face(a.X,a.Y,v.X,v.Y,400,180,300) && !Face(a.X,a.Y,v.X,v.Y,440,180,300)
            && !Face(a.Y,a.X,v.Y,v.X,180,400,440) && !Face(a.Y,a.X,v.Y,v.X,300,400,440);
    }

    void Move(V delta)
    {
        int n = (int)MathF.Ceiling(delta.Length()*4);
        for (int i=0; i<n; i++)
        {
            V next = V.Clamp(p + delta/n, new(40,40), new(760,440));
            if (next.X is > 400 and < 440 && next.Y is > 180 and < 300) break;
            p = next;
        }
    }

    static readonly V[] Corners = [new(395,175),new(445,175),new(395,305),new(445,305)];
    V Chase(V at)
    {
        V goal = p;
        if (!Visible(at,p))
        {
            var path = from a in Corners where Visible(at,a)
                       from b in Corners where Visible(a,b) && Visible(b,p)
                       orderby V.Distance(at,a)+V.Distance(a,b)+V.Distance(b,p)
                       select a;
            goal = path.FirstOrDefault(a => a != at, at);
        }
        return V.Lerp(at,goal,Math.Min(1,82f/30/Math.Max(.001f,V.Distance(at,goal))));
    }
