using System.Numerics;

namespace Driftloom;

public sealed partial class Loom
{
    void Carriers()
    {
        foreach (var part in Pieces)
        {
            if (!part.Body.Enabled || part.Kind != "boat") continue;
            var route = part.Info;
            int half = route.Travel + route.Dwell;
            int phase = (route.Phase + 1) % (half * 2);
            int progress = Math.Clamp(phase % half - route.Dwell, 0, route.Travel);
            if (phase >= half) progress = route.Travel - progress;
            if (Carry(part, Along(route, progress))) route.Phase = phase;
        }
    }

    static Vector3 Along(Part route, int elapsed) => elapsed >= route.Travel ? route.To :
        route.From + (route.To - route.From) * ((float)elapsed / route.Travel);

    bool Carry(Piece part, Vector3 destination)
    {
        var delta = destination - part.P;
        if (delta == default) return true;
        var cargo = part.Info.Rider is string id ? Get(id) : null;
        bool aboard = S.Grounded && (S.Support == part.Id || cargo != null && S.Support == cargo.Id);
        bool pinned = false;

        // Check all proposed centers before changing any of them. The
        // platform and its cargo form a single group for this check.
        part.Body.Enabled = false;
        if (cargo != null) cargo.Body.Enabled = false;
        try
        {
            if (Blocked(destination, part.Size) || cargo != null && Blocked(cargo.P + delta, cargo.Size))
                return false;
            pinned = aboard ? Blocked(P + delta, Hero.Size!.Value) :
                HitsHero(destination, part.Size) || cargo != null && HitsHero(cargo.P + delta, cargo.Size);
            if (pinned && part.Kind == "rail") return false;
        }
        finally
        {
            part.Body.Enabled = true;
            if (cargo != null) cargo.Body.Enabled = true;
        }

        Space.Teleport(part.Id, destination);
        if (cargo != null) Space.Teleport(cargo.Id, cargo.P + delta);
        if (pinned) Recover(false);
        else if (aboard) Space.Teleport("hero", P + delta);
        return true;
    }

    bool HitsHero(Vector3 at, Vector3 size) => Space.OverlapBox(at, size, [], "hero") != 0;
    bool Blocked(Vector3 at, Vector3 size) => Space.OverlapBox(at, size, [], "solid") != 0;
}
