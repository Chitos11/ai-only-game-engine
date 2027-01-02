using Engine.Cli;
using Engine.Gpu;
using static SDL3.SDL;

namespace EngineProbe;

// Only the emulated mouse events go through the ordinary engine button path.
internal sealed class ProbeInput
{
    readonly nint window;
    readonly UiLayout layout = UiLayout.Parse("""
        {"format":1,"root":{"kind":"box","name":"screen","children":[
         {"kind":"button","name":"sample","width":600,"height":240,"anchor":"center"}]}}
        """);
    bool finger, mouse;
    public bool Pressed { get; private set; }

    public ProbeInput(nint handle)
    {
        window = handle;
        layout.Arrange(new(1280, 720));
    }

    public bool Pump()
    {
        while (PollEvent(out var ev))
        {
            var kind = (EventType)ev.Type;
            if (kind is EventType.Quit or EventType.Terminating) return false;
            if (kind is EventType.FingerDown or EventType.FingerUp)
                finger = true;
            else if (kind is EventType.MouseButtonDown or EventType.MouseButtonUp)
            {
                if (ev.Button.Button != ButtonLeft) continue;
                mouse |= ev.Button.Which == TouchMouseID;
                GetWindowSize(window, out int w, out int h);
                GetWindowSizeInPixels(window, out int pw, out int ph);
                var point = WindowCoordinates.Pointer(new(ev.Button.X, ev.Button.Y), new(w,h), new(pw,ph), new(1280,720));
                if (kind == EventType.MouseButtonDown) layout.PointerDown(point);
                else
                {
                    layout.PointerUp(point);
                    Pressed |= mouse && layout.TakePress()?.Name == "sample";
                }
            }
            else continue;
            ProbeActivity.Report(new { @event = "touch", kind = kind.ToString(), finger, mouse, pressed = Pressed });
        }
        return true;
    }
}
