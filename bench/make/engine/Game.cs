using System.Text.Json;
using static SDL3.SDL;

partial class Game
{
    public void Start(JsonElement start) { }
    public object Step(JsonElement input) => new { };
    public object Controls(HashSet<Keycode> keys, long tick) => new { };
    public void Draw(nint canvas, JsonElement state) { }
}
