using ADHDWindows.Core.Display;
using ADHDWindows.Modules.Hardships.Screen;

namespace ADHDWindows.Tests;

public sealed class WeatherArtTests
{
    private static readonly ScreenRect Area = new(0, 0, 1200, 660);

    [Fact]
    public void Fog_and_dusk_fill_the_screen_and_move()
    {
        var fog = new FogArt(Area, new Random(1));
        var before = fog.Pixels.ToArray();
        fog.Step(2);
        Assert.NotEqual(before, fog.Pixels);
        Assert.All(fog.Pixels, pixel => Assert.Equal(0xFFu, pixel >> 24));

        var dusk = new DuskArt(Area, [Area], new Random(1));
        before = [.. dusk.Pixels];
        dusk.Step(2);
        Assert.NotEqual(before, dusk.Pixels);
        Assert.All(dusk.Pixels, pixel => Assert.Equal(0xFFu, pixel >> 24));
    }

    [Fact]
    public void Sight_closes_in_around_the_cursor_and_rings_are_nested()
    {
        var center = new ScreenPoint(600, 330);
        var hole = new SightHole(200, 6, 0.12, new Random(2));
        Assert.True(hole.Radius > 1000, "сначала видно весь экран");
        hole.Step(3);
        Assert.False(hole.Closing);

        var outer = hole.Shape(center, 1.1);
        var inner = hole.Shape(center, 0.74);
        Assert.Contains(inner, row => row.Contains(center));
        Assert.All(inner, row => Assert.Contains(outer, wide => wide.Top == row.Top && wide.Left <= row.Left && wide.Right >= row.Right));
    }

    [Fact]
    public void Eyes_appear_in_the_dark_and_hide_from_the_light()
    {
        var eyes = new DarkEyes(new Random(3));
        var away = new ScreenPoint(-5000, -5000);
        for (var i = 0; i < 1000 && eyes.Step(0.02, Area, away, 110) is null; i++)
        {
        }

        Assert.NotNull(eyes.Step(0.02, Area, away, 110));
        Assert.Null(eyes.Step(0.02, Area, eyes.Position, 110));
    }
}
