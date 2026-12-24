using Engine.Core;

namespace Starter;

// Each crate received through the dispatch tick belongs to that shipment.
// Undispatched crates stay aboard until the next dispatch.
internal readonly record struct Input(bool Right, int Receive = 0, bool Dispatch = false);

internal sealed partial class Demo
{
    private Inventory State => World.GetResource<Inventory>();
    private static void RegisterGame(ComponentRegistry registry) =>
        registry.RegisterResource<Inventory>("shift.inventory", runtimeOnly: true);

    private void StartRound() => World.AddResource(new Inventory());

    private void Advance(Input input)
    {
        var shipment = new Manifest(State);
        State.Receive(input.Receive);
        if (input.Dispatch) shipment.Depart(State);
    }
}
