using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace EZGGCrossfire;

/// <summary>Answers the finder's questions with traces against the real map. Players and bots are ignored.</summary>
public sealed class GameWorld : IWorld
{
    private static readonly TraceOptions Sight = new() { InteractsWith = Contents.Solid | Contents.BlockLos };
    private static readonly TraceOptions Walk = new() { InteractsWith = Contents.Solid | Contents.PlayerClip | Contents.Window };

    // Reused for every trace; the finder runs thousands.
    private readonly Vector _a = new(), _b = new();
    private readonly Vector _mins = new(-15, -15, 0), _maxs = new(15, 15, 52);
    private readonly Vector _footMins = new(-2, -2, 0), _footMaxs = new(2, 2, 1);

    private static void Set(Vector v, Vector3 p) { v.X = p.X; v.Y = p.Y; v.Z = p.Z; }

    public float? Block(Vector3 a, Vector3 b)
    {
        Set(_a, a);
        Set(_b, b);
        var r = Trace.TraceEndShape(_a, _b, null, Sight);
        return r.DidHit() ? r.Fraction * Vector3.Distance(a, b) : null;
    }

    public float? Floor(Vector3 p)
    {
        var top = p.Z + 30;
        Set(_a, p with { Z = top });
        Set(_b, p with { Z = p.Z - 40 });
        var r = Trace.TraceHullShape(_a, _b, _footMins, _footMaxs, null, Walk);
        return r.IsAllSolid || !r.DidHit() ? null : top - r.Fraction * 70;
    }

    public bool Fits(Vector3 a, Vector3 b)
    {
        // Lifted by a step height, so stairs and slopes don't count as walls.
        Set(_a, a + new Vector3(0, 0, 19));
        Set(_b, b + new Vector3(0, 0, 19));
        return !Trace.TraceHullShape(_a, _b, _mins, _maxs, null, Walk).DidHit();
    }
}
