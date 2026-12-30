    // Clip the segment's parameter interval against both slabs.
    static bool Visible(V a, V b)
    {
        float lo = 0, hi = 1;
        bool Clip(float n, float d, float min, float max)
        {
            if (d == 0) return n >= min && n <= max;
            var left = (min-n)/d;
            var right = (max-n)/d;
            lo = Math.Max(lo, Math.Min(left, right));
            hi = Math.Min(hi, Math.Max(left, right));
            return lo <= hi;
        }
        return !Clip(a.X,b.X-a.X,400,440) || !Clip(a.Y,b.Y-a.Y,180,300);
    }

    void Move(V delta)
    {
        V q = V.Clamp(p+delta, new(40,40), new(760,440));
        if (p.Y > 180 && p.Y < 300 && q.X > 400 && q.X < 440) q.X = p.X <= 400 ? 400 : 440;
        if (q.X > 400 && q.X < 440 && q.Y > 180 && q.Y < 300) q.Y = p.Y <= 180 ? 180 : 300;
        p = q;
    }

    V Chase(V at)
    {
        V target = p;
        if (!Visible(at,p))
        {
            float side = at.Y <= 240 ? 172 : 308;
            if (at.Y > 180 && at.Y < 300)
                target = new(at.X < 420 ? 392 : 448,side);
            else
                target = new(p.X < 420 ? 392 : 448,side);
        }
        return at + Unit(target-at)*Math.Min(V.Distance(target,at),82f/30);
    }
