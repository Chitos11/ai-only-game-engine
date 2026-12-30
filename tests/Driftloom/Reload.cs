using Driftloom;
using Engine.Core;
using System.Text.Json.Nodes;

partial class Probe
{
    static void Reload()
    {
        string? home = Environment.GetEnvironmentVariable("DRIFTLOOM_HOME");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Environment.SetEnvironmentVariable("DRIFTLOOM_HOME", dir.FullName);
            var tape = new Recording<Intent>();
            var original = Start("title");
            var session = Session.Start(original,tape,_=>{});
            var keys = Session.Controls.Load();
            session.Step(keys,new(Accept:true));
            session.Step(keys,new(Z:1));

            string Read(string name) => File.ReadAllText(Path.Combine(Root,name));
            var scene = JsonNode.Parse(Read("dawn.json"))!;
            scene["resources"]!["loom.island"]!["speed"] = 6;
            var wall = scene["entities"]!.AsArray().First(e=>e!["id"]!.ToString()=="screen")!;
            wall["components"]!["engine.collision3d"]!["center"]!["x"] = -3;
            File.WriteAllText(Path.Combine(dir.FullName,"dawn.json"),scene.ToJsonString());
            string Edited(string name) => name=="dawn.json" ?
                File.ReadAllText(Path.Combine(dir.FullName,name)) : Read(name);
            var levels = SceneList.Parse(Read("list.json"),Edited)!;
            var updated = Loom.FromScenes(levels,s=>new Loom(s));
            foreach (var segment in tape.Segments)
                for (int i=0; i<segment.Ticks; i++) updated.Step(segment.Input);
            session.Replace!(updated,tape);
            session.Step(keys,new(Z:1));
            Check(session.Current()==updated && original.Tick==2 && updated.Tick==3 && tape.Ticks==3,
                "replaced session");
            Check(updated.Get("screen").P.X==-3 && Math.Abs(updated.P.Z+.4f)<.0001f,"new layout and speed");
            session.Closed!();
        }
        finally
        {
            Environment.SetEnvironmentVariable("DRIFTLOOM_HOME",home);
            dir.Delete(true);
        }
    }
}
