using System.Runtime.CompilerServices;

internal static class AllocationCheck
{
    // The runner can occasionally allocate on the measuring thread. Each call must
    // prepare fresh state and warm it up outside the identical measured interval.
    // A process-wide first-use allocation can evade retries. GpuProbe checks the
    // first volume change in a new process once, without this helper.
    public static void Zero(Func<long> measure, Action<string> log, string context = "",
        [CallerMemberName] string test = "")
    {
        Span<long> bytes = stackalloc long[3];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = measure();
            if (bytes[i] != 0 && i + 1 < bytes.Length) continue;
            if (i == 0) return;

            string message = $"Allocation attempts {test}{context} [{string.Join(", ", bytes[..(i + 1)].ToArray())}] bytes";
            log(message);
            if (bytes[i] != 0) throw new InvalidOperationException(message);
            return;
        }
    }
}
