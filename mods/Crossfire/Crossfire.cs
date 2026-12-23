using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using OpenPrefirePrac;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace EZGGCrossfire;

/// <summary>
/// You hold a spot, bots swing at you from real corners. Clear them all and you move to the next spot.
/// </summary>
public partial class Crossfire : BasePlugin
{
    public override string ModuleName => "EZGG Crossfire";
    public override string ModuleVersion => "0.3.0";

    /// <summary>A bot and the corner it is using.</summary>
    private sealed class Fighter(int slot)
    {
        public readonly int Slot = slot;
        public Peek? Peek;
        public PeekMotion? Motion;
        public float SwingAt;
        public float? SeenAt;
        public int Tries;
        public int Stuck;
    }

    private const float Leash = 260;
    private static readonly Vector3 Head = new(0, 0, 62);

    private readonly Random _rnd = new();
    private readonly Dictionary<int, Fighter> _fighters = [];
    private readonly List<Arena> _history = [];
    private Library _library = null!;
    private Settings _settings = new();
    private Score _score = new();
    private Arena? _arena;
    private int _back;              // How far back in the history "prev" has gone
    private int _run;               // Goes up with every start, so timers from an old one do nothing
    private bool _playing, _mineOnly, _cvarsSet;
    private float _nextTry, _liveAt;

    // ------------------------------------------------------------ setup

    public override void Load(bool hotReload)
    {
        _settings = Settings.Load(Path.Combine(ModuleDirectory, "settings.json"));
        _library = new Library(ModuleDirectory);
        PrepareBehaviour();
        RegisterListener<Listeners.OnMapStart>(map => AddTimer(1.5f, () => OpenMap(map)));
        RegisterListener<Listeners.OnTick>(OnTick);
        RegisterListener<Listeners.OnEntityTakeDamagePre>(OnDamage);
        if (hotReload) OpenMap(Server.MapName);
    }

    private void OpenMap(string map)
    {
        _playing = _cvarsSet = false;
        _arena = null;
        _fighters.Clear();
        _history.Clear();
        _library.Open(map);
        SetCvars();
    }

    private void SetCvars()
    {
        _cvarsSet = true;
        foreach (var c in new[]
        {
            "tv_enable 0", "sv_alltalk 1", "bot_allow_grenades 0", "bot_allow_shotguns 0", "bot_allow_pistols 1", "bot_allow_rifles 1", "bot_allow_snipers 1",
            "mp_autoteambalance 0", "mp_limitteams 0", "mp_autokick 0", "sv_auto_adjust_bot_difficulty 0", "bot_difficulty 3", "custom_bot_difficulty 5",
            "bot_max_vision_distance_override 99999", "bot_chatter off", "bot_join_after_player 0", "bot_quota_mode normal", "bot_quota 0",
            "mp_free_armor 2", "mp_buy_anywhere 1", "mp_buytime 9999", "mp_maxmoney 60000", "mp_startmoney 60000",
            "mp_death_drop_gun 0", "mp_death_drop_grenade 0", "mp_respawn_immunitytime -1", "mp_team_intro_time 0", "mp_warmup_pausetimer 1", "mp_warmup_start",
        }) Server.ExecuteCommand(c);
        ApplyReaction();
#if SMOKE
        AddTimer(4, () => { Server.ExecuteCommand("bot_join_team CT"); Server.ExecuteCommand("bot_quota 1"); });
        SmokePlan();
#endif
    }

    private string BtFile(string name) => Path.Combine(ModuleDirectory, "resources", "bt", name);

    /// <summary>The shared bot behaviour files name the prefire mod's folder; point them at ours.</summary>
    private void PrepareBehaviour()
    {
        foreach (var f in Directory.GetFiles(Path.Combine(ModuleDirectory, "resources", "bt"), "*.kv3"))
            File.WriteAllText(f, File.ReadAllText(f).Replace("//OpenPrefirePrac//", "//EZGGCrossfire//")
#if SMOKE
                .Replace("\"HUMAN_PLAYERS\"", "\"PLAYERS\"\n team_filter = \"ENEMY\"")
#endif
            );
    }

    private void ApplyReaction()
    {
        if (_settings.SimpleBots && !_settings.Harmless) return;
        try { File.WriteAllText(BtFile("bt_hard_config.kv3"), BotReaction.Rewrite(File.ReadAllText(BtFile("bt_hard_config.kv3")), _settings.ReactionMs)); }
        catch (IOException e) { Console.WriteLine($"[EZGG Crossfire] Could not set reaction time: {e.Message}"); }
        var tree = _settings.Harmless ? "harmless" : "peek_mode";
#if SMOKE
        if (_phase == "old") tree = "hard_mode";
#endif
        Server.ExecuteCommand($@"mp_bot_ai_bt ""addons\counterstrikesharp\plugins\EZGGCrossfire\resources\bt\{tree}.kv3""");
        Server.ExecuteCommand("mp_bot_ai_bt_clear_cache");
    }

    // ------------------------------------------------------------ helpers

#if SMOKE
    // The automated server check has no people in it, so a CT bot stands in for the player.
    private static bool IsHuman(CCSPlayerController? p) => p is { IsValid: true, IsHLTV: false, TeamNum: 3 };
    private static bool IsBot(CCSPlayerController? p) => p is { IsValid: true, IsHLTV: false, TeamNum: 2 };
#else
    private static bool IsHuman(CCSPlayerController? p) => p is { IsValid: true, IsBot: false, IsHLTV: false };
    private static bool IsBot(CCSPlayerController? p) => p is { IsValid: true, IsBot: true, IsHLTV: false };
#endif
    private static bool Alive(CCSPlayerController? p) => p is { IsValid: true, PawnIsAlive: true } && p.PlayerPawn.Value is { IsValid: true };

    /// <summary>The first person who has picked a team. Friends can join and watch.</summary>
    private static CCSPlayerController? Player() => Utilities.GetPlayers().FirstOrDefault(p => IsHuman(p) && p.TeamNum is 2 or 3);

    private static Vector3 Feet(CCSPlayerController p)
    {
        var o = p.PlayerPawn.Value!.AbsOrigin!;
        return new(o.X, o.Y, o.Z);
    }

    private static Vector3 EyeOf(CCSPlayerController p) => Feet(p) + new Vector3(0, 0, p.PlayerPawn.Value!.ViewOffset.Z);
    private static Vector At(Vector3 v) => new(v.X, v.Y, v.Z);

    private static void Say(CCSPlayerController p, string text) => p.PrintToChat($" {ChatColors.Gold}[Crossfire] {ChatColors.White}{text}");

    private static void SetHealth(CCSPlayerController p, int hp)
    {
        if (!Alive(p)) return;
        var pawn = p.PlayerPawn.Value!;
        if (hp > 100) pawn.MaxHealth = hp;
        pawn.Health = hp;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }

    /// <summary>Spare magazines never run out. You still have to reload.</summary>
    private static void TopUp(CCSPlayerController p)
    {
        foreach (var handle in p.PlayerPawn.Value?.WeaponServices?.MyWeapons ?? Enumerable.Empty<CounterStrikeSharp.API.Modules.Utils.CHandle<CBasePlayerWeapon>>())
        {
            if (handle.Value is not { IsValid: true } gun || gun.DesignerName.Contains("knife") || gun.DesignerName.Contains("grenade") || gun.DesignerName.Contains("flash")) continue;
            gun.ReserveAmmo[0] = 90;
            Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_pReserveAmmo");
        }
    }

    private void Later(float seconds, Action act)
    {
        var run = _run;
        AddTimer(seconds, () => { if (run == _run && _playing) act(); });
    }

    // ------------------------------------------------------------ spots

    private void NextSpot(CCSPlayerController player)
    {
        if (_back > 0) { _back--; Begin(player, _history[^(_back + 1)]); return; }
        var arena = _library.Next(_settings, _mineOnly);
        if (arena == null)
        {
            _playing = false;
            _arena = null;
            _nextTry = Server.CurrentTime + 1;
            player.PrintToCenter(!_library.HasFloor ? "Crossfire couldn't read this map. Try another one." : _library.Searching ? "Finding angles on this map..." : "No spots match these settings. Try another distance.");
            return;
        }
        _history.Add(arena);
        if (_history.Count > 50) _history.RemoveAt(0);
        Begin(player, arena);
    }

    private void Begin(CCSPlayerController player, Arena arena)
    {
        _arena = arena;
        _score = new Score();
        Server.ExecuteCommand(player.TeamNum == 3 ? "bot_join_team T" : "bot_join_team CT");
        Restart(player);
        Later(0.3f, () =>
        {
            var place = Alive(player) ? player.PlayerPawn.Value!.LastPlaceName : "";
            Say(player, $"{(string.IsNullOrEmpty(place) ? "New spot" : Spaced(place))}. {_settings.Kills} kills to clear, {arena.Peeks.Count} angles to watch.");
        });
    }

    private static string Spaced(string s) => string.Concat(s.Select((c, i) => i > 0 && char.IsUpper(c) && !char.IsUpper(s[i - 1]) ? " " + c : c.ToString()));

    /// <summary>Puts the player back on the spot and starts the fights over.</summary>
    private void Restart(CCSPlayerController player)
    {
        if (_arena is not { } arena || !Alive(player)) return;
        _run++;
        _playing = true;
        _score.Restart();
        foreach (var f in _fighters.Values) (f.Peek, f.Motion) = (null, null);

        player.PlayerPawn.Value!.Teleport(At(arena.Hold + new Vector3(0, 0, 2)), new QAngle(0, arena.Yaw, 0), new Vector(0, 0, 0));
        player.RemoveWeapons();
        foreach (var item in PlayerLoadout.ItemsFor(_settings.PlayerGun)) player.GiveNamedItem(item);
        player.ExecuteClientCommand("slot1");
        SetHealth(player, _settings.StartHealth);
        player.PrintToCenter("Get ready");

        var bots = Math.Min(_settings.AtOnce, arena.Peeks.Count);
        // After switching sides the old bots would be teammates
        if (Utilities.GetPlayers().Any(b => IsBot(b) && b.TeamNum == player.TeamNum)) Server.ExecuteCommand("bot_kick");
#if SMOKE
        bots++;
#endif
        Server.ExecuteCommand($"bot_quota {bots}");
        // Bots go behind their new corners at once, so none is left standing in the open, but wait to swing.
        _liveAt = Server.CurrentTime + 1.1f;
        foreach (var bot in Utilities.GetPlayers().Where(b => IsBot(b) && b.TeamNum != player.TeamNum).Take(bots).ToList())
            if (Alive(bot)) Send(bot); else bot.Respawn();
    }

    // ------------------------------------------------------------ bots

    /// <summary>Hides a bot behind a corner nobody else is using and plans its swing.</summary>
    private void Send(CCSPlayerController bot)
    {
        if (!_playing || _arena is not { } arena || !Alive(bot) || Player() is not { } player) return;
        if (!_fighters.TryGetValue(bot.Slot, out var f)) _fighters[bot.Slot] = f = new Fighter(bot.Slot);

        // Enough bots are already out to finish this spot.
        var busy = _fighters.Values.Count(o => o != f && o.Peek != null);
        if (_score.Kills + busy >= _settings.Kills) { (f.Peek, f.Motion) = (null, null); return; }

        var last = f.Peek;
        var free = arena.Peeks.Where(p => _fighters.Values.All(o => o == f || o.Peek != p)).ToList();
        if (free.Count > 1 && last != null) free.Remove(last);
        if (free.Count == 0) return;
        f.Peek = free[_rnd.Next(free.Count)];
        f.Tries = f.Stuck = 0;
        Plan(f);

        var items = BotLoadout.ItemsFor(_settings.BotWeapon, _rnd);
        if (items.Count > 0)
        {
            bot.RemoveWeapons();
            foreach (var item in items) bot.GiveNamedItem(item);
        }
        SetHealth(bot, _settings.BotHealth);
        bot.PlayerPawn.Value!.MoveType = MoveType_t.MOVETYPE_WALK;
        bot.PlayerPawn.Value.Teleport(At(f.Peek.Hide + new Vector3(0, 0, 1)), new QAngle(0, ArenaFinder.YawTo(f.Peek.Hide, Feet(player)), 0), new Vector(0, 0, 0));
    }

    private void Plan(Fighter f)
    {
        var p = f.Peek!;
        float To(Vector3 v) => Vector3.Distance(p.Hide, v);
        var speed = _settings.BotWeapon switch { 4 => 200f, 5 or 6 => 238f, _ => 215f };
        f.Motion = new PeekMotion(PeekMotion.Plan(_settings.PickStyle(_rnd), To(p.Edge), To(p.Out), To(p.Wide), speed, _rnd));
        var (min, max) = _settings.Delay;
        f.SwingAt = MathF.Max(Server.CurrentTime, _liveAt) + min + (float)_rnd.NextDouble() * (max - min);
        f.SeenAt = null;
    }

    private void OnTick()
    {
        if (!_cvarsSet) return;
        _library.Work(TimeSpan.FromMilliseconds(_playing ? 0.7 : 3));

        var player = Player();
        if (player == null)
        {
            if (_playing) { _playing = false; _arena = null; _run++; Server.ExecuteCommand("bot_quota 0"); }
            return;
        }
        if (!_playing)
        {
            if (_arena == null && Alive(player) && Server.CurrentTime >= _nextTry) NextSpot(player);
            return;
        }
        if (_arena is not { } arena || !Alive(player)) return;

        if (Vector3.Distance(Feet(player), arena.Hold) > Leash)
        {
            player.PrintToCenter("Stay near your spot");
            player.PlayerPawn.Value!.Teleport(At(arena.Hold + new Vector3(0, 0, 2)), null, new Vector(0, 0, 0));
        }

        var eye = EyeOf(player);
        foreach (var f in _fighters.Values)
        {
            var bot = Utilities.GetPlayerFromSlot(f.Slot);
            if (f.Peek != null && IsBot(bot) && Alive(bot)) Drive(f, bot!, eye);
        }
    }

    /// <summary>Pushes the bot along its line. The game still handles walls, footsteps, animation and gravity.</summary>
    private void Drive(Fighter f, CCSPlayerController bot, Vector3 eye)
    {
        var peek = f.Peek!;
        var motion = f.Motion!;
        var pawn = bot.PlayerPawn.Value!;
        var feet = Feet(bot);
        var jump = false;
        if (Server.CurrentTime >= f.SwingAt)
        {
            jump = motion.Step(Server.TickInterval);
            if (motion.Done)
            {
                // Back behind cover. Swing again from here, or show up somewhere else.
                f.Tries++;
                if (f.Tries >= 2 || _rnd.Next(2) == 0) { Send(bot); return; }
                Plan(f);
                return;
            }
        }

        var along = peek.Wide - peek.Hide;
        along = Vector3.Normalize(along with { Z = 0 });
        var want = peek.Hide + along * motion.Position;
        var error = (want - feet) with { Z = 0 };
        // The map caught the bot on something the search didn't see. Use another corner and forget this one.
        f.Stuck = error.Length() > 30 ? f.Stuck + 1 : 0;
        if (f.Stuck > 12)
        {
            if (_arena is { Peeks.Count: > 2 } arena && arena.Peeks.Remove(peek)) _library.Drop(peek);
            Send(bot);
            return;
        }
        // Ahead-of-time speed plus a pull towards the line, which also makes up for ground friction.
        var velocity = along * motion.Velocity + error * 12;
        if (velocity.Length() is var length and > 290) velocity *= 290 / length;
        pawn.AbsVelocity.X = velocity.X;
        pawn.AbsVelocity.Y = velocity.Y;
        if (jump) pawn.AbsVelocity.Z = 300;

        if (pawn.Bot is { } brain)
        {
            brain.IsCrouching = motion.Crouch;
            // Until it has seen the player the bot has nothing to look at, so it would run with its back to them.
            // After that its own aim takes over, at the speed the difficulty allows.
#if SMOKE
            if (_phase != "old")
#endif
            if (f.SeenAt == null || _settings.Harmless) Face(pawn, brain, feet, eye);
        }
        if (pawn.MovementServices is { } move) new CCSPlayer_MovementServices(move.Handle).DuckAmount = motion.Crouch ? 1 : 0;

#if SMOKE
        Watch(f, bot, along, feet);
#endif
        if (f.SeenAt == null && motion.Position > 0 && _library.World.Block(eye, feet + (motion.Crouch ? new Vector3(0, 0, 45) : Head)) == null)
            f.SeenAt = Server.CurrentTime;
    }

    private static void Face(CCSPlayerPawn pawn, CCSBot brain, Vector3 feet, Vector3 target)
    {
        var from = feet + new Vector3(0, 0, pawn.ViewOffset.Z);
        var yaw = ArenaFinder.YawTo(from, target);
        var flat = Vector2.Distance(new(from.X, from.Y), new(target.X, target.Y));
        var pitch = -MathF.Atan2(target.Z - from.Z, flat) * 180 / MathF.PI;
        (brain.LookYaw, brain.LookPitch) = (yaw, pitch);
        (pawn.EyeAngles.X, pawn.EyeAngles.Y) = (pitch, yaw);
        (pawn.V_angle.X, pawn.V_angle.Y) = (pitch, yaw);
    }

    // ------------------------------------------------------------ events

    [GameEventHandler]
    public HookResult OnSpawn(EventPlayerSpawn e, GameEventInfo info)
    {
        var who = e.Userid;
        if (IsBot(who))
        {
            if (_playing && Player() is { } p && Alive(p)) Later(0.12f, () => { if (IsBot(who)) Send(who!); });
        }
        else if (IsHuman(who) && who!.TeamNum is 2 or 3 && who.Slot == Player()?.Slot)
        {
            AddTimer(0.2f, () =>
            {
                if (!IsHuman(who) || !Alive(who)) return;
                if (_arena == null) return;             // OnTick picks the first spot
                if (_settings.SkipAfter > 0 && _score.Deaths >= _settings.SkipAfter) { Say(who, "Moving on."); NextSpot(who); }
                else Restart(who);
            });
        }
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnDeath(EventPlayerDeath e, GameEventInfo info)
    {
        var dead = e.Userid;
        if (IsBot(dead)) BotDied(dead!, e);
        else if (IsHuman(dead) && _playing && dead!.Slot == Player()?.Slot)
        {
            _score.Deaths++;
            _run++;
            foreach (var f in _fighters.Values) (f.Peek, f.Motion) = (null, null);
            if (_score.Deaths % 3 == 0) Adapt(dead, BotReaction.Ease(_settings.ReactionMs));
            AddTimer(0.8f, () => { if (IsHuman(dead) && !dead.PawnIsAlive && dead.TeamNum is 2 or 3) dead.Respawn(); });
        }
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnLeave(EventPlayerDisconnect e, GameEventInfo info)
    {
        if (e.Userid != null) _fighters.Remove(e.Userid.Slot);
        return HookResult.Continue;
    }

    private void BotDied(CCSPlayerController bot, EventPlayerDeath e)
    {
        if (!_fighters.TryGetValue(bot.Slot, out var f) || f.Peek == null || !_playing) return;
        var player = Player();
        if (player == null) return;
        var mine = e.Attacker?.IsValid == true && e.Attacker.Slot == player.Slot;
#if SMOKE
        mine = true;
#endif
        int? ms = f.SeenAt is { } seen ? (int)((Server.CurrentTime - seen) * 1000) : null;
        (f.Motion, f.SeenAt) = (null, null);
        f.Peek = null;

        if (mine)
        {
            _score.Kill(e.Headshot, ms);
            if (Alive(player)) SetHealth(player, _settings.HealthAfterKill(player.PlayerPawn.Value!.Health));
            if (Alive(player)) TopUp(player);
            player.PrintToCenter($"{_score.Kills} / {_settings.Kills}{(ms is { } t ? $"   {t} ms" : "")}{(e.Headshot ? "   headshot" : "")}");
            if (_score.Kills >= _settings.Kills) { Cleared(player); return; }
        }
        Later(0.3f, () => { if (IsBot(bot) && !bot.PawnIsAlive) bot.Respawn(); });
    }

    private void Cleared(CCSPlayerController player)
    {
#if SMOKE
        Note($"cleared, average {_score.AverageMs} ms");
#endif
        var s = _score;
        var time = s.AverageMs is { } ms ? $"{ms} ms average to kill, " : "";
        Say(player, $"{ChatColors.Green}Cleared!{ChatColors.White} {time}{s.HeadshotPercent}% headshots, {s.Deaths} {(s.Deaths == 1 ? "death" : "deaths")}.");
        player.PrintToCenter("Cleared");
        Adapt(player, BotReaction.AfterRoute(_settings.ReactionMs, s.Deaths));
        foreach (var f in _fighters.Values) (f.Peek, f.Motion) = (null, null);
        Later(1.2f, () =>
        {
            if (!Alive(player)) return;
            if (_settings.Repeat) { _score = new Score(); Restart(player); }
            else NextSpot(player);
        });
    }

    private void Adapt(CCSPlayerController player, int ms)
    {
        if (!_settings.Adaptive || ms == _settings.ReactionMs) return;
        Say(player, $"{(ms < _settings.ReactionMs ? "Clean" : "Easing off a little")}. Bots now react in {ms} ms.");
        _settings.ReactionMs = ms;
        ApplyReaction();
    }

    /// <summary>Headshots only: the player's body shots do nothing to bots.</summary>
    private HookResult OnDamage(CBaseEntity victim, CTakeDamageInfo info)
    {
        if (!_settings.HeadshotOnly || info.Attacker.Value is not { DesignerName: "player" } attacker || victim.DesignerName != "player") return HookResult.Continue;
        if (attacker.As<CCSPlayerPawn>().Bot != null || victim.As<CCSPlayerPawn>().Bot == null) return HookResult.Continue;
        if (info.GetHitGroup() is HitGroup_t.HITGROUP_HEAD or HitGroup_t.HITGROUP_INVALID) return HookResult.Continue;
        info.Damage = 0;
        return HookResult.Changed;
    }

    // ------------------------------------------------------------ commands

    [ConsoleCommand("css_cross", "Crossfire: next, prev, restart, mine, all, hold, never, or a setting and its value")]
    public void OnCommand(CCSPlayerController? player, CommandInfo cmd)
    {
        if (!IsHuman(player) || player!.Slot != Player()?.Slot) return;
        var (name, value) = (cmd.ArgByIndex(1), cmd.ArgByIndex(2));
        switch (name)
        {
            case "next":
                _back = 0;
                if (Alive(player)) NextSpot(player);
                return;
            case "prev":
                if (_history.Count <= _back + 1) { Say(player, "This is the first spot."); return; }
                _back++;
                if (Alive(player)) Begin(player, _history[^(_back + 1)]);
                return;
            case "restart":
                _score = new Score();
                Restart(player);
                return;
            case "hold":
                HoldHere(player);
                return;
            case "never":
                if (_arena == null) return;
                _library.Block(_arena);
                _history.RemoveAll(a => a == _arena);
                _back = 0;
                Say(player, "You won't see that spot again.");
                NextSpot(player);
                return;
            case "mine" when _library.Mine.Count == 0:
                Say(player, "You haven't saved any spots on this map yet.");
                return;
            case "mine" or "all":
                _mineOnly = name == "mine";
                _library.Reshuffle();
                _back = 0;
                NextSpot(player);
                return;
            case "react" when BotReaction.Parse(value) is { } ms:
                if (ms != _settings.ReactionMs) { _settings.ReactionMs = ms; ApplyReaction(); }
                Say(player, $"Bots react in {ms} ms.");
                return;
            case "gun" when PlayerLoadout.ParseGun(value) is { } gun:
                _settings.PlayerGun = gun;
                if (_playing) { _score = new Score(); Restart(player); }
                return;
            case "bw" when BotLoadout.ParseBotWeapon(value) is { } weapon:
                _settings.BotWeapon = weapon;
                Say(player, "Bots pick up their new guns on the next swing.");
                return;
        }

        if (_settings.Set(name, value) is not { } reply)
        {
            Say(player, "Try !cross next, prev, restart, hold, never, mine or all.");
            return;
        }
        Say(player, reply);
        if (name == "harmless") { ApplyReaction(); if (_playing) { Server.ExecuteCommand("bot_kick"); _score = new Score(); Restart(player); } }
        if (name == "range") { _library.Reshuffle(); _back = 0; NextSpot(player); }
        else if (name is "atonce" or "kills" && _playing) { _score = new Score(); Restart(player); }
    }

    /// <summary>Makes a spot out of wherever the player is standing and looking.</summary>
    private void HoldHere(CCSPlayerController player)
    {
        if (!Alive(player)) return;
        var seed = new Seed(Feet(player), player.PlayerPawn.Value!.EyeAngles.Y);
        if (_library.Build(seed) is not { } arena)
        {
            Say(player, "No corners in view from here. Turn towards an entrance, or stand further back.");
            return;
        }
        _library.Keep(seed);
        _history.Add(arena);
        _back = 0;
        Say(player, $"Saved. Found {arena.Peeks.Count} angles.");
        Begin(player, arena);
    }
}
