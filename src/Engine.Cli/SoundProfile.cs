using Engine.Core;

namespace Engine.Cli;

/// <summary>Emit playback requests in order after the game finishes an update.</summary>
public delegate void SoundRule<in TGame>(TGame game, Action<string> emit);

/// <summary>The rule factory captures a fresh baseline for each new, restarted or resumed game.</summary>
public sealed class SoundProfile<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    private readonly string _file;
    private readonly Func<TGame, SoundRule<TGame>> _start;
    internal IReadOnlyList<string> Names { get; }

    /// <summary>Pure selection at initialization and after each completed step. Null means silence.</summary>
    public Func<TGame, string?>? Music { get; init; }
    public Action<string, TGame, Action<string>>? OnEnter { get; init; }

    public SoundProfile(string file, string[] names, Func<TGame, SoundRule<TGame>> start)
    {
        if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct().Count() != names.Length)
            throw new ArgumentException("Register distinct, non-blank sound names.", nameof(names));
        _file = file;
        Names = Array.AsReadOnly(names.ToArray());
        _start = start;
    }

    public IReadOnlyDictionary<string, string> Load() => Assets();
    internal string Manifest => GameData.Resolve(_file);
    internal SoundAssets Assets() => SoundFiles.Load(Manifest, Names);

    public Session Start(TGame game) => new(this, game);

    public sealed class Session
    {
        private readonly TGame _game;
        private readonly SoundProfile<TGame, TInput> _profile;
        private SoundRule<TGame> _rule;
        private readonly Action<string> _emit;
        private readonly List<string> _requests = [];
        private long _lastTick;
        private string? _scene;
        public string? Music { get; private set; }

        internal Session(SoundProfile<TGame, TInput> profile, TGame game)
        {
            _game = game;
            _profile = profile;
            _lastTick = game.Tick;
            _scene = game.Scene;
            _emit = name =>
            {
                if (!profile.Names.Contains(name))
                    throw new InvalidOperationException($"Unregistered sound '{name}'.");
                _requests.Add(name);
            };
            try
            {
                string? before = Hash();
                _rule = profile._start(game);
                Music = profile.Music?.Invoke(game);
                CheckState(_lastTick, before);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new GameFailure(ex, _lastTick, "sound");
            }
        }

        // As for frame queries, a legacy game with unregistered state can still run.
        private string? Hash()
        {
            try { return _game.StateHash(); }
            catch (InvalidDataException) when (_profile.Music == null) { return null; }
        }

        private void CheckState(long tick, string? before)
        {
            if (_game.Tick != tick || before != null && _game.StateHash() != before)
                throw new InvalidOperationException("The sound rule changed the game state.");
        }

        /// <summary>Call after each Step. Consume the list before the next call.</summary>
        /// <param name="checkpoint">Check registered state on this tick even between periodic window checks.</param>
        public IReadOnlyList<string> Collect(bool checkpoint = false)
        {
            long tick = _game.Tick;
            if (tick == _lastTick) return Array.Empty<string>();
            try
            {
                if (tick != _lastTick + 1)
                    throw new InvalidOperationException("Collect sounds after each update and restart the session on load.");
                bool entering = _game.Scene != null && _game.SceneStartTick == tick;
                bool check = entering || checkpoint || tick == 1 || tick % _game.TickRate == 0 || _game.Finished;
                string? before = check ? Hash() : null;
                _requests.Clear();
                if (entering)
                {
                    _rule = _profile._start(_game);
                    _profile.OnEnter?.Invoke(_scene!, _game, _emit);
                }
                else _rule(_game, _emit);
                _scene = _game.Scene;
                Music = _profile.Music?.Invoke(_game);
                CheckState(tick, before);
                _lastTick = tick;
                return _requests;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new GameFailure(ex, tick, "sound");
            }
        }
    }
}
