using Driftloom;
partial class Probe
{
    static void Menus()
    {
        var g = Start("title");
        g.Step(new(Accept:true, Load:new(2,1,2,3,3,1,true,true)));
        Check(g.Scene == "port" && g.T.Invert && g.T.Extra == 1, "load");
        g.Step(new(Map:true,Z:1));
        Check(g.S.Map && g.Now==0 && g.P.Z==0,"overview");
        g.Step(new(Pause:true));
        var pos = g.P;
        void Down() => g.Step(new(Menu:1));
        Down();
        Down();
        g.Step(new(Adjust:1));
        Down();
        g.Step(new(Adjust:1));
        Down();
        g.Step(new(Accept:true));
        Down();
        g.Step(new(Adjust:-1));
        Check(g.T.Volume==4 && g.T.Speed==2 && !g.T.Korean && !g.T.Invert, "options");
        Check(g.Now==0 && g.P==pos, "paused");
        Down();
        g.Step(new(Accept:true));
        g.Step(new(Z:1,Pad:true));
        Check(g.P!=pos && g.T.Pad, "resume");
        g.Step(new(Pause:true));
        Down();
        g.Step(new(Accept:true));
        Check(!g.S.Paused && g.P==pos && g.T.Extra==1 && g.T.Volume==4, "restart");
    }
}
