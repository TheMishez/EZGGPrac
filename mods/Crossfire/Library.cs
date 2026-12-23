using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace EZGGCrossfire;

/// <summary>
/// The arenas of the current map. Known holding spots are searched first; the search runs a little every
/// tick and the result is saved, so a map only has to be searched once.
/// </summary>
public sealed class Library(string moduleDirectory)
{
    private sealed record SavedSeed(float X, float Y, float Z, float Yaw);
    private sealed record SavedPeek(float[] Hide, float[] Edge, float[] Out, float[] Wide, float Distance);
    private sealed record SavedArena(SavedSeed Hold, List<SavedPeek> Peeks);

    /// <summary>Raise when the finder changes, so old results are searched again.</summary>
    private const int Version = 1;
    private const int Invented = 40;

    private readonly GameWorld _world = new();
    private readonly Random _rnd = new();
    private readonly List<Vector3> _floor = [];
    private readonly List<Seed> _blocked = [];
    private readonly Queue<Arena> _bag = new();
    private IEnumerator<bool>? _search;
    private string _map = "";
    private bool _searched;

    public IWorld World => _world;
    public List<Arena> Arenas { get; } = [];
    public List<Seed> Mine { get; } = [];
    public bool Searching => _search != null;
    public bool HasFloor => _floor.Count > 0 || Searching;

    private string DataFile(string kind) => Path.Combine(moduleDirectory, "data", $"{_map}.{kind}.json");

    public void Open(string map)
    {
        _map = map;
        _floor.Clear(); _blocked.Clear(); _bag.Clear(); Arenas.Clear(); Mine.Clear();
        _search = null;
        Directory.CreateDirectory(Path.Combine(moduleDirectory, "data"));

        _blocked.AddRange(Read<List<SavedSeed>>("blocked")?.Select(From) ?? []);
        Mine.AddRange(Read<List<SavedSeed>>("mine")?.Select(From) ?? []);
        foreach (var a in Read<List<SavedArena>>($"arenas{Version}") ?? [])
            Arenas.Add(new(From(a.Hold).Hold, a.Hold.Yaw, a.Peeks.Select(p => new Peek(V(p.Hide), V(p.Edge), V(p.Out), V(p.Wide), p.Distance)).ToList()));
        Console.WriteLine($"[EZGG Crossfire] {map}: {Arenas.Count} saved spots, {Mine.Count} of your own.");
        _search = SearchAll(Arenas.Count == 0).GetEnumerator();
    }

    /// <summary>Everywhere people are known to stand: both spawns, and the spots from the prefire routes.</summary>
    private static IEnumerable<Vector3> Spawns() =>
        new[] { "info_player_terrorist", "info_player_counterterrorist", "info_deathmatch_spawn" }
            .SelectMany(n => Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(n))
            .Select(e => e.AbsOrigin).OfType<Vector>().Select(o => new Vector3(o.X, o.Y, o.Z)).ToList();

    /// <summary>Search for a moment. Called every tick; stays well under a tick so the server never stutters.</summary>
    public void Work(TimeSpan budget)
    {
        if (_search == null) return;
        var end = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        while (System.Diagnostics.Stopwatch.GetTimestamp() < end)
        {
            if (_search.MoveNext()) continue;
            _search = null;
            if (_searched) Save();
            Console.WriteLine($"[EZGG Crossfire] {_map}: {_floor.Count} floor points, {Arenas.Count} spots.");
            return;
        }
    }

    /// <param name="spots">False when the spots were loaded from disk and only the floor is needed, for new ones.</param>
    private IEnumerable<bool> SearchAll(bool spots)
    {
        _searched = spots;
        var seeds = KnownSpots();
        foreach (var step in ArenaFinder.Explore(_world, seeds.Select(s => s.Hold).Concat(Spawns()), _floor)) yield return step;
        if (!spots) yield break;
        _rnd.Shuffle(seeds);
        foreach (var s in seeds)
            foreach (var step in Search(s)) yield return step;

        // Maps without known spots, and variety on the ones that have few.
        for (int tries = 0, made = seeds.Length; made < Invented && tries < 400 && _floor.Count > 0; tries++)
        {
            yield return true;
            if (ArenaFinder.Invent(_world, _floor[_rnd.Next(_floor.Count)], _rnd) is not { } s) continue;
            made++;
            foreach (var step in Search(s)) yield return step;
        }
    }

    private void Save() => Write($"arenas{Version}", Arenas.Select(a => new SavedArena(new(a.Hold.X, a.Hold.Y, a.Hold.Z, a.Yaw),
        a.Peeks.Select(p => new SavedPeek(F(p.Hide), F(p.Edge), F(p.Out), F(p.Wide), p.Distance)).ToList())));

    /// <summary>Forgets a corner that bots get stuck on.</summary>
    public void Drop(Peek bad)
    {
        foreach (var a in Arenas) a.Peeks.RemoveAll(p => p == bad);
        Arenas.RemoveAll(a => a.Peeks.Count < 2);
        if (!Searching) Save();
    }

    private IEnumerable<bool> Search(Seed s)
    {
        if (_world.Floor(s.Hold) is not { } z) yield break;
        s = s with { Hold = s.Hold with { Z = z } };
        var peeks = new List<Peek>();
        foreach (var p in ArenaFinder.Find(_world, s, _floor, _rnd))
        {
            if (p != null) peeks.Add(p);
            yield return true;
        }
        if (peeks.Count >= ArenaFinder.MinPeeks) Arenas.Add(new(s.Hold, s.Yaw, peeks));
    }

    /// <summary>Searches one spot right away. Takes a few hundredths of a second.</summary>
    public Arena? Build(Seed s)
    {
        var peeks = ArenaFinder.Find(_world, s, _floor, _rnd).OfType<Peek>().ToList();
        return peeks.Count > 0 ? new(s.Hold, s.Yaw, peeks) : null;
    }

    /// <summary>Positions where players hold, from the prefire routes. The bots there already face the right way.</summary>
    private Seed[] KnownSpots()
    {
        var dir = Path.Combine(moduleDirectory, "maps", _map);
        if (!Directory.Exists(dir)) return [];
        var found = new List<Seed>();
        foreach (var file in Directory.GetFiles(dir, "*.txt"))
            foreach (var line in File.ReadLines(file).Skip(3))
            {
                var w = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (w.Length < 7 || w[6].Equals("True", StringComparison.OrdinalIgnoreCase)) continue;
                var n = new float[5];
                if (!Enumerable.Range(0, 5).All(i => float.TryParse(w[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]))) continue;
                var s = new Seed(new(n[0], n[1], n[2]), n[4]);
                if (!found.Any(f => Same(f, s))) found.Add(s);
            }
        return [.. found];
    }

    private static bool Same(Seed a, Seed b) => Vector3.Distance(a.Hold, b.Hold) < 70 && ArenaFinder.AngleBetween(a.Yaw, b.Yaw) < 35;

    /// <summary>Next spot, shuffled so none repeats until all have been played.</summary>
    public Arena? Next(Settings settings, bool mineOnly)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            while (_bag.TryDequeue(out var a))
                if (Usable(a, settings) is { } ok) return ok;
            var pool = mineOnly ? Mine.Select(Build).OfType<Arena>().ToArray()
                : Arenas.Where(a => !_blocked.Any(b => Same(b, new(a.Hold, a.Yaw)))).ToArray();
            _rnd.Shuffle(pool);
            foreach (var a in pool) _bag.Enqueue(a);
        }
        return null;
    }

    public void Reshuffle() => _bag.Clear();

    /// <summary>Drops peeks outside the chosen distance, and any that a map update has broken.</summary>
    public Arena? Usable(Arena a, Settings settings)
    {
        var eye = a.Hold + new Vector3(0, 0, ArenaFinder.Eye);
        var peeks = a.Peeks.Where(p => settings.InRange(p.Distance) && ArenaFinder.Hidden(_world, eye, p.Hide) && ArenaFinder.SeesWell(_world, eye, p.Out)).ToList();
        return peeks.Count >= Math.Min(ArenaFinder.MinPeeks, a.Peeks.Count) ? a with { Peeks = peeks } : null;
    }

    public void Block(Arena a)
    {
        var s = new Seed(a.Hold, a.Yaw);
        Mine.RemoveAll(m => Same(m, s));
        _blocked.Add(s);
        _bag.Clear();
        Write("blocked", _blocked.Select(To));
        Write("mine", Mine.Select(To));
    }

    public void Keep(Seed s)
    {
        _blocked.RemoveAll(b => Same(b, s));
        if (!Mine.Any(m => Same(m, s))) Mine.Add(s);
        Write("blocked", _blocked.Select(To));
        Write("mine", Mine.Select(To));
    }

    private static Seed From(SavedSeed s) => new(new(s.X, s.Y, s.Z), s.Yaw);
    private static SavedSeed To(Seed s) => new(s.Hold.X, s.Hold.Y, s.Hold.Z, s.Yaw);
    private static float[] F(Vector3 v) => [v.X, v.Y, v.Z];
    private static Vector3 V(float[] f) => new(f[0], f[1], f[2]);

    private T? Read<T>(string kind) where T : class
    {
        try
        {
            return File.Exists(DataFile(kind)) ? JsonSerializer.Deserialize<T>(File.ReadAllText(DataFile(kind))) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Console.WriteLine($"[EZGG Crossfire] Ignoring {DataFile(kind)}: {e.Message}");
            return null;
        }
    }

    private void Write<T>(string kind, T value)
    {
        try { File.WriteAllText(DataFile(kind), JsonSerializer.Serialize(value)); }
        catch (IOException e) { Console.WriteLine($"[EZGG Crossfire] Could not save {kind}: {e.Message}"); }
    }
}
