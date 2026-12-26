static class Png
{
    public static void Save(string name, Scene scene, byte[] rgba)
    {
        using var output = File.Create(name);
        Engine.Gpu.Png.Write(output, scene.Width, scene.Height, rgba);
    }
}
