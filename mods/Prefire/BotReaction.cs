using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenPrefirePrac;

/// <summary>EZGG Prac: how fast bots react, and how that adapts to the player.</summary>
public static class BotReaction
{
    public const int Fastest = 50;
    public const int Slowest = 1000;

    public static int Clamp(int ms) => Math.Clamp(ms, Fastest, Slowest);

    public static int? Parse(string token) =>
        int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms >= Fastest && ms <= Slowest ? ms : null;

    /// <summary>A clean route makes bots 15% faster, one death changes nothing, more deaths make them 20% slower.</summary>
    public static int AfterRoute(int ms, int deaths) => deaths switch
    {
        0 => Clamp((int)Math.Round(ms * 0.85)),
        1 => ms,
        _ => Ease(ms),
    };

    /// <summary>Also used mid-route, so someone who is stuck gets easier bots without having to finish.</summary>
    public static int Ease(int ms) => Clamp((int)Math.Round(ms * 1.2));

    // How the bots aim, from the fastest setting (instant snaps) to 500 ms, which matches the game's own
    // everyday bots. Slower settings keep that aim and only react later.
    private static readonly (string key, double fast, double slow)[] Aim =
    [
        ("aim_target_acquisition_lerp_time", 0.00005, 0.5),
        ("aim_target_acquisition_lerp_time_deviation", 0, 0.1),
        ("aim_target_acquisition_angle_penalty", 0, 6),
        ("aim_target_acquisition_angle_penalty_deviation", 0.05, 1.8),
        ("aim_target_acquisition_angle_penalty_reduction_ratio", 1, 0.5),
        ("aim_target_acquisition_angle_lerp_bias", 0, 0.6),
        ("aim_target_tracking_lerp_time", 0.00005, 0.3),
        ("aim_target_tracking_lerp_time_deviation", 0, 0.08),
        ("aim_target_tracking_focus_interval", 0.00005, 0.2),
        ("aim_target_tracking_focus_interval_deviation", 0, 0.04),
        ("aim_target_tracking_angle_lerp_bias", 0.00005, 0.45),
        ("aim_max_duration", 0.00005, 1),
        ("aim_max_duration_deviation", 0, 0.3),
    ];

    /// <summary>Rewrites the bot behaviour config for a reaction time.</summary>
    public static string Rewrite(string kv3, int ms)
    {
        ms = Clamp(ms);
        kv3 = SetNumber(kv3, "reaction_time", ms / 1000.0);
        var t = Math.Clamp((ms - Fastest) / 450.0, 0, 1);
        foreach (var (key, fast, slow) in Aim) kv3 = SetNumber(kv3, key, fast + (slow - fast) * t);
        // Only the fastest bots may fire before they are on target.
        kv3 = SetNumber(kv3, "aim_ready_angle_tolerance", ms == Fastest ? 60 : 4);
        kv3 = SetNumber(kv3, "aim_new_target_angle_tolerance", ms == Fastest ? 0.1 : 30);
        return SetNumber(kv3, "aim_target_acquisition_angle_tolerance", ms == Fastest ? 15 : 1);
    }

    private static string SetNumber(string kv3, string key, double value) =>
        Regex.Replace(kv3, $@"(?m)^(\s*{key} = )[0-9.]+", m => m.Groups[1].Value + value.ToString("0.#####", CultureInfo.InvariantCulture));
}
