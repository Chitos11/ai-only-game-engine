using System.Numerics;

namespace Driftloom;

public sealed partial class Loom
{
    // A pointer is converted to an ID at input time. Playback depends only
    // on the ID and on the hero's sight line, never on the render camera.
    public string Pick(Vector2 pixel)
    {
        var (origin, ray) = Camera().ScreenRay(pixel, 960, 540);
        string? id = Space.Raycast(origin, ray * 40, "solid")?.Target.Entity;
        return id != null && Eligible(Get(id)) ? id : "";
    }

    public bool Eligible(Piece piece)
    {
        if (piece.Kind != "rail" || !piece.Body.Enabled) return false;
        var delta = piece.P - Focus;
        if (delta.LengthSquared() > 144 || Vector3.Dot(Forward, delta) <= 0) return false;
        return Space.Raycast(Focus, delta, "solid")?.Target.Entity == piece.Id;
    }

    void Choose(Intent input)
    {
        string? previous = input.Pick ?? S.Selected;
        Piece? first = null, choice = null, next = null;
        foreach (var part in Pieces)
        {
            if (!Eligible(part)) continue;
            first ??= part;
            if (choice != null) next ??= part;
            if (part.Id == previous) choice = part;
        }
        if (input.Cycle) choice = next ?? first;
        S.Selected = choice?.Id;
        if (input.Use && choice != null && !choice.Info.Active)
        {
            choice.Info.Active = true;
            Sound(Cue.Rail);
        }
        foreach (var part in Pieces)
        {
            var route = part.Info;
            if (part.Kind != "rail" || !part.Body.Enabled || !route.Active) continue;
            int step = route.Phase + (route.Reverse ? -1 : 1);
            if (!Carry(part, Along(route, step))) route.Active = false;
            else
            {
                route.Phase = step;
                if (step != 0 && step != route.Travel) continue;
                route.Reverse = !route.Reverse;
                route.Active = false;
            }
        }
    }
}
