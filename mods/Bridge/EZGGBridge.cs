using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Timers;

namespace EZGGBridge;

/// <summary>
/// Lets the launcher act as a remote control. The launcher drops small text files into inbox/ and this
/// plugin runs them as if the player had typed them; state.json tells the launcher who is on the server.
/// Files only, no open port, so nothing but this PC can use it.
/// </summary>
public class Bridge : BasePlugin
{
    public override string ModuleName => "EZGG Bridge";
    public override string ModuleVersion => "0.3.0";

    // Practice commands only. Must match ALLOWED in the launcher.
    private static readonly string[] Allowed =
    [
        "css_freefrag", "css_cross", "css_loadnade", "css_savenade", "css_rethrow", "css_last",
        "css_ff", "css_clear", "css_noflash", "css_bot", "css_nobots",
    ];

    private readonly HashSet<int> _welcomed = [];
    private string _lastState = "";
    private string Inbox => Path.Combine(ModuleDirectory, "inbox");

    public override void Load(bool hotReload)
    {
        Directory.CreateDirectory(Inbox);
        foreach (var old in Directory.GetFiles(Inbox)) File.Delete(old);
        AddTimer(0.25f, Tick, TimerFlags.REPEAT);
    }

    private static CCSPlayerController? Human() => Utilities.GetPlayers()
        .FirstOrDefault(p => p is { IsValid: true, IsBot: false, IsHLTV: false } && p.Connected == PlayerConnectedState.Connected);

    private void Tick()
    {
        try
        {
            var player = Human();
            WriteState(player);
            if (player == null) return;
            foreach (var file in Directory.GetFiles(Inbox, "*.txt").Order(StringComparer.Ordinal))
            {
                var lines = File.ReadAllLines(file);
                File.Delete(file);
                foreach (var line in lines) Run(player, line);
            }
        }
        catch (IOException)
        {
            // The launcher is still writing; try again on the next tick.
        }
    }

    private static void Run(CCSPlayerController player, string line)
    {
        line = line.Trim();
        if (line.IndexOfAny(['"', ';', '\n', '\r']) >= 0 || !Allowed.Contains(line.Split(' ')[0])) return;
        player.ExecuteClientCommandFromServer(line);
    }

    private void WriteState(CCSPlayerController? player)
    {
        var state = JsonSerializer.Serialize(new
        {
            map = Server.MapName,
            player = player?.PlayerName,
            playing = player is { TeamNum: 2 or 3 },
        });
        if (state == _lastState) return;
        File.WriteAllText(Path.Combine(ModuleDirectory, "state.json"), state);
        _lastState = state;
    }

    /// <summary>First spawn after joining: run what the launcher queued, such as starting the chosen route.</summary>
    [GameEventHandler]
    public HookResult OnSpawn(EventPlayerSpawn e, GameEventInfo info)
    {
        var player = e.Userid;
        if (player is not { IsValid: true, IsBot: false, IsHLTV: false, TeamNum: 2 or 3 } || !_welcomed.Add(player.Slot))
            return HookResult.Continue;

        AddTimer(2f, () =>
        {
            var file = Path.Combine(ModuleDirectory, "welcome.txt");
            if (!player.IsValid || !File.Exists(file)) return;
            foreach (var line in File.ReadAllLines(file)) Run(player, line);
        });
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnLeave(EventPlayerDisconnect e, GameEventInfo info)
    {
        if (e.Userid != null) _welcomed.Remove(e.Userid.Slot);
        return HookResult.Continue;
    }
}
