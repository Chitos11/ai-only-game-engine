using System.Numerics;
using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>Deterministic streams for one world, or for an independent presentation session.</summary>
public sealed class RandomStreams
{
    public const long MaxSeed = (1L << 53) - 1;

    [ComponentRange(0, MaxSeed)]
    public long Seed { get; }

    [JsonInclude]
    private Dictionary<string, uint[]> Streams { get; }

    public static void Register(ComponentRegistry registry) =>
        registry.RegisterResource<RandomStreams>("engine.random", runtimeOnly: true);

    public RandomStreams(long seed) : this(seed, []) { }

    [JsonConstructor]
    private RandomStreams(long seed, Dictionary<string, uint[]> streams)
    {
        if (seed is < 0 or > MaxSeed)
            throw new ArgumentOutOfRangeException(nameof(seed), $"Expected a seed from 0 to {MaxSeed}.");
        ArgumentNullException.ThrowIfNull(streams);
        foreach (var (name, state) in streams)
        {
            ValidateName(name);
            // The all-zero state would never advance, including during rejection sampling.
            if (state is not { Length: 4 } || (state[0] | state[1] | state[2] | state[3]) == 0)
                throw new InvalidDataException($"Invalid engine.random state for '{name}'.");
        }
        Seed = seed;
        Streams = streams;
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!char.IsAsciiLetterLower(name[0]) || name.AsSpan().ContainsAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789_"))
            throw new ArgumentException("Expected a stream name matching [a-z][a-z0-9_]*.", nameof(name));
    }

    /// <summary>Handles with the same name share a sequence. Only a draw adds it to the snapshot.</summary>
    public Stream GetStream(string name)
    {
        ValidateName(name);
        return new Stream(this, name);
    }

    private uint[] InitialState(string name)
    {
        unchecked
        {
            // FNV-1a over UTF-8. Every validated character is exactly one ASCII byte.
            ulong hash = 14695981039346656037UL;
            foreach (char c in name) hash = (hash ^ (byte)c) * 1099511628211UL;
            ulong x = (ulong)Seed ^ hash;
            ulong a = SplitMix64(ref x);
            ulong b = SplitMix64(ref x);
            return [(uint)a, (uint)(a >> 32), (uint)b, (uint)(b >> 32)];
        }
    }

    private static ulong SplitMix64(ref ulong x)
    {
        unchecked
        {
            ulong z = x += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public readonly struct Stream
    {
        private readonly RandomStreams _owner;
        private readonly string _name;

        internal Stream(RandomStreams owner, string name) => (_owner, _name) = (owner, name);

        /// <summary>Copy the four xoshiro128** words without consuming a draw.</summary>
        public uint[] GetState() => _owner.Streams.TryGetValue(_name, out var state)
            ? (uint[])state.Clone() : _owner.InitialState(_name);

        public uint NextUInt32()
        {
            if (!_owner.Streams.TryGetValue(_name, out var s))
            {
                s = _owner.InitialState(_name);
                _owner.Streams.Add(_name, s);
            }

            // xoshiro128** uses wrapping 32-bit multiplication and fixed-width rotations.
            uint result = unchecked(BitOperations.RotateLeft(s[1] * 5, 7) * 9);
            uint t = s[1] << 9;
            s[2] ^= s[0];
            s[3] ^= s[1];
            s[1] ^= s[2];
            s[0] ^= s[3];
            s[2] ^= t;
            s[3] = BitOperations.RotateLeft(s[3], 11);
            return result;
        }

        /// <summary>Draw uniformly from [min, max), even when the width exceeds int.MaxValue.</summary>
        public int NextInt(int min, int max)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(max, min);
            long width = (long)max - min;
            long threshold = ((1L << 32) - width) % width;
            uint word;
            do word = NextUInt32(); while (word < threshold);
            return (int)(min + word % width);
        }

        public float NextFloat() => (NextUInt32() >> 8) * (1f / (1 << 24));

        public void Shuffle<T>(IList<T> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            for (int i = items.Count - 1; i > 0; i--)
            {
                int j = NextInt(0, i + 1);
                (items[i], items[j]) = (items[j], items[i]);
            }
        }
    }
}
