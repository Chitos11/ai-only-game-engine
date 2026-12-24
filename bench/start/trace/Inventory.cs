namespace Starter;

internal sealed class Inventory
{
    public int Cargo { get; set; }
    public int Delivered { get; set; }

    public void Receive(int count) => Cargo += count;

    public void Close(int manifest)
    {
        Delivered += manifest;
        Cargo = 0;
    }
}
