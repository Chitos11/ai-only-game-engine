using Engine.Core;

namespace Engine.Cli;

/// <summary>Optional 3D frame inspection. The game supplies the implementation from Engine.Models.</summary>
public abstract class SceneSource<TGame>
{
    internal SceneSource() { }
    internal abstract object Query(TGame game, World world, long tick, Dictionary<string, string> options,
        Func<Action, bool> record);
}
