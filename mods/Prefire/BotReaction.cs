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

    /// <summary>Rewrites the bot behaviour config. Aim snaps at the fastest setting and is smoother above it.</summary>
    public static string Rewrite(string kv3, int ms)
    {
        ms = Clamp(ms);
        kv3 = SetNumber(kv3, "reaction_time", ms / 1000.0);
        return SetNumber(kv3, "aim_target_acquisition_lerp_time", ms <= Fastest ? 0.00005 : ms / 2500.0);
    }

    private static string SetNumber(string kv3, string key, double value) =>
        Regex.Replace(kv3, $@"(?m)^(\s*{key} = )[0-9.]+", m => m.Groups[1].Value + value.ToString("0.#####", CultureInfo.InvariantCulture));
}
