using System.Text.Json.Serialization;

namespace Engine.Core;

[method: JsonConstructor]
public readonly record struct Segment<TInput>(int Ticks, TInput Input) where TInput : struct;

/// <summary>One input per simulated tick. Adjacent identical inputs share one segment.</summary>
public sealed class Recording<TInput> where TInput : struct
{
    private readonly List<Segment<TInput>> _segments = [];
    public IReadOnlyList<Segment<TInput>> Segments { get; }
    public long Ticks { get; private set; }

    public Recording() => Segments = _segments.AsReadOnly();

    public void Append(TInput input)
    {
        if (_segments.Count > 0 && _segments[^1].Ticks < int.MaxValue &&
            EqualityComparer<TInput>.Default.Equals(_segments[^1].Input, input))
            _segments[^1] = new(_segments[^1].Ticks + 1, input);
        else
            _segments.Add(new(1, input));
        Ticks++;
    }

    public void Clear()
    {
        _segments.Clear();
        Ticks = 0;
    }
}
