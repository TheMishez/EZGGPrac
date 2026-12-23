using System.Text.Json;

namespace EZGGCrossfire;

/// <summary>Written by the launcher before every start, and changed live with css_cross.</summary>
public sealed class Settings
{
    public int Kills { get; set; } = 8;
    public int AtOnce { get; set; } = 1;
    public string Pace { get; set; } = "normal";
    public string Style { get; set; } = "mix";
    public string Range { get; set; } = "any";
    public bool Repeat { get; set; }
    public int SkipAfter { get; set; } = 3;
    public int ReactionMs { get; set; } = 300;
    public bool Adaptive { get; set; }
    public bool HeadshotOnly { get; set; }
    public string PlayerGun { get; set; } = "ak";
    public int BotWeapon { get; set; } = 2;
    public int BotHealth { get; set; } = 100;
    public int Heal { get; set; } = 3;
    public bool SimpleBots { get; set; }
    public bool Harmless { get; set; }

    public static readonly string[] Paces = ["slow", "normal", "fast"];
    public static readonly string[] Styles = ["mix", "swing", "wide", "jiggle", "jump", "crouch"];
    public static readonly string[] Ranges = ["any", "close", "mid", "long"];

    public static Settings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))?.Checked() ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private Settings Checked()
    {
        var d = new Settings();
        Kills = Math.Clamp(Kills, 1, 50);
        AtOnce = Math.Clamp(AtOnce, 1, 3);
        if (!Paces.Contains(Pace)) Pace = d.Pace;
        if (!Styles.Contains(Style)) Style = d.Style;
        if (!Ranges.Contains(Range)) Range = d.Range;
        SkipAfter = Math.Clamp(SkipAfter, 0, 20);
        ReactionMs = Math.Clamp(ReactionMs, 50, 1000);
        BotHealth = Math.Clamp(BotHealth, 1, 1000);
        Heal = Math.Clamp(Heal, 0, 5);
        BotWeapon = Math.Clamp(BotWeapon, 0, 7);
        return this;
    }

    /// <summary>Seconds a bot waits behind cover before it swings.</summary>
    public (float min, float max) Delay => Pace switch { "slow" => (0.8f, 2.2f), "fast" => (0.05f, 0.4f), _ => (0.25f, 1.2f) };

    public bool InRange(float distance) => Range switch
    {
        "close" => distance < 900,
        "mid" => distance is >= 700 and < 1500,
        "long" => distance >= 1300,
        _ => true,
    };

    public Style PickStyle(Random r) => Style switch
    {
        "swing" => EZGGCrossfire.Style.Swing,
        "wide" => EZGGCrossfire.Style.Wide,
        "jiggle" => EZGGCrossfire.Style.Jiggle,
        "jump" => EZGGCrossfire.Style.Jump,
        "crouch" => EZGGCrossfire.Style.Crouch,
        _ => r.Next(100) switch
        {
            < 46 => EZGGCrossfire.Style.Swing,
            < 74 => EZGGCrossfire.Style.Wide,
            < 91 => EZGGCrossfire.Style.Jiggle,
            < 97 => EZGGCrossfire.Style.Crouch,
            _ => EZGGCrossfire.Style.Jump,
        },
    };

    /// <summary>Applies "name value". Returns what to tell the player, or null if it made no sense.</summary>
    public string? Set(string name, string value)
    {
        bool? toggle = value switch { "on" => true, "off" => false, _ => null };
        int? number = int.TryParse(value, out var n) ? n : null;
        switch (name)
        {
            case "kills" when number is >= 1 and <= 50: Kills = n; return $"{n} kills to clear a spot.";
            case "atonce" when number is >= 1 and <= 3: AtOnce = n; return n == 1 ? "One bot at a time." : $"{n} bots at once.";
            case "pace" when Paces.Contains(value): Pace = value; return $"Pace: {value}.";
            case "style" when Styles.Contains(value): Style = value; return $"Peeks: {value}.";
            case "range" when Ranges.Contains(value): Range = value; return $"Distance: {value}.";
            case "repeat" when toggle != null: Repeat = toggle.Value; return Repeat ? "Staying on this spot." : "New spot after each clear.";
            case "skip" when value == "off" || number is >= 1 and <= 20: SkipAfter = number ?? 0; return SkipAfter == 0 ? "Never skipping spots." : $"Skipping a spot after {n} deaths.";
            case "adapt" when toggle != null: Adaptive = toggle.Value; return $"Adaptive difficulty is {value}.";
            case "hs" when toggle != null: HeadshotOnly = toggle.Value; return $"Headshots only: {value}.";
            case "harmless" when toggle != null: Harmless = toggle.Value; return Harmless ? "Bots won't shoot back." : "Bots shoot back.";
            case "bothp" when number is >= 1 and <= 1000: BotHealth = n; return $"Bots have {n} HP.";
            case "heal" when number is >= 0 and <= 5: Heal = n; return "Healing changed.";
            default: return null;
        }
    }

    /// <summary>Same options as Prefire.</summary>
    public int HealthAfterKill(int now) => Heal switch { 2 => now + 25, 3 => 100, 4 => now + 100, 5 => now + 500, _ => now };
    public int StartHealth => Heal is 1 or 5 ? 500 : 100;
}
