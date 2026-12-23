#if SMOKE
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace EZGGCrossfire;

/// <summary>Only in the automated server check: logs how closely bots follow their line, and kills them after a while.</summary>
public partial class Crossfire
{
    private readonly Dictionary<int, (float worst, float top, float far, int ticks, Vector3 last)> _watch = [];
    private int _reports;

    private void Note(string text) => File.AppendAllText(Path.Combine(ModuleDirectory, "data", "smoke.txt"), $"{Server.CurrentTime:0.0} {text}\n");

    /// <summary>Which settings the server really took, and who is on it.</summary>
    private void Inventory()
    {
        foreach (var name in new[] { "mp_bot_ai_bt", "bot_quota", "mp_limitteams", "mp_warmup_pausetimer", "mp_respawn_immunitytime", "custom_bot_difficulty" })
        {
            var c = CounterStrikeSharp.API.Modules.Cvars.ConVar.Find(name);
            object? value = c == null ? "missing" : c.Type == CounterStrikeSharp.API.Modules.Cvars.ConVarType.Int32 ? c.GetPrimitiveValue<int>() : c.Type == CounterStrikeSharp.API.Modules.Cvars.ConVarType.String ? c.StringValue : c.Type;
            Note($"{name} = {value}");
        }
        foreach (var p in Utilities.GetPlayers())
        {
            var at = Alive(p) ? Feet(p).ToString() : "nowhere";
            Note($"slot {p.Slot} bot {p.IsBot} team {p.TeamNum} alive {p.PawnIsAlive} at {at} gun {p.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName}");
        }
        var fighters = string.Join(", ", _fighters.Values.Select(f => f.Slot + " at " + f.Peek?.Hide));
        Note($"playing {_playing}, spots {_library.Arenas.Count}, arena {_arena?.Hold}, fighters {fighters}");
    }

    private void Watch(Fighter f, CCSPlayerController bot, Vector3 along, Vector3 feet)
    {
        var at = Vector3.Dot(feet - f.Peek!.Hide, along);
        var w = _watch.GetValueOrDefault(f.Slot, (0, 0, 0, 0, feet));
        var speed = Vector3.Distance(feet with { Z = 0 }, w.last with { Z = 0 }) / Server.TickInterval;
        w = (MathF.Max(w.worst, MathF.Abs(at - f.Motion!.Position)), speed < 1000 ? MathF.Max(w.top, speed) : w.top, MathF.Max(w.far, at), w.ticks + 1, feet);
        _watch[f.Slot] = w;
        if (f.SeenAt is not { } seen || Server.CurrentTime - seen < 0.7f) return;
        _watch.Remove(f.Slot);
        if (_reports++ < 60)
            Note($"seen after {w.ticks} ticks, furthest {w.far:0} (out {Vector3.Distance(f.Peek.Hide, f.Peek.Out):0}, wide {Vector3.Distance(f.Peek.Hide, f.Peek.Wide):0}), worst error {w.worst:0.0}, top speed {w.top:0}, distance {f.Peek.Distance:0}, score {_score.Kills}");
        Server.NextFrame(() => { if (IsBot(bot) && bot.PawnIsAlive) bot.CommitSuicide(false, true); });
    }
}
#endif
