#if SMOKE
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;

namespace EZGGCrossfire;

/// <summary>Only in the automated server check: measures the bots, and builds prefire routes from Valve's retake positions.</summary>
public partial class Crossfire
{
    private sealed class Seen { public int Ticks, Air, Rises; public float Worst, YawSum, YawMax, AfterSum; public int After, Shots; public float? FirstShot; public bool WasUp; }
    private readonly Dictionary<int, Seen> _watch = [];
    private int _reports;
    private string _phase = "old";

    private void Note(string text) => File.AppendAllText(Path.Combine(ModuleDirectory, "data", "smoke.txt"), $"{Server.CurrentTime:0.0} {text}\n");

    private void SmokePlan()
    {
        void Phase(float at, string name, Action change) => AddTimer(at, () =>
        {
            _phase = name;
            change();
            ApplyReaction();
            _watch.Clear();
            Server.ExecuteCommand("bot_kick t");
            Server.ExecuteCommand("bot_quota 2");
        });
        Phase(45, "calm", () => { });
        Phase(85, "nightmare", () => _settings.ReactionMs = 50);
        Phase(115, "easy", () => _settings.ReactionMs = 500);
        Phase(145, "harmless", () => _settings.Harmless = true);
        AddTimer(25, BuildRoutes);
    }

    private void Watch(Fighter f, CCSPlayerController bot, Vector3 along, Vector3 feet)
    {
        if (!_watch.TryGetValue(f.Slot, out var w)) _watch[f.Slot] = w = new();
        var pawn = bot.PlayerPawn.Value!;
        var player = Player();
        if (player == null || !Alive(player)) return;
        w.Ticks++;
        w.Worst = MathF.Max(w.Worst, MathF.Abs(Vector3.Dot(feet - f.Peek!.Hide, along) - f.Motion!.Position));
        var up = (pawn.Flags & 1) == 0;
        if (up) w.Air++;
        if (up && !w.WasUp) w.Rises++;
        w.WasUp = up;
        var off = ArenaFinder.AngleBetween(pawn.EyeAngles.Y, ArenaFinder.YawTo(feet, Feet(player)));
        if (f.SeenAt == null) { w.YawSum += off; w.YawMax = MathF.Max(w.YawMax, off); }
        else { w.AfterSum += off; w.After++; }
        if (f.SeenAt is not { } seen || Server.CurrentTime - seen < 2.2f) return;
        Report(f, w);
        Server.NextFrame(() => { if (IsBot(bot) && bot.PawnIsAlive) bot.CommitSuicide(false, true); });
    }

    private void Report(Fighter f, Seen w)
    {
        _watch.Remove(f.Slot);
        var before = Math.Max(1, w.Ticks - w.After);
        if (_reports++ < 200)
            Note($"[{_phase}] yaw off before {w.YawSum / before:0} (max {w.YawMax:0}) after {w.AfterSum / Math.Max(1, w.After):0}, in air {w.Air}/{w.Ticks} rises {w.Rises}, shots {w.Shots} first {(w.FirstShot is { } s ? $"{s * 1000:0} ms" : "-")}, line error {w.Worst:0}, distance {f.Peek!.Distance:0}");
    }

    [GameEventHandler]
    public HookResult OnFire(EventWeaponFire e, GameEventInfo info)
    {
        if (e.Userid is { } u && _fighters.TryGetValue(u.Slot, out var f) && _watch.TryGetValue(u.Slot, out var w))
        {
            w.Shots++;
            if (f.SeenAt is { } seen) w.FirstShot ??= Server.CurrentTime - seen;
        }
        return HookResult.Continue;
    }

    // ------------------------------------------------------------ routes

    private sealed record Place(Vector3 At, string Name);

    private void BuildRoutes()
    {
        var file = Path.Combine(ModuleDirectory, "retake", $"{Server.MapName}.txt");
        if (!File.Exists(file)) return;
        var world = _library.World;
        var places = new Dictionary<string, List<Place>>();
        string team = "", site = "";
        foreach (var line in File.ReadLines(file))
        {
            if (line.Contains("\"BombPlants\"")) team = "Plant";
            if (line.Contains("\"Barriers\"")) break;
            if (Regex.Match(line, "^\\s*\"(CT|T)\"\\s*$") is { Success: true } t) team = t.Groups[1].Value;
            if (Regex.Match(line, "//\\s*([AB]) site\\s*$") is { Success: true } s) site = s.Groups[1].Value;
            if (Regex.Match(line, "\"\\d+\" \"([-\\d. ]+)\"\\s*//\\s*(.*)$") is not { Success: true } m) continue;
            var n = m.Groups[1].Value.Split(' ').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            if (team == "Plant") n = n[1..];
            var p = RouteMaker.Ground(world, new(n[0], n[1], n[2]));
            if (p == null) { Note($"no floor under {team} {site} {m.Groups[2].Value}"); continue; }
            var key = team + site;
            if (!places.TryGetValue(key, out var list)) places[key] = list = [];
            list.Add(new(p.Value, m.Groups[2].Value.Trim()));
        }
        // More ways in: from each team's own spawn
        foreach (var (entity, name) in new[] { ("info_player_terrorist", "T spawn"), ("info_player_counterterrorist", "CT spawn") })
            if (Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(entity).FirstOrDefault()?.AbsOrigin is { } o && RouteMaker.Ground(world, new(o.X, o.Y, o.Z)) is { } spawn)
                foreach (var x in new[] { "A", "B" }) places.GetValueOrDefault("CT" + x)?.Add(new(spawn, name));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var floor = new List<Vector3>();
        foreach (var _ in ArenaFinder.Explore(world, places.Values.SelectMany(l => l).Select(p => p.At), floor)) { }
        Note($"{Server.MapName}: {floor.Count} floor points in {clock.ElapsedMilliseconds} ms");
        var dir = Path.Combine(ModuleDirectory, "data", "routes", Server.MapName);
        Directory.CreateDirectory(dir);
        foreach (var x in new[] { "A", "B" })
        {
            if (!places.TryGetValue("CT" + x, out var ways) || !places.TryGetValue("Plant" + x, out var plants)) continue;
            var holds = places.GetValueOrDefault("T" + x)?.Select(p => p.At).ToList() ?? [];
            foreach (var (way, i) in ways.Select((p, i) => (p, i)))
            {
                clock.Restart();
                if (RouteMaker.Path(world, way.At, plants[0].At) is not { } path) { Note($"route {x} {i} \"{way.Name}\": no way through"); continue; }
                var spots = RouteMaker.Spots(world, path, floor, holds, 26);
                Note($"route {x} {i} \"{way.Name}\": {path.Count * 48} units, {spots.Count} spots, {clock.ElapsedMilliseconds} ms");
                var c = CultureInfo.InvariantCulture;
                string V(Vector3 v) => string.Create(c, $"{v.X:0.##} {v.Y:0.##} {v.Z:0.##}");
                File.WriteAllLines(Path.Combine(dir, $"{x}_{i}_{Regex.Replace(way.Name, "[^A-Za-z0-9]+", "_")}.txt"),
                    [$"# {way.Name}", V(way.At), .. path.Select(p => "path " + V(p)), .. spots.Select(s => string.Create(c, $"spot {V(s.Feet)} {s.Yaw:0.#} {s.At} {s.Score:0.0}"))]);
            }
        }
        Note("routes done");
    }
}
#endif
