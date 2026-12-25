using System.Numerics;

readonly record struct Sprite(int Texture, int Layer, int Order, Matrix3x2 Model);

sealed class Scene
{
    public const int Width = 320, Height = 192, Size = 64;
    public const uint Clear = 0xff102030;
    public static readonly int[][] Images = [Image(0), Image(1)];
    public readonly Sprite[] Sprites;

    static int[] Image(int index)
    {
        var pixels = new int[Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                bool mark = x < 12 || y < 8 || x > 42 && y > 39;
                uint color = index == 0 ? (mark ? 0xecffbe38 : 0xa6d52e62) : (mark ? 0xff1946bf : 0x8928edc0);
                pixels[y * Size + x] = unchecked((int)color);
            }
        return pixels;
    }

    public Scene(int count, bool reverse, int width = Width, int height = Height)
    {
        var random = new Random(271828);
        Sprites = new Sprite[count];
        for (int i = 0; i < count; i++)
        {
            // Force overlap and a flip in both the small capture and the stress scene.
            int layer = i < 2 ? 1 - i : random.Next(2, 6);
            float scale = i < 2 ? 1.7f : count > 1000 ? 0.0625f : 0.25f;
            float angle = i < 2 ? (i == 0 ? 0.34f : -0.19f) : random.NextSingle() * 3;
            var center = i < 2 ? new Vector2(width / 2 - 10 + i * 24, height / 2 + 2) :
                new Vector2(random.Next(12, width - 12), random.Next(12, height - 12));
            var model = Matrix3x2.CreateTranslation(-Size / 2, -Size / 2)
                * Matrix3x2.CreateScale((i & 1) == 0 ? -scale : scale, scale)
                * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(center);
            Sprites[i] = new(layer % 2, reverse ? -layer : layer, i, model);
        }
    }

    public static Matrix3x2 Camera(int frame) =>
        Matrix3x2.CreateTranslation(-3.25f + 2 * MathF.Sin(frame * 0.025f), 1.75f);
}

interface IRenderer : IDisposable
{
    string DeviceName { get; }
    int DrawCalls { get; }
    double CompileMs { get; }
    long WaitTicks { get; }
    string? DriverVersion => null;
    bool Frame(Scene scene, int frame);
    byte[] Read();
}
