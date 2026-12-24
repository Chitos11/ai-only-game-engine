using System.Text.Json;

namespace Starter;

internal sealed partial class Demo
{
    private sealed record Slot(int X, int Y, int Turn, int Drone, int Heading, int A, int B,
                               int Score, bool Taken, bool Won, bool Lost);

    public void WriteSlot(string path)
    {
        var slot = new Slot(Player.X, Player.Y, Round.Turn, Enemy.X, Round.Heading, A.X, B.X,
                            Score, Star.Taken, Won, Lost);
        File.WriteAllText(path, JsonSerializer.Serialize(slot));
    }

    public void ReadSlot(string path)
    {
        var slot = JsonSerializer.Deserialize<Slot>(File.ReadAllText(path))!;
        Player.Set(slot.X, slot.Y);
        Enemy.X = slot.Drone;
        Round.Heading = slot.Heading;
        Round.Turn = slot.Turn;
        A.X = slot.A;
        B.X = slot.B;
        Round.Score = slot.Score;
        Star.Taken = slot.Taken;
        Round.Won = slot.Won;
        Round.Lost = slot.Lost;
    }
}
