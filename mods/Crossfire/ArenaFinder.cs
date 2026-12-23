using System.Numerics;

namespace EZGGCrossfire;

/// <summary>What the finder needs to know about the map. The game answers with traces, the tests with fake walls.</summary>
public interface IWorld
{
    /// <summary>Distance from a to the first thing that blocks sight, or null when b is in clear view.</summary>
    float? Block(Vector3 a, Vector3 b);

    /// <summary>Floor height under p, looking a step up and a step down. Null over a drop or inside a wall.</summary>
    float? Floor(Vector3 p);

    /// <summary>Can a standing player slide from a to b?</summary>
    bool Fits(Vector3 a, Vector3 b);
}

/// <summary>One corner a bot can swing from. All four points are on one straight line, at foot height.</summary>
public sealed record Peek(Vector3 Hide, Vector3 Edge, Vector3 Out, Vector3 Wide, float Distance);

/// <summary>A place to hold, which way to look, and the corners that threaten it.</summary>
public sealed record Arena(Vector3 Hold, float Yaw, List<Peek> Peeks);

public readonly record struct Seed(Vector3 Hold, float Yaw);

/// <summary>
/// Finds real peeks around a holding spot: places where cover ends, so a bot is fully hidden on one side
/// and in full view a step or two later. Works on any map with a nav mesh.
/// </summary>
public static class ArenaFinder
{
    public const float Eye = 64;
    public const float Near = 350, Far = 2400;
    public const int MinPeeks = 3, MaxPeeks = 10;
    private const float Cone = 42, Stride = 24, Spacing = 110;

    // Body points checked for "can any part of me be seen": x is sideways, y is height.
    private static readonly Vector2[] Body = [new(0, 64), new(-16, 52), new(16, 52), new(-14, 30), new(14, 30), new(0, 8)];

    public static bool SeesWell(IWorld w, Vector3 eye, Vector3 feet) =>
        w.Block(eye, feet + new Vector3(0, 0, 62)) == null && w.Block(eye, feet + new Vector3(0, 0, 44)) == null;

    public static bool Hidden(IWorld w, Vector3 eye, Vector3 feet)
    {
        var side = Side(eye, feet);
        foreach (var b in Body)
            if (w.Block(eye, feet + side * b.X + new Vector3(0, 0, b.Y)) == null) return false;
        return true;
    }

    /// <summary>Unit vector pointing right, as seen from a looking at b.</summary>
    public static Vector3 Side(Vector3 a, Vector3 b)
    {
        var d = Vector3.Normalize(new Vector3(b.X - a.X, b.Y - a.Y, 0));
        return new Vector3(d.Y, -d.X, 0);
    }

    public static float YawTo(Vector3 a, Vector3 b) => MathF.Atan2(b.Y - a.Y, b.X - a.X) * 180 / MathF.PI;

    public static float AngleBetween(float a, float b)
    {
        var d = MathF.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    /// <summary>One walking step, following the floor. Null if a wall or a drop is in the way.</summary>
    public static Vector3? Step(IWorld w, Vector3 p, Vector3 dir, float length)
    {
        var q = p + dir * length;
        if (w.Floor(q) is not { } z || MathF.Abs(z - p.Z) > 18) return null;
        q.Z = z;
        return w.Fits(p, q) ? q : null;
    }

    /// <summary>
    /// Yields null after each small piece of work so the caller can spread the search over many ticks.
    /// </summary>
    public static IEnumerable<Peek?> Find(IWorld w, Seed seed, IReadOnlyList<Vector3> floor, Random rnd)
    {
        var eye = seed.Hold + new Vector3(0, 0, Eye);
        var found = new List<Peek>();
        var candidates = floor.Where(p =>
        {
            var d = Vector3.Distance(p, seed.Hold);
            return d is > Near and < Far && MathF.Abs(p.Z - seed.Hold.Z) < 0.45f * d && AngleBetween(YawTo(seed.Hold, p), seed.Yaw) < Cone;
        }).ToArray();
        rnd.Shuffle(candidates);

        foreach (var c in candidates)
        {
            yield return null;
            if (found.Count >= MaxPeeks) yield break;
            if (found.Any(f => Vector3.Distance(f.Edge, c) < Spacing / 2)) continue;
            if (w.Floor(c) is not { } z) continue;
            var start = c with { Z = z };
            if (!SeesWell(w, eye, start)) continue;

            var right = Side(eye, start);
            var first = rnd.Next(2) == 0 ? right : -right;
            foreach (var toCover in new[] { first, -first })
            {
                var peek = Trace(w, eye, start, toCover);
                yield return null;
                if (peek == null || found.Any(f => Vector3.Distance(f.Edge, peek.Edge) < Spacing || Vector3.Distance(f.Hide, peek.Hide) < Spacing * 0.6f))
                    continue;
                found.Add(peek);
                yield return peek;
                break;
            }
        }
    }

    /// <summary>From a visible spot, walk sideways until cover hides the whole body, then measure the peek.</summary>
    private static Peek? Trace(IWorld w, Vector3 eye, Vector3 start, Vector3 toCover)
    {
        Vector3 seen = start, edge = default;
        var ok = false;
        for (var i = 0; i < 8 && !ok; i++)
        {
            if (Step(w, seen, toCover, Stride) is not { } next) return null;
            if (Hidden(w, eye, next)) { edge = next; ok = true; }
            else seen = next;
        }
        if (!ok) return null;

        // Narrow the edge down to about 3 units.
        for (var i = 0; i < 3; i++)
        {
            var mid = (seen + edge) / 2;
            if (w.Floor(mid) is { } z) mid.Z = z;
            if (Hidden(w, eye, mid)) edge = mid; else seen = mid;
        }

        // The cover has to be next to the bot. If it is next to the player, leaning would break the angle.
        var distance = Vector3.Distance(eye, edge);
        if (w.Block(eye, edge + new Vector3(0, 0, 62)) is not { } hit || distance - hit > MathF.Max(170, distance * 0.3f)) return null;

        // Hide a little deeper than the edge, still fully covered.
        var hide = edge;
        for (var i = 0; i < 4 && Step(w, hide, toCover, 14) is { } deeper && Hidden(w, eye, deeper); i++) hide = deeper;
        if (Vector3.Distance(hide, edge) < 13) return null;

        // Swing back out until the head and chest are clear, then one more step.
        Vector3 outside = edge;
        Vector3? clear = null;
        for (var i = 0; i < 7 && clear == null; i++)
        {
            if (Step(w, outside, -toCover, 14) is not { } next) return null;
            outside = next;
            if (SeesWell(w, eye, outside)) clear = outside;
        }
        if (clear == null) return null;
        if (Step(w, outside, -toCover, 14) is { } more && SeesWell(w, eye, more)) outside = more;

        var wide = outside;
        for (var i = 0; i < 6 && Step(w, wide, -toCover, 16) is { } next && SeesWell(w, eye, next); i++) wide = next;
        return new Peek(hide, edge, outside, wide, distance);
    }

    /// <summary>
    /// Walks outwards from the starting points and collects the floor it can reach, one point per grid cell
    /// and storey. Yields after every cell so it can be spread over many ticks.
    /// </summary>
    public static IEnumerable<bool> Explore(IWorld w, IEnumerable<Vector3> starts, List<Vector3> floor, float gap = 56, int limit = 14000)
    {
        var seen = new HashSet<(int, int, int)>();
        var open = new Queue<Vector3>();
        bool Fresh(Vector3 p) => seen.Add(((int)MathF.Round(p.X / gap), (int)MathF.Round(p.Y / gap), (int)MathF.Round(p.Z / 72)));
        foreach (var s in starts)
            if (w.Floor(s) is { } z && Fresh(s with { Z = z })) open.Enqueue(s with { Z = z });

        while (floor.Count < limit && open.TryDequeue(out var p))
        {
            floor.Add(p);
            foreach (var dir in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY })
            {
                // Two short steps, so stairs and ramps are followed
                if (Step(w, p, dir, gap / 2) is { } half && Step(w, half, dir, gap / 2) is { } next && Fresh(next)) open.Enqueue(next);
            }
            yield return true;
        }
    }

    /// <summary>
    /// For maps without known holding spots: stand somewhere with something behind you and a long view ahead.
    /// </summary>
    public static Seed? Invent(IWorld w, Vector3 p, Random rnd)
    {
        if (w.Floor(p) is not { } z) return null;
        p.Z = z;
        var eye = p + new Vector3(0, 0, Eye);
        float bestLength = 0, bestYaw = 0;
        var covered = 0;
        var turn = (float)rnd.NextDouble() * 22;
        for (var yaw = turn; yaw < 360; yaw += 22.5f)
        {
            var (s, c) = MathF.SinCos(yaw * MathF.PI / 180);
            var length = w.Block(eye, eye + new Vector3(c, s, 0) * Far) ?? Far;
            if (length < 180) covered++;
            if (length > bestLength) (bestLength, bestYaw) = (length, yaw);
        }
        return bestLength > 600 && covered >= 5 ? new Seed(p, bestYaw) : null;
    }
}
