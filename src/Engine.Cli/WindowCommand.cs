using Engine.Core;

namespace Engine.Cli;

/// <summary>Default interactive renderer when provided. Desktop views remain explicitly selectable.</summary>
public sealed record WindowCommand<TGame, TInput>(string Name,
    Func<TGame, bool, Action<string>, IPlayWindow<TGame, TInput>> Open) where TInput : struct
{
    internal System.Drawing.Size? Canvas { get; init; }
    internal bool RegistersScene { get; init; }
}

public interface IPlayWindow<TGame, TInput> : IDisposable where TInput : struct
{
    TGame Game { get; }
    string Driver { get; }
    string Device { get; }
    bool Vsync { get; }
    void Play(Recording<TInput>? tape);
}
