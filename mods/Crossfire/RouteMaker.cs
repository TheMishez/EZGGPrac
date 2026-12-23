using System.Numerics;

namespace EZGGCrossfire;

/// <summary>
/// Builds a prefire route: a natural way to walk from an entrance to a bomb site, and the corners along it
/// where someone could be holding you.
/// </summary>
public static class RouteMaker
{
    public sealed record Spot(Vector3 Feet, float Yaw, int At, float Score);
    private const float Gap = 48;
    private static readonly Vector3 Eye = new(0, 0, ArenaFinder.Eye);

    /// <summary>Drops a point that was written down at eye height, or a bit off, onto the floor.</summary>
    public static Vector3? Ground(IWorld w, Vector3 p)
    {
        foreach (var down in new[] { 0f, 34, 64, 96 })
            if (w.Floor(p with { Z = p.Z - down }) is { } z) return p with { Z = z };
        return null;
    }

    private static Vector3? Walk(IWorld w, Vector3 p, Vector3 dir)
    {
        if (ArenaFinder.Step(w, p, dir, Gap / 2) is { } half && ArenaFinder.Step(w, half, dir, Gap / 2) is { } next) return next;
        // Hop down a ledge
        var q = p + dir * Gap;
        if (!w.Fits(p, q)) return null;
        for (var down = 40f; down <= 180; down += 60)
            if (w.Floor(q with { Z = p.Z - down }) is { } z && z < p.Z) return q with { Z = z };
        return null;
    }

    /// <summary>Shortest comfortable walk: hugging walls costs extra, so it runs through the middle of corridors.</summary>
    public static List<Vector3>? Path(IWorld w, Vector3 start, Vector3 goal, int limit = 30000)
    {
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X / Gap), (int)MathF.Round(p.Y / Gap), (int)MathF.Round(p.Z / 72));
        Vector3[] dirs = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY];
        var from = new Dictionary<(int, int, int), (Vector3 at, (int, int, int)? parent, float cost)> { [Key(start)] = (start, null, 0) };
        var open = new PriorityQueue<(int, int, int), float>();
        var closed = new HashSet<(int, int, int)>();
        open.Enqueue(Key(start), 0);
        while (open.TryDequeue(out var k, out _) && closed.Count < limit)
        {
            if (!closed.Add(k)) continue;
            var (p, _, cost) = from[k];
            if (Vector2.Distance(new(p.X, p.Y), new(goal.X, goal.Y)) < 90 && MathF.Abs(p.Z - goal.Z) < 80)
            {
                var path = new List<Vector3>();
                for ((int, int, int)? i = k; i is { } at; i = from[at].parent) path.Add(from[at].at);
                path.Reverse();
                return Smooth(w, path);
            }
            var next = dirs.Select(d => Walk(w, p, d)).ToArray();
            var wall = next.Count(n => n == null) * 30;
            foreach (var n in next.OfType<Vector3>())
            {
                var c = cost + Vector3.Distance(p, n) + wall + (p.Z - n.Z > 20 ? 60 : 0);
                if (from.TryGetValue(Key(n), out var old) && old.cost <= c) continue;
                from[Key(n)] = (n, k, c);
                open.Enqueue(Key(n), c + Vector3.Distance(n, goal));
            }
        }
        return null;
    }

    private static bool Straight(IWorld w, Vector3 a, Vector3 b)
    {
        var d = (b - a) with { Z = 0 };
        var steps = (int)MathF.Ceiling(d.Length() / 24);
        if (steps == 0) return true;
        var dir = Vector3.Normalize(d);
        var p = a;
        for (var i = 0; i < steps; i++)
        {
            if (ArenaFinder.Step(w, p, dir, d.Length() / steps) is not { } next) return false;
            p = next;
        }
        return MathF.Abs(p.Z - b.Z) < 20;
    }

    /// <summary>Cuts the grid's staircase corners, then puts a point every 48 units.</summary>
    private static List<Vector3> Smooth(IWorld w, List<Vector3> p)
    {
        var corners = new List<Vector3> { p[0] };
        for (var i = 0; i < p.Count - 1;)
        {
            var j = Math.Min(i + 9, p.Count - 1);
            while (j > i + 1 && !Straight(w, p[i], p[j])) j--;
            corners.Add(p[j]);
            i = j;
        }
        var result = new List<Vector3> { corners[0] };
        for (var i = 1; i < corners.Count; i++)
        {
            var n = Math.Max(1, (int)MathF.Round(Vector3.Distance(corners[i - 1], corners[i]) / Gap));
            for (var s = 1; s <= n; s++)
            {
                var q = Vector3.Lerp(corners[i - 1], corners[i], (float)s / n);
                result.Add(w.Floor(q) is { } z ? q with { Z = z } : q);
            }
        }
        return result;
    }

    /// <summary>Corners along the path, in the order you meet them.</summary>
    /// <param name="known">Spots people are known to hold; they win over found ones.</param>
    public static List<Spot> Spots(IWorld w, List<Vector3> path, IReadOnlyList<Vector3> floor, IReadOnlyList<Vector3> known, int count)
    {
        var all = known.Select(k => (k, 6f)).Concat(floor.Select(f => (f, 0f)));
        var found = new List<Spot>();
        foreach (var (feet, bonus) in all)
        {
            var at = -1;
            for (var i = 0; i < path.Count; i++)
            {
                var d = Vector3.Distance(path[i], feet);
                if (d > 1700) continue;
                if (!ArenaFinder.SeesWell(w, path[i] + Eye, feet)) continue;
                at = d < 170 ? -1 : i;      // Appearing right in your face is no angle to practice
                break;
            }
            if (at < 0) continue;
            if (Rate(w, path, feet, at) is not { } score) continue;
            found.Add(new(feet, ArenaFinder.YawTo(feet, path[at]), at, score + bonus));
        }

        // Spread along the way: the best of every stretch first, then the best of the rest.
        var picked = new List<Spot>();
        bool Room(Spot s, float gap) => picked.All(o => Vector3.Distance(o.Feet, s.Feet) > gap &&
            (Math.Abs(o.At - s.At) > 2 || ArenaFinder.AngleBetween(ArenaFinder.YawTo(path[s.At], o.Feet), ArenaFinder.YawTo(path[s.At], s.Feet)) > 7));
        var ranked = found.OrderByDescending(s => s.Score).ToList();
        var stretch = Math.Max(1, path.Count / 12);
        for (var round = 0; round < 3; round++)
            for (var from = 0; from < path.Count && picked.Count < count; from += stretch)
                if (ranked.FirstOrDefault(s => s.At >= from && s.At < from + stretch && Room(s, 150)) is { } best) picked.Add(best);
        foreach (var s in ranked)
        {
            if (picked.Count >= count) break;
            if (Room(s, 130)) picked.Add(s);
        }
        return picked.OrderBy(s => s.At).ToList();
    }

    /// <summary>How much this looks like a place someone holds from. Null if nobody would.</summary>
    private static float? Rate(IWorld w, List<Vector3> path, Vector3 feet, int at)
    {
        var eye = path[at] + Eye;
        var side = ArenaFinder.Side(eye, feet);
        // A step to one side has to be cover, otherwise it is just standing in the open.
        var cover = 0;
        foreach (var s in new[] { side, -side })
            for (var d = 28f; d <= 60; d += 32)
                if (w.Block(eye, feet + s * d + new Vector3(0, 0, 60)) != null) { cover++; break; }
        if (cover == 0) return null;

        var walls = 0;
        for (var a = 0; a < 8; a++)
        {
            var (sin, cos) = MathF.SinCos(a * MathF.PI / 4);
            if (w.Block(feet + new Vector3(0, 0, 40), feet + new Vector3(cos * 70, sin * 70, 40)) != null) walls++;
        }
        if (walls is 0 or > 6) return null;

        // It should watch the way for a while, not just see one step of it.
        var watched = 0;
        for (var i = at; i < Math.Min(path.Count, at + 8); i++)
            if (ArenaFinder.SeesWell(w, path[i] + Eye, feet)) watched++;
        if (watched < 2) return null;

        var distance = Vector3.Distance(path[at], feet);
        var range = distance switch { < 260 => 0f, < 1000 => 2f, < 1400 => 1f, _ => 0f };
        return cover * 1.5f + Math.Min(walls, 4) * 0.5f + watched * 0.25f + range - (at == 0 ? 2 : 0);
    }
}
