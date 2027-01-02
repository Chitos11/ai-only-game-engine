using System.Drawing;
using Engine.Rendering;

namespace Wickwharf;

internal static class Panel
{
    public const int Width = 1280, Height = 720;
    public static readonly Size Size = new(Width, Height);
    static readonly Color Ink = Colour(0x102b3e), Sea = Colour(0x18475b), Cream = Colour(0xfff3d7),
        Honey = Colour(0xffc452), Mint = Colour(0x8beda9), Rose = Colour(0xff8969);

    static Color Colour(int rgb) => Color.FromArgb(255,rgb>>16,rgb>>8&255,rgb&255);

    public static void Draw(Harbour g, Frame2D f)
    {
        var s = g.State;
        f.Begin(Width,Height);
        var all = new RectangleF(0,0,Width,Height);
        using (f.Group(name:"harbour",pixelated:true)) f.Sprite("scene3d",all,all);
        void Label(string text, float x, float y, float w, float h, float size, Color colour) =>
            f.Text(text,new(x,y,w,h),"Malgun Gothic",size,colour,bold:true,align:Alignment.Center);
        void Sign(float x,float y,float w,float h,Color fill)
        {
            f.Polygon(fill,new(x+11,y),new(x+w-11,y),new(x+w,y+11),new(x+w,y+h-11),
                new(x+w-11,y+h),new(x+11,y+h),new(x,y+h-11),new(x,y+11));
        }
        void Lamp(float x, float y, bool lit)
        {
            Color light = lit ? Honey : Colour(0x527482);
            f.Ellipse(new(x-6,y-17,12,12),light,2);
            f.Rectangle(new(x-8,y-7,16,18),light);
            f.Rectangle(new(x-11,y-10,22,4),light);
            f.Rectangle(new(x-11,y+10,22,4),light);
            if (lit) f.Rectangle(new(x-4,y-4,8,12),Cream);
        }

        if (s.Status != Phase.Working)
        {
            bool title = s.Status == Phase.Title, clear = s.Status == Phase.Clear;
            using var sign = f.Group(name:title ? "title" : "result");
            f.Rectangle(all,Color.FromArgb(85,5,21,41));
            Sign(322,152,636,431,Colour(0x082236));
            Sign(322,142,636,431,title || clear ? Honey : Rose);
            Sign(328,148,624,419,Ink);
            f.Rectangle(new(381,207,125,2),Sea);
            f.Rectangle(new(774,207,125,2),Sea);
            Label(title ? "F O G   B E L L    /    0 1" : "S H I F T    R E P O R T",442,178,396,54,17,Mint);
            Label(title ? "WICKWHARF" : clear ? "ALL ABOARD!" : "FOGBOUND",334,225,612,97,66,Cream);
            for (int i=0; i<4; i++) Lamp(565+50*i,349,title || i<s.Lit);
            Label(title ? "Bring four lanterns to the turquoise landing." :
                clear ? "Your lights guided the ferry home." : "The ferry turned back in the fog.",
                330,385,620,45,23,Cream);
            Label(title ? $"Dodge the crab. You have {g.Rules.Seconds} seconds." :
                $"{s.Lit} of 4 lights    /    {s.Hits} crab hit{(s.Hits == 1 ? "" : "s")}    /    {s.Left/Harbour.Hz}s left",330,426,620,35,18,Mint);
            Sign(441,487,398,53,Honey);
            Label(title ? "SPACE  /  A     Start shift" : "SPACE  /  A     Try again",441,486,398,53,21,Ink);
            Label("WASD   /   Arrows   /   Left stick      Move                 Space   /   A      Lift or lower",0,616,Width,52,19,Cream);
            return;
        }
        using (f.Group(name:"lights"))
        {
            Sign(26,21,315,55,Ink);
            Label("WICKWHARF",36,21,158,52,19,Cream);
            for (int i=0; i<4; i++) Lamp(213+i*34,49,i<s.Lit);
        }
        using (f.Group(name:"tide"))
        {
            int seconds = (s.Left+Harbour.Hz-1)/Harbour.Hz;
            Sign(1073,21,181,55,Ink);
            Label("FOG",1085,21,60,53,17,Mint);
            Label($"{seconds/60}:{seconds%60:00}",1143,20,102,54,28,seconds<21 ? Rose : Cream);
            f.Rectangle(new(1087,70,153f*s.Left/(g.Rules.Seconds*Harbour.Hz),4),Honey);
        }
        using (f.Group(name:"action"))
        {
            if (s.Stun == 0 && s.Grace > 0)
            {
                Sign(535,24,210,42,Ink);
                Label("CRAB GUARD",535,23,210,42,17,s.Grace%10 < 5 ? Cream : Mint);
            }
            string hint = s.Stun>0 ? $"Clipped by the crab!     -{g.Rules.HitCost}s" :
                s.Lower>0 ? "Lighting the beacon..." :
                s.Carry>=0 ? g.Pad.Near(s.X,s.Z) ? "SPACE  /  A     Lower lantern" : "Carry it to the turquoise landing" :
                g.Nearby()>=0 ? "SPACE  /  A     Lift lantern" : "Find a lantern on a gold stand";
            Sign(409,655,462,48,Ink);
            Label(hint,409,653,462,48,21,s.Stun>0 ? Rose : s.Carry>=0 ? Mint : Honey);
        }
    }
}
