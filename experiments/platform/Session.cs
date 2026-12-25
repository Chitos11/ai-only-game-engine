using SDL;
using static SDL.SDL3;
using Engine.Core;
using Relay;

static unsafe class Session
{
    public static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException(SDL_GetError());
    }

    public static void* Need(void* pointer)
    {
        Check(pointer != null);
        return pointer;
    }

    public static SDL_Window* Window(int width = Scene.Width, int height = Scene.Height)
    {
        var window = SDL_CreateWindow("Platform experiment", width, height,
            SDL_WindowFlags.SDL_WINDOW_RESIZABLE);
        Need(window);
        return window;
    }

    public static bool Pump()
    {
        SDL_Event ev;
        while (SDL_PollEvent(&ev))
            if (ev.type == (uint)SDL_EventType.SDL_EVENT_QUIT) return false;
        return true;
    }

    public static SDL_GPUDevice* Device(string driver, bool dxbc = false)
    {
        var props = SDL_CreateProperties();
        Check(props != 0);
        try
        {
            Check(SDL_SetStringProperty(props, "SDL.gpu.device.create.name", driver));
            Check(SDL_SetBooleanProperty(props, driver == "vulkan"
                ? "SDL.gpu.device.create.shaders.spirv" :
                dxbc ? "SDL.gpu.device.create.shaders.dxbc" : "SDL.gpu.device.create.shaders.dxil", true));
            if (driver == "direct3d12")
                Check(SDL_SetBooleanProperty(props, "SDL.gpu.device.create.d3d12.allowtier1resourcebinding", true));
            var device = SDL_CreateGPUDeviceWithProperties(props);
            Need(device);
            return device;
        }
        finally { SDL_DestroyProperties(props); }
    }

    public static string Name(SDL_GPUDevice* device) =>
        SDL_GetStringProperty(SDL_GetGPUDeviceProperties(device), "SDL.gpu.device.name", "unknown") ?? "unknown";

    public static object Probe()
    {
        bool video = SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_VIDEO);
        string? videoReason = video ? null : SDL_GetError();
        var drivers = new List<object>();
        var names = Enumerable.Range(0, SDL_GetNumGPUDrivers()).Select(SDL_GetGPUDriver).OfType<string>();
        foreach (string driver in names.Append("vulkan").Append("direct3d12").Distinct())
        {
            SDL_GPUDevice* device = null;
            try
            {
                if (!video) throw new InvalidOperationException(videoReason);
                device = driver is "vulkan" or "direct3d12" ? Device(driver) :
                    SDL_CreateGPUDevice((SDL_GPUShaderFormat)(SDL_GPU_SHADERFORMAT_METALLIB | SDL_GPU_SHADERFORMAT_MSL), false, driver);
                Need(device);
                drivers.Add(new { driver, available = true, device = Name(device), formats = SDL_GetGPUShaderFormats(device).ToString() });
            }
            catch (InvalidOperationException e)
            {
                drivers.Add(new { driver, available = false, reason = Program.Safe(e.Message) });
            }
            finally { if (device != null) SDL_DestroyGPUDevice(device); }
        }
        bool audio = SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
        string? soundError = audio ? null : Program.Safe(SDL_GetError());
        int outputs = 0, pads = 0;
        if (audio) SDL_free(SDL_GetAudioPlaybackDevices(&outputs));
        bool input = SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_GAMEPAD);
        string? padError = input ? null : Program.Safe(SDL_GetError());
        if (input) SDL_free(SDL_GetGamepads(&pads));
        int v = SDL_GetVersion();
        return new
        {
            ok = true, os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, sdl = $"{v/1000000}.{v/1000%1000}.{v%1000}",
            revision = SDL_GetRevision(), video = video ? SDL_GetCurrentVideoDriver() : null,
            gpu = drivers,
            audio = new { supported = audio, driver = audio ? SDL_GetCurrentAudioDriver() : null, outputs,
                reason = soundError ?? (outputs == 0 ? "No playback devices enumerated" : null) },
            gamepads = new { supported = input, count = pads,
                reason = padError ?? (pads == 0 ? "No gamepads detected" : null) }
        };
    }

    static void Pad()
    {
        var desc = new SDL_VirtualJoystickDesc
        {
            version = (uint)sizeof(SDL_VirtualJoystickDesc), type = (ushort)SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD,
            naxes = 6, nbuttons = 15, button_mask = 0x7fff, axis_mask = 0x3f
        };
        var id = SDL_AttachVirtualJoystick(&desc);
        Check(id != 0);
        var pad = SDL_OpenGamepad(id);
        try
        {
            Need(pad);
            var joystick = SDL_GetGamepadJoystick(pad);
            Need(joystick);
            foreach (short axis in new short[] { 12345, -23456, 0 })
            {
                Check(SDL_SetJoystickVirtualButton(joystick, 0, axis != 0));
                Check(SDL_SetJoystickVirtualAxis(joystick, 0, axis));
                SDL_UpdateGamepads();
                bool pressed = SDL_GetGamepadButton(pad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH);
                if (pressed != (axis != 0) || SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX) != axis)
                    throw new InvalidDataException("Virtual pad input differs");
            }
        }
        finally
        {
            if (pad != null) SDL_CloseGamepad(pad);
            SDL_DetachVirtualJoystick(id);
        }
    }

    // Deterministic float PCM fixtures. Exercise two overlapping effects over a repeating background.
    static int Audio()
    {
        const int count = 2048;
        var spec = new SDL_AudioSpec { format = SDL_AUDIO_F32, channels = 2, freq = 48000 };
        var stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, null, 0);
        Need(stream);
        try
        {
            if (SDL_GetCurrentAudioDriver() != "dummy") throw new InvalidDataException("Expected dummy audio");
            float[] mix = new float[count], track = new float[count], a = new float[count], b = new float[count];
            for (int i = 0; i < count; i++)
            {
                track[i] = i % 16 < 8 ? 0.125f : -0.125f;
                a[i] = i < 1200 ? 0.5f : 0;
                b[i] = i is >= 600 and < 1600 ? -0.25f : 0;
            }
            fixed (float* dst = mix)
            {
                foreach (var source in new[] { track, a, b })
                    fixed (float* src = source)
                        Check(SDL_MixAudio((byte*)dst, (byte*)src, SDL_AUDIO_F32, count * sizeof(float), 0.5f));
                for (int i = 0; i < count; i++)
                    if (mix[i] != (track[i] + a[i] + b[i]) / 2)
                        throw new InvalidDataException($"Mismatch at audio sample {i}");
                Check(SDL_PutAudioStreamData(stream, (nint)dst, count * sizeof(float)));
            }
            Check(SDL_FlushAudioStream(stream));
            Check(SDL_ResumeAudioStreamDevice(stream));
            if (!SpinWait.SpinUntil(() => SDL_GetAudioStreamQueued(stream) == 0, 3000))
                throw new InvalidOperationException("Dummy playback stalled");
            return count;
        }
        finally { SDL_DestroyAudioStream(stream); }
    }

    static object WindowChecks(SDL_Window* window)
    {
        bool Flag(SDL_WindowFlags flag) => (SDL_GetWindowFlags(window) & flag) != 0;
        bool Sync() { bool ok = SDL_SyncWindow(window); Pump(); return ok; }
        int w, h;
        bool resize = SDL_SetWindowSize(window, 400, 256) && Sync() &&
            SDL_GetWindowSize(window, &w, &h) && w == 400 && h == 256;
        bool enter = SDL_SetWindowFullscreen(window, true) && Sync() && Flag(SDL_WindowFlags.SDL_WINDOW_FULLSCREEN);
        bool leave = SDL_SetWindowFullscreen(window, false) && Sync() && !Flag(SDL_WindowFlags.SDL_WINDOW_FULLSCREEN);
        bool minimize = SDL_MinimizeWindow(window) && Sync() && Flag(SDL_WindowFlags.SDL_WINDOW_MINIMIZED);
        bool restore = SDL_RestoreWindow(window) && Sync() && !Flag(SDL_WindowFlags.SDL_WINDOW_MINIMIZED);
        return new { resize, enter, leave, minimize, restoredAfterMinimize = minimize && restore };
    }

    public static object Verify()
    {
        Check(SDL_SetHint("SDL_AUDIO_DRIVER", "dummy"));
        Check(SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1"));
        Check(SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_GAMEPAD | SDL_InitFlags.SDL_INIT_AUDIO));
        Pad();
        int samples = Audio();
        string data = Path.Combine(AppContext.BaseDirectory, "data");
        var tape = Replay<Move>.Read(Path.Combine(data, "win.json"));
        RelayGame ReplayGame(bool pump)
        {
            var game = RelayGame.Load(Path.Combine(data, "level.json"));
            foreach (var segment in tape.Inputs)
                for (int i = 0; i < segment.Ticks && !game.Finished; i++)
                {
                    if (pump && !Pump()) throw new InvalidOperationException("Window closed");
                    game.Step(segment.Input);
                }
            return game;
        }

        var reference = ReplayGame(false);
        var window = Window();
        try
        {
            var changes = WindowChecks(window);
            var game = ReplayGame(true);
            string hash = game.StateHash();
            bool sameHash = hash == reference.StateHash();
            if (game.Tick != 535 || game.Status != Outcome.Won || !sameHash)
                throw new InvalidDataException("RELAY diverged");
            return new { ok = true, pad = true, audio = true, samples, changes, game.Tick, status = "won", sameHash, hash };
        }
        finally { SDL_DestroyWindow(window); }
    }
}
