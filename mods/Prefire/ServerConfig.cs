using System.Text.Json;

namespace OpenPrefirePrac;

public class DefaultConfig
{
    public int Difficulty { get; set; } = 3;

    public int TrainingMode { get; set; } = 0;

    public int BotWeapon {get; set; } = 0;

    public string PlayerGun { get; set; } = "ak";

    public int Jitter { get; set; } = 0;

    public int HeadshotOnly { get; set; } = 0;

    public int Xray { get; set; } = 0;

    // EZGG Prac: settings the launcher writes before every start.
    public int Repeat { get; set; } = RepeatSetting.Off;

    public int AutoSkip { get; set; } = 0;

    public int ReactionMs { get; set; } = BotReaction.Fastest;

    public int Adaptive { get; set; } = 0;

    public int BotHealth { get; set; } = 100;

    public int Harmless { get; set; } = 0;

    /*
     * 0 = chat menus.
     * 1 = screen menus drawn by this plugin in the centre of the screen (W/S/A/D/Tab, or bound keys).
    */
    public int MenuType { get; set; } = 1;

    /*
     * Rows of a screen menu visible at once (1-8); longer menus scroll.
    */
    public int MenuRows { get; set; } = 7;

    /*
     * 0 = disabled.
     * 1 = css based aim lock.
     * 2 = behavior tree based aim lock (hard).
    */
    public int BotAimLock {get; set; } = 1;

    public int EquipPlayer { get; set; } = 1;

    private string _moduleDirectory = "";

    public DefaultConfig()
    {
        // DeserializeConstructor
    }

    public DefaultConfig(string moduleDirectory)
    {
        _moduleDirectory = moduleDirectory;
    }
    
    public void LoadDefaultSettings()
    {
        string path = $"{_moduleDirectory}/default_cfg.json";

        if (!File.Exists(path))
        {
            // Use default settings
            Console.WriteLine("[OpenPrefirePrac] No custom settings provided. Will use default settings.");
        }
        else
        {
            // Load settings from default_cfg.json
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,

            };

            string jsonString = File.ReadAllText(path);
            
            try
            {
                DefaultConfig jsonConfig = JsonSerializer.Deserialize<DefaultConfig>(jsonString, options)!;

                if (jsonConfig.Difficulty > -1 && jsonConfig.Difficulty < 6)
                {
                    Difficulty = jsonConfig.Difficulty;
                }

                if (jsonConfig.TrainingMode > -1 && jsonConfig.TrainingMode < 2)
                {
                    TrainingMode = jsonConfig.TrainingMode;
                }
                
                if (jsonConfig.BotWeapon > -1 && jsonConfig.BotWeapon < 8)
                {
                    BotWeapon = jsonConfig.BotWeapon;
                }

                var playerGun = string.IsNullOrEmpty(jsonConfig.PlayerGun) ? null : PlayerLoadout.ParseGun(jsonConfig.PlayerGun);
                if (playerGun != null)
                {
                    PlayerGun = playerGun;
                }

                if (jsonConfig.Jitter >= 0 && jsonConfig.Jitter <= SpawnJitter.Max)
                {
                    Jitter = jsonConfig.Jitter;
                }

                if (jsonConfig.HeadshotOnly > -1 && jsonConfig.HeadshotOnly < 2)
                {
                    HeadshotOnly = jsonConfig.HeadshotOnly;
                }

                if (jsonConfig.Xray > -1 && jsonConfig.Xray < 2)
                {
                    Xray = jsonConfig.Xray;
                }

                Repeat = jsonConfig.Repeat >= RepeatSetting.Infinite ? jsonConfig.Repeat : RepeatSetting.Off;
                AutoSkip = Math.Max(0, jsonConfig.AutoSkip);
                ReactionMs = BotReaction.Clamp(jsonConfig.ReactionMs);
                Adaptive = jsonConfig.Adaptive == 1 ? 1 : 0;
                Harmless = jsonConfig.Harmless == 1 ? 1 : 0;
                BotHealth = Math.Clamp(jsonConfig.BotHealth, 1, 1000);

                if (jsonConfig.MenuType > -1 && jsonConfig.MenuType < 2)
                {
                    MenuType = jsonConfig.MenuType;
                }

                if (jsonConfig.MenuRows > 0 && jsonConfig.MenuRows < 9)
                {
                    MenuRows = jsonConfig.MenuRows;
                }

                if (jsonConfig.BotAimLock > -1 && jsonConfig.BotAimLock < 3)
                {
                    BotAimLock = jsonConfig.BotAimLock;
                }

                if (jsonConfig.EquipPlayer > -1 && jsonConfig.EquipPlayer < 2)
                {
                    EquipPlayer = jsonConfig.EquipPlayer;
                }

                Console.WriteLine($"[OpenPrefirePrac] Using default settings: Difficulty = {Difficulty}, TrainingMode = {TrainingMode}, BotWeapon = {BotWeapon}, PlayerGun = {PlayerGun}, Jitter = {Jitter}, HeadshotOnly = {HeadshotOnly}, Xray = {Xray}, MenuType = {MenuType}, MenuRows = {MenuRows}, BotAimLock = {BotAimLock}, EquipPlayer = {EquipPlayer}");
            }
            catch (System.Exception)
            {
                Console.WriteLine("[OpenPrefirePrac] Failed to load custom settings. Will use default settings.");
            }
        }
    }
}
