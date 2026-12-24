namespace Engine.Core;

/// <summary>One in-flight load per key. Cancelling an acquisition never cancels other waiters.</summary>
public sealed class AssetCache<T>(Func<string, Task<T>> load) where T : class, IDisposable
{
    private sealed class Entry(Func<Task<T>> factory)
    {
        public readonly Lazy<Task<T>> Task = new(factory);
        public int References;
    }

    public sealed class Lease : IDisposable
    {
        private Action? _release;
        private readonly T _value;
        internal Lease(T value, Action release) => (_value, _release) = (value, release);
        public T Value => _release == null ? throw new ObjectDisposedException(nameof(Lease)) : _value;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private readonly Dictionary<string, Entry> _entries = [];
    private readonly Lock _gate = new();

    public async Task<Lease> AcquireAsync(string id, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        cancellation.ThrowIfCancellationRequested();
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out entry!))
                _entries.Add(id, entry = new Entry(() => load(id)));
            entry.References++;
        }
        Task<T>? operation = null;
        try
        {
            operation = entry.Task.Value;
            var value = await operation.WaitAsync(cancellation).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(value);
            return new Lease(value, () => Release(id, entry, value));
        }
        catch
        {
            // Keep this reference until the loader completes, even if this waiter left early.
            if (operation == null) Release(id, entry, null);
            else _ = operation.ContinueWith(t =>
            {
                _ = t.Exception;
                Release(id, entry, t.IsCompletedSuccessfully ? t.Result : null);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private void Release(string id, Entry entry, T? value)
    {
        lock (_gate)
        {
            if (--entry.References != 0) return;
            _entries.Remove(id);
        }
        value?.Dispose();
    }
}
