using System.Text.Json;

namespace Engine.Tests;

public sealed partial class TraceTests
{
    [Fact]
    public void equal() => CheckGrowth(false);

    [Fact]
    public void changed() => CheckGrowth(true);

    private void CheckGrowth(bool mismatch)
    {
        double[] Measure(int n)
        {
            string a = new('a', 64), b = new('b', 64);
            foreach (string path in new[] { Before, After })
            {
                using var file = File.CreateText(path);
                file.WriteLine(JsonSerializer.Serialize(new
                {
                    format = 1, engineVersion = "1", gameVersion = "1", sceneHash = a,
                    tickRate = 60, seed = (long?)null,
                    selection = new { from = 1, to = n, every = 1, entity = (string?)null, fields = Array.Empty<string>() }
                }));
                for (int t = 1; t <= n; ++t)
                {
                    var hash = mismatch && path == After && t == 1 ? b : a;
                    file.WriteLine($$"""{"tick":{{t}},"hash":"{{hash}}","entities":[],"resources":{},"input":0}""");
                }
                file.WriteLine($$"""{"tick":{{n}},"reason":"range"}""");
            }

            int code = mismatch ? 1 : 0;
            Diff(code);
            var bytes = new double[10];
            for (int i = 0; i < bytes.Length; i++)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                var result = Diff(code);
                bytes[i] = GC.GetAllocatedBytesForCurrentThread() - start;
                Assert.Equal(n, result["comparedTicks"]!.GetValue<int>());
                if (mismatch) Assert.Equal(1, result["tick"]!.GetValue<int>());
                else Assert.Equal(n, result["lastEqualTick"]!.GetValue<int>());
            }
            return bytes;
        }

        var small = Measure(512);
        var large = Measure(2048);
        var ratios = large.Zip(small, (l, s) => l / s).ToArray();
        string name = mismatch ? "changed" : "equal";
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, $"pilot-{name}.json"),
                          JsonSerializer.Serialize(ratios));
        Assert.All(ratios, ratio => Assert.InRange(ratio, 0, 6));
    }
}
