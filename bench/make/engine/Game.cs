using System.Text.Json;
using Engine.Rendering;
using Starter;

partial class Game
{
    public void Start(JsonElement start) { }
    public object Step(JsonElement input) => new { };
    public object Controls(Input keys, long tick) => new { };
    public void Draw(Frame2D frame, JsonElement state) { }
}
