using Engine.Core;
using Engine.Gpu;

internal static class Probe
{
    internal static Func<Counter, Recording<Keys>?, Action<string>, PlaySession<Counter, Keys>> Wrap(
        Func<Counter, Recording<Keys>?, Action<string>, PlaySession<Counter, Keys>> start)
    {
        string root = Environment.GetEnvironmentVariable("COUNTER_HOME")!;
        string path = Path.Combine(root, "save.json");
        return (game, tape, sound) =>
        {
            // CLI error JSON carries no hash. Capture the live state even if opening fails.
            void Capture() => File.WriteAllText(Path.Combine(root, "live.hash"), game.StateHash());
            Capture();
            var session = start(game, tape, sound);
            return session with
            {
                Step = (state, keys) =>
                {
                    if (game.Tick == 2 && Directory.Exists(path)) Directory.Delete(path);
                    session.Step(state, keys);
                    if (game.Tick <= 2) Capture();
                },
                Closed = () =>
                {
                    File.AppendAllText(Path.Combine(root, "closed.log"), "x");
                    session.Closed!();
                }
            };
        };
    }
}
