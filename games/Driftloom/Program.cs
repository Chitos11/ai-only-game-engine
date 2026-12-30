using Engine.Gpu;
using System.Text.Json.Nodes;
using Driftloom;
using Engine.Cli;
using Engine.ThreeD;

var app = new GameCli<Loom, Intent>
{
    DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "list.json"),
    Load = file => new Loom(File.ReadAllText(file)),
    LoadSceneText = (text, _) => new Loom(text),
    Controls = Session.Controls,
    Sounds = Session.Sounds,
    Ui = Session.Ui,
    DrawFrame = Session.Frame,
    Render = Offscreen.Command<Loom>((device, game) => device.RegisterScene("island",960,540,game.Draw)),
    Window = SdlWindow.Command<Loom,Intent>("Driftloom", Session.Canvas, Session.Controls, Session.Start, Session.Sounds.Load,
        registerScene:(device,current) => device.RegisterScene("island",960,540,view=>current().Draw(view))),
    RegisterComponents = Loom.Register,
    Collision = CollisionQuery3D.Read<Intent>,
    Inspect = (game, _) => game.Inspect()
};
if (args.FirstOrDefault() != "validate") return app.RunApp(args);

// The CLI identifies scenes by name. Add their file names to diagnostics.
var errors = new StringWriter();
int code = app.RunApp(args, error: errors);
if (code != 0)
{
    string message = errors.ToString();
    try
    {
        int option = Array.IndexOf(args, "--scene");
        string path = option >= 0 && option+1 < args.Length ? args[option+1] : app.DefaultScene;
        if (JsonNode.Parse(message) is JsonObject report && report["errors"] is JsonArray issues)
        {
            var files = JsonNode.Parse(File.ReadAllText(path))?["scenes"] as JsonObject;
            foreach (var issue in issues.OfType<JsonObject>())
            {
                var scene = issue["scene"]?.ToString();
                issue["file"] = scene == null ? Path.GetFileName(path) :
                    files?[scene]?.ToString() ?? Path.GetFileName(path);
            }
            message = report.ToJsonString();
        }
    }
    catch (Exception e) when (e is IOException or System.Text.Json.JsonException or
        InvalidOperationException or UnauthorizedAccessException) { /* Preserve the original diagnostic. */ }
    Console.Error.Write(message);
}
return code;
