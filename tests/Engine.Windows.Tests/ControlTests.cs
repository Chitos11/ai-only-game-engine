using System.Numerics;
using System.Drawing.Imaging;

namespace Engine.Windows.Tests;

public class ControlTests
{
    [Fact]
    public void HostShortcutsCanBeDisabledWithoutLosingTheirKeyEvents()
    {
        int resets = 0;
        using var window = new GameWindow("keys", new(320, 240), 60, _ => { }, _ => { }, () => resets++)
        {
            CloseKey = null, RestartKey = null
        };
        var down = typeof(GameWindow).GetMethod("OnKeyDown",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        down.Invoke(window, [new KeyEventArgs(Keys.Escape)]);
        down.Invoke(window, [new KeyEventArgs(Keys.R)]);
        Assert.True(window.Pressed(Keys.Escape));
        Assert.True(window.Pressed(Keys.R));
        Assert.Equal(0, resets);
    }

    [Fact]
    public void ActionEdgesCombineKeyboardAndControllerAndAllowRebinding()
    {
        var map = new ActionMap<string>();
        map.Bind("confirm", Keys.Enter, PadButton.A);
        map.Update(new HashSet<Keys> { Keys.Enter }, default);
        Assert.True(map.Pressed("confirm"));
        map.Update(new HashSet<Keys>(), new PadState(PadButton.A, Vector2.Zero));
        Assert.True(map.Down("confirm"));
        Assert.False(map.Pressed("confirm"));
        map.Update(new HashSet<Keys>(), default);
        Assert.True(map.Released("confirm"));
        map.Bind("confirm", Keys.Space);
        map.Update(new HashSet<Keys> { Keys.Enter }, default);
        Assert.False(map.Down("confirm"));
        map.Update(new HashSet<Keys> { Keys.Space }, default);
        Assert.True(map.Pressed("confirm"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Gamepad.Read(4));
        _ = Gamepad.Read(0);
    }

    [Fact]
    public void MenuTracksVisibleRowsAndPointerSelection()
    {
        var menu = new MenuList(8, 3);
        menu.Move(4);
        Assert.Equal(4, menu.Selected);
        Assert.Equal(2, menu.First);
        Assert.Equal(2, menu.HitTest(new(10, 10, 40, 60), new(30, 11)));
        Assert.Equal(-1, menu.HitTest(new(10, 10, 40, 60), new(50, 60)));
        menu.Move(-6);
        Assert.Equal(0, menu.Selected);
        Assert.Equal(0, menu.First);
    }

    [Fact]
    public void ClipRestoresAndArgbAtlasLoadingPreservesTransparency()
    {
        using var image = new Bitmap(5, 3, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(image))
        {
            var canvas = new Canvas2D(graphics);
            using (canvas.Clip(new(1, 1, 2, 2))) canvas.Fill(new(0, 0, 5, 3), Color.Red);
            canvas.Fill(new(4, 0, 1, 1), Color.Lime);
        }
        var pixels = SpritePixels.FromBitmap(image);
        Assert.Equal(5, pixels.Width);
        Assert.Equal(0, pixels.Argb[0]);
        Assert.Equal(Color.Lime.ToArgb(), pixels.Argb[4]);
        Assert.Equal(Color.Red.ToArgb(), pixels.Argb[6]);
    }
}
