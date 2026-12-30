namespace Driftloom;

public sealed partial class Loom
{
    public Passport Progress() => new(Finished ? 1 : Playing ? Level.Stage : T.Continue,
        Finished ? 0 : T.Extra, Finished ? 0 : T.Falls, Finished ? 0 : T.Caught,
        T.Volume, T.Speed, T.Invert, T.Korean);

    public static bool Valid(Passport? p) => p is { Stage: >=1 and <=3, Volume: >=0 and <=5,
        Speed: >=1 and <=3, Caught: >=0, Falls: >=0, Extra: >=0 } && p.Extra <= (p.Stage-1)*2;

    bool InMenu(Intent input)
    {
        var t = T;
        var s = S;
        if (Tick == 0 && input.Load is Passport p && Valid(p))
        {
            t.Continue = p.Stage;
            t.Extra = p.Extra;
            t.Caught = p.Caught;
            t.Falls = p.Falls;
            t.Volume = p.Volume;
            t.Speed = p.Speed;
            t.Invert = p.Invert;
            t.Korean = p.Korean;
        }
        if (input.Warning is bool warning) t.Warning = warning;
        if (input.Pad || input.X != 0 || input.Z != 0 || input.Accept || input.Jump || input.Use ||
            input.Cycle || input.Pick != null || input.Pause || input.Menu != 0 || input.Adjust != 0)
            t.Pad = input.Pad;

        if (Level.Stage == 0)
        {
            if (input.Accept) RequestScene(Rooms[t.Continue]);
            return true;
        }
        if (Finished) return true;
        s.Map = input.Map && !s.Paused && !input.Pause;
        if (s.Map) return true;
        if (input.Pause || input.Back && s.Paused)
        {
            s.Paused = !s.Paused;
            s.Menu = 0;
            Clock.ScalePercent = s.Paused ? 0 : 100;
            return true;
        }
        if (!s.Paused) return false;
        s.Menu = (s.Menu + Math.Sign(input.Menu) + 6) % 6;
        int change = Math.Sign(input.Adjust);
        if (change == 0 && !input.Accept) return true;
        switch (s.Menu)
        {
            case 0 when input.Accept:
                s.Paused = false;
                Clock.ScalePercent = 100;
                break;
            case 1 when input.Accept: RequestScene(Rooms[Level.Stage]); break;
            case 2: t.Volume = Math.Clamp(t.Volume + change, 0, 5); break;
            case 3: t.Speed = Math.Clamp(t.Speed + change, 1, 3); break;
            case 4: t.Invert = !t.Invert; break;
            case 5: t.Korean = !t.Korean; break;
        }
        return true;
    }
}
