namespace Starter;

internal sealed class Manifest(Inventory stock)
{
    private readonly int _quantity = stock.Cargo;

    public void Depart(Inventory stock) => stock.Close(_quantity);
}
