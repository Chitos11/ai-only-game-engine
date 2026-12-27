namespace Engine.Tests;

public class AllocationCheckTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    public void StopsAtFirstZeroAndLogsOnlyRetries(int nonzero, int expected)
    {
        int calls = 0;
        var messages = new List<string>();
        AllocationCheck.Zero(() => ++calls <= nonzero ? 8 * calls : 0, messages.Add);
        Assert.Equal(expected, calls);
        if (nonzero == 0) Assert.Empty(messages);
        else
        {
            var message = Assert.Single(messages);
            Assert.Contains(nameof(StopsAtFirstZeroAndLogsOnlyRetries), message);
            Assert.Contains(nonzero == 1 ? "[8, 0]" : "[8, 16, 0]", message);
        }
    }

    [Fact]
    public void PersistentAllocationReportsAllThreeCounts()
    {
        int calls = 0;
        var messages = new List<string>();
        var error = Assert.Throws<InvalidOperationException>(() =>
            AllocationCheck.Zero(() => 8 * ++calls, messages.Add));
        Assert.Equal(3, calls);
        Assert.Equal(error.Message, Assert.Single(messages));
        Assert.Contains(nameof(PersistentAllocationReportsAllThreeCounts), error.Message);
        Assert.Contains("[8, 16, 24]", error.Message);
    }
}
