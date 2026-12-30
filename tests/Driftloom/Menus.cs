using Driftloom;
partial class Probe
{
    static void NewGame()
    {
        var temp = Directory.CreateTempSubdirectory();
        var home = Environment.GetEnvironmentVariable("DRIFTLOOM_HOME");
        try
        {
            Environment.SetEnvironmentVariable("DRIFTLOOM_HOME", temp.FullName);
            var g = Start("title");
            var inputs = Engine.Core.Replay<Intent>.Read(Path.Combine(Root,"basic.json"));
            foreach (var segment in inputs.Inputs)
                for (int i=0; i<segment.Ticks; i++) g.Step(segment.Input);
            Check(g.Finished, "finish a run");
            g.T.Extra = 5;
            g.T.Caught = 2;
            g.T.Volume = 2;
            var tape = new Engine.Core.Recording<Intent>();
            tape.Append(default);
            var session = Session.Start(g,tape,_=>{});
            session.Restart();
            var keys = Session.Controls.Load();
            Check(g.Scene=="title" && g.Tick==0 && tape.Ticks==0, "fresh title");
            session.Step(keys,new(Accept:true));
            Check(g.Level.Stage==1 && g.T.Extra==0 && g.T.Caught==0 && g.T.Volume==2, "settings only");
            var other = Start("title");
            other.Step(tape.Segments.Single().Input);
            Check(g.StateHash()==other.StateHash(), "new game replay");
            session.Closed!();
        }
        finally
        {
            Environment.SetEnvironmentVariable("DRIFTLOOM_HOME",home);
            temp.Delete(true);
        }
    }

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
