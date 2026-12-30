    float velocity, speed = 3;
    void Sail()
    {
        ferry = Math.Clamp(ferry + speed/30, 5, 9);
        if (ferry >= 8.9999f || ferry <= 5.0001f) speed = -speed;
    }
    void Stop() => velocity = 0;
    void Fly(bool jump, bool hold)
    {
        if (jump) velocity = 8;
        else if (!hold) velocity = Math.Min(velocity, 3);
        velocity -= 20f/30;
        p.Y += velocity/30;
    }
