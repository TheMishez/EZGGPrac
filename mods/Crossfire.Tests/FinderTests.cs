using System.Numerics;
using EZGGCrossfire;
using Xunit;

/// <summary>Flat ground with tall axis-aligned boxes on it.</summary>
internal sealed class Boxes(params (float x0, float y0, float x1, float y1)[] boxes) : IWorld
{
    public float? Block(Vector3 a, Vector3 b) => Hit(a, b, 0);

    private float? Hit(Vector3 a, Vector3 b, float grow)
    {
        float? best = null;
        var d = b - a;
        foreach (var (x0, y0, x1, y1) in boxes)
        {
            float t0 = 0, t1 = 1;
            if (!Clip(a.X, d.X, x0 - grow, x1 + grow, ref t0, ref t1) || !Clip(a.Y, d.Y, y0 - grow, y1 + grow, ref t0, ref t1)) continue;
            var length = t0 * d.Length();
            if (best == null || length < best) best = length;
        }
        return best;
    }

    private static bool Clip(float p, float d, float lo, float hi, ref float t0, ref float t1)
    {
        if (MathF.Abs(d) < 1e-6f) return p > lo && p < hi;
        float a = (lo - p) / d, b = (hi - p) / d;
        if (a > b) (a, b) = (b, a);
        t0 = MathF.Max(t0, a);
        t1 = MathF.Min(t1, b);
        return t0 < t1;
    }

    public float? Floor(Vector3 p) => boxes.Any(b => p.X > b.x0 && p.X < b.x1 && p.Y > b.y0 && p.Y < b.y1) ? null : 0;
    public bool Fits(Vector3 a, Vector3 b) => Hit(a, b, 16) == null;
}

public class FinderTests
{
    private static List<Vector3> Grid(float x0, float x1, float y0, float y1)
    {
        var g = new List<Vector3>();
        for (var x = x0; x <= x1; x += 48) for (var y = y0; y <= y1; y += 48) g.Add(new(x, y, 0));
        return g;
    }

    private static List<Peek> Run(IWorld w, List<Vector3> floor, int seed = 1) =>
        ArenaFinder.Find(w, new Seed(Vector3.Zero, 0), floor, new Random(seed)).Where(p => p != null).Select(p => p!).ToList();

    [Fact]
    public void FindsBothSidesOfACrateAndTheyAreRealPeeks()
    {
        var w = new Boxes((800, -80, 900, 80), (1300, 200, 1400, 500), (1500, -600, 1600, -250));
        var eye = new Vector3(0, 0, ArenaFinder.Eye);
        for (var s = 0; s < 20; s++)
        {
            var peeks = Run(w, Grid(400, 2000, -900, 900), s);
            Assert.True(peeks.Count >= 4, $"only {peeks.Count}");
            foreach (var p in peeks)
            {
                Assert.True(ArenaFinder.Hidden(w, eye, p.Hide));
                Assert.True(ArenaFinder.SeesWell(w, eye, p.Out));
                Assert.True(ArenaFinder.SeesWell(w, eye, p.Wide));
                var swing = Vector3.Distance(p.Hide, p.Out);
                Assert.InRange(swing, 25, 200);
                Assert.True(Vector3.Distance(p.Hide, p.Wide) >= swing - 0.1f);
                // On one line, in order
                var dir = Vector3.Normalize(p.Wide - p.Hide);
                foreach (var q in new[] { p.Edge, p.Out }) Assert.True(Vector3.Cross(q - p.Hide, dir).Length() < 1);
                Assert.True(w.Fits(p.Hide, p.Wide));
            }
            for (var i = 0; i < peeks.Count; i++)
                for (var j = 0; j < i; j++) Assert.True(Vector3.Distance(peeks[i].Edge, peeks[j].Edge) > 100);
        }
    }

    [Fact]
    public void IgnoresOpenGroundAndCoverRightInFrontOfThePlayer()
    {
        Assert.Empty(Run(new Boxes(), Grid(400, 2000, -900, 900)));
        // A post right by the player hides far-off ground, but that is not a corner a bot could use.
        Assert.Empty(Run(new Boxes((60, -20, 80, 20)), Grid(1200, 2000, -900, 900)));
    }

    [Fact]
    public void OnlyLooksWhereThePlayerFaces()
    {
        var w = new Boxes((-900, -80, -800, 80));
        Assert.Empty(Run(w, Grid(-2000, 2000, -900, 900)));
    }

    [Fact]
    public void ExploresTheReachableFloorOnly()
    {
        // A closed room from -300 to 300 with a pillar in it; the start outside the room has its own floor.
        var room = new Boxes((-320, -320, 320, -300), (-320, 300, 320, 320), (-320, -320, -300, 320), (300, -320, 320, 320), (-40, -40, 40, 40));
        var floor = new List<Vector3>();
        foreach (var _ in ArenaFinder.Explore(room, [new(200, 200, 0)], floor)) { }
        Assert.InRange(floor.Count, 60, 121);
        Assert.True(floor.All(p => MathF.Abs(p.X) < 300 && MathF.Abs(p.Y) < 300), "walked through a wall");
        Assert.True(floor.Any(p => p.X < -150 && p.Y < -150), "did not get around the pillar");
        Assert.Equal(floor.Count, floor.Distinct().Count());
    }

    [Fact]
    public void InventsSpotsWithCoverBehind()
    {
        var corner = new Boxes((-100, -200, -60, 2000), (-100, -200, 200, -60));
        var s = ArenaFinder.Invent(corner, new Vector3(0, 0, 0), new Random(1));
        Assert.NotNull(s);
        Assert.InRange(s.Value.Yaw, 0, 95);
        Assert.Null(ArenaFinder.Invent(new Boxes(), Vector3.Zero, new Random(1)));
    }
}

public class RouteTests
{
    // An L-shaped corridor: east along y 0..200, then north along x 1800..2000. A crate stands in the second half.
    private static readonly Boxes Corridor = new((-60, -20, 2060, 0), (-60, 200, 1800, 220), (2000, -20, 2020, 2060), (1780, 200, 1800, 2060), (-60, -20, -40, 220), (1780, 2040, 2020, 2060), (1800, 1200, 1880, 1280));

    [Fact]
    public void WalksTheCorridorAndFindsCornersInOrder()
    {
        var start = new Vector3(50, 100, 0);
        var path = RouteMaker.Path(Corridor, start, new(1900, 1900, 0));
        Assert.NotNull(path);
        Assert.True(path.Count * 48 < 4600, "wandered");
        Assert.True(path.All(p => Corridor.Floor(p) != null), "went through a wall");
        for (var i = 1; i < path.Count; i++) Assert.True(Vector3.Distance(path[i - 1], path[i]) < 75, "gap");

        var floor = new List<Vector3>();
        foreach (var _ in ArenaFinder.Explore(Corridor, [start], floor)) { }
        var spots = RouteMaker.Spots(Corridor, path, floor, [new(1840, 1310, 0)], 12);
        Assert.InRange(spots.Count, 3, 12);
        for (var i = 1; i < spots.Count; i++) Assert.True(spots[i].At >= spots[i - 1].At);
        foreach (var s in spots)
        {
            Assert.True(ArenaFinder.SeesWell(Corridor, path[s.At] + new Vector3(0, 0, 64), s.Feet), "not visible where it should be");
            for (var i = 0; i < s.At; i++) Assert.False(Vector3.Distance(path[i], s.Feet) < 1700 && ArenaFinder.SeesWell(Corridor, path[i] + new Vector3(0, 0, 64), s.Feet));
        }
        Assert.True(spots.Any(s => s.Feet.Y > 900), "nothing around the corner");
    }

    [Fact]
    public void NoWayThroughIsReported() => Assert.Null(RouteMaker.Path(Corridor, new(50, 100, 0), new(5000, 5000, 0)));
}

public class MotionTests
{
    private const float Dt = 1 / 64f;

    [Theory]
    [InlineData(Style.Swing)]
    [InlineData(Style.Wide)]
    [InlineData(Style.Jiggle)]
    [InlineData(Style.Jump)]
    [InlineData(Style.Crouch)]
    public void EveryStyleComesOutStopsAndGoesBack(Style style)
    {
        for (var s = 0; s < 50; s++)
        {
            var m = new PeekMotion(PeekMotion.Plan(style, 50, 80, 160, 215, new Random(s)));
            float far = 0, top = 0, still = 0;
            var jumps = 0;
            var crouched = false;
            var before = 0f;
            var ticks = 0;
            for (; !m.Done && ticks < 64 * 15; ticks++)
            {
                if (m.Step(Dt)) jumps++;
                Assert.True(MathF.Abs(m.Position - before) <= 216 * Dt + 0.01f, "teleported");
                before = m.Position;
                far = MathF.Max(far, m.Position);
                top = MathF.Max(top, MathF.Abs(m.Velocity));
                if (m.Velocity == 0 && m.Position >= 79) still += Dt;
                crouched |= m.Crouch;
            }
            Assert.True(m.Done, "never finished");
            Assert.InRange(far, 79.9f, 160.1f);
            Assert.True(top <= 215.1f && top > 120, $"top speed {top}");
            Assert.InRange(still, 1.5f, 2.8f);
            Assert.Equal(0, m.Position);
            Assert.Equal(style == Style.Jump ? 1 : 0, jumps);
            Assert.Equal(style == Style.Crouch, crouched);
        }
    }

    [Fact]
    public void SwingIsAsQuickAsAPlayer()
    {
        var m = new PeekMotion([new(80, 215, 1)]);
        var t = 0f;
        while (m.Position < 79.9f) { m.Step(Dt); t += Dt; }
        Assert.InRange(t, 0.35f, 0.65f);
    }
}

public class SettingsTests
{
    [Fact]
    public void AppliesAndRejects()
    {
        var s = new Settings();
        Assert.NotNull(s.Set("atonce", "2"));
        Assert.Equal(2, s.AtOnce);
        Assert.NotNull(s.Set("skip", "off"));
        Assert.Equal(0, s.SkipAfter);
        Assert.Null(s.Set("atonce", "9"));
        Assert.Null(s.Set("style", "moonwalk"));
        Assert.Null(s.Set("hs", "maybe"));
        s.Set("range", "long");
        Assert.True(s.InRange(1500));
        Assert.False(s.InRange(500));
    }

    [Fact]
    public void ScoresOnlyCountSeenBots()
    {
        var s = new Score();
        s.Kill(true, 300);
        s.Kill(false, 500);
        s.Kill(true, null);
        Assert.Equal(400, s.AverageMs);
        Assert.Equal(67, s.HeadshotPercent);
    }
}
