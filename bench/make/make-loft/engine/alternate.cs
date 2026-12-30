    int clock, airborne;
    float y0, impulse;
    void Sail() => ferry = 9 - Math.Abs(++clock % 80 - 40) / 10f;
    void Stop() => airborne = 0;
    void Fly(bool jump, bool hold)
    {
        if (jump || airborne == 0 || !hold && impulse - airborne * 20f/30 > 3)
        {
            y0 = p.Y;
            impulse = jump ? 8 : airborne == 0 ? 0 : 3;
            airborne = 0;
        }
        float t = ++airborne / 30f;
        p.Y = y0 + impulse*t - 10*t*t;
    }
