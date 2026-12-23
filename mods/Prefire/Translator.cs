using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using Microsoft.Extensions.Localization;
using System.Globalization;
using CounterStrikeSharp.API.Modules.Utils;

namespace OpenPrefirePrac;

public class Translator
{
    private IStringLocalizer _localizer;
    private string _pluginPath;
    private string _defaultCulture;

    // Replace Dictionary with PlayerLanguageManager if that is better.
    private readonly Dictionary<ulong, string> _languageManager = new();

    public Translator(IStringLocalizer localizer, string moduleDirectory, string defaultCulture)
    {
        _localizer = localizer;
        _pluginPath = moduleDirectory;
        _defaultCulture = "en";

    }

    public void RecordPlayerCulture(CCSPlayerController player)
    {
        // TODO: Find a way to make this compatible with the !lang command.
        // System.Globalization.CultureInfo language = player.GetLanguage();

        var steamId = player.SteamID;

        // If the player has already been registered, do nothing.
        if (_languageManager.ContainsKey(steamId))
            return;
        _languageManager.Add(steamId, _defaultCulture);
    }

    public string Translate(CCSPlayerController player, string tokenToLocalize)
    {
        var steamId = player.SteamID;

        if (!_languageManager.ContainsKey(steamId))
            _languageManager[steamId] = _defaultCulture;
        var playerCulture = _languageManager[steamId];

        using (new WithTemporaryCulture(CultureInfo.GetCultureInfo(playerCulture)))
        {
            return ParseMsg(_localizer[tokenToLocalize]);
        }
    }

    public string Translate(CCSPlayerController player, string tokenToLocalize, params object[] arguments)
    {
        var steamId = player.SteamID;

        if (!_languageManager.ContainsKey(steamId))
            _languageManager[steamId] = _defaultCulture;
        var playerCulture = _languageManager[steamId];

        using (new WithTemporaryCulture(CultureInfo.GetCultureInfo(playerCulture)))
        {
            return ParseMsg(_localizer[tokenToLocalize, arguments]);
        }
    }

    public void UpdatePlayerCulture(ulong steamId, string cultureCode)
    {
        _languageManager[steamId] = cultureCode;
    }

    private string ParseMsg(string coloredMsg)
    {
        return coloredMsg
            .Replace("[GREEN]", " " + ChatColors.Green.ToString())
            .Replace("[RED]", " " + ChatColors.Red.ToString())
            .Replace("[YELLOW]", " " + ChatColors.Yellow.ToString())
            .Replace("[BLUE]", " " + ChatColors.Blue.ToString())
            .Replace("[PURPLE]", " " + ChatColors.Purple.ToString())
            .Replace("[ORANGE]", " " + ChatColors.Orange.ToString())
            .Replace("[WHITE]", " " + ChatColors.White.ToString())
            .Replace("[NORMAL]", " " + ChatColors.White.ToString())
            .Replace("[GREY]", " " + ChatColors.Grey.ToString())
            .Replace("[LIGHT_RED]", " " + ChatColors.LightRed.ToString())
            .Replace("[LIGHT_BLUE]", " " + ChatColors.LightBlue.ToString())
            .Replace("[LIGHT_PURPLE]", " " + ChatColors.LightPurple.ToString())
            .Replace("[LIGHT_YELLOW]", ChatColors.LightYellow.ToString())
            .Replace("[DARK_RED]", " " + ChatColors.DarkRed.ToString())
            .Replace("[DARK_BLUE]", " " + ChatColors.DarkBlue.ToString())
            .Replace("[BLUE_GREY]", " " + ChatColors.BlueGrey.ToString())
            .Replace("[OLIVE]", " " + ChatColors.Olive.ToString())
            .Replace("[LIME]", " " + ChatColors.Lime.ToString())
            .Replace("[GOLD]", " " + ChatColors.Gold.ToString())
            .Replace("[SILVER]", " " + ChatColors.Silver.ToString())
            .Replace("[MAGENTA]", " " + ChatColors.Magenta.ToString());
    }
}
