using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right, bool Warp = false);
internal sealed record Portal(int X, string Target);

internal sealed partial class Demo
{
    private int State => World.Read<Portal>().Length;

    private static void RegisterGame(ComponentRegistry registry) => registry.Register<Portal>("port.link");

    private static void ValidateLinks(World world, SceneValidation errors)
    {
        foreach (var source in world.Entities.Where(e => e.Has<Portal>()))
        {
            var portal = source.Get<Portal>();
            if (portal.X < 0)
                errors.EntityError(source.Id, "port.link", "Expected a non-negative location.", "x");
        }
    }

    private void Advance(Input input)
    {
        if (!input.Warp) return;
        foreach (var portal in World.Read<Portal>())
        {
            if (portal.X != X) continue;
            Player.X = World.Find(portal.Target).Get<Portal>().X;
            return;
        }
    }
}
