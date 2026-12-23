//! Everything that touches the dedicated server's files: finding mod releases,
//! unpacking them, patching gameinfo.gi and writing per-mode configs.

use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;
use std::fs;
use std::io::{self, Read, Write};
use std::path::{Path, PathBuf};

pub type Res<T> = Result<T, String>;

pub fn err<E: std::fmt::Display>(what: &str) -> impl Fn(E) -> String + '_ {
    move |e| format!("{what}: {e}")
}

/// Folder layout under the chosen install directory.
#[derive(Clone)]
pub struct Layout {
    pub root: PathBuf,
}

impl Layout {
    pub fn new(root: impl Into<PathBuf>) -> Self {
        Self { root: root.into() }
    }
    pub fn steamcmd_dir(&self) -> PathBuf {
        self.root.join("steamcmd")
    }
    pub fn steamcmd(&self) -> PathBuf {
        self.steamcmd_dir().join("steamcmd.exe")
    }
    pub fn server(&self) -> PathBuf {
        self.root.join("server")
    }
    pub fn exe(&self) -> PathBuf {
        self.server().join("game").join("bin").join("win64").join("cs2.exe")
    }
    pub fn csgo(&self) -> PathBuf {
        self.server().join("game").join("csgo")
    }
    pub fn css(&self) -> PathBuf {
        self.csgo().join("addons").join("counterstrikesharp")
    }
    pub fn plugins(&self) -> PathBuf {
        self.css().join("plugins")
    }
    pub fn bridge(&self) -> PathBuf {
        self.plugins().join("EZGGBridge")
    }
    pub fn downloads(&self) -> PathBuf {
        self.root.join("downloads")
    }
    pub fn versions_file(&self) -> PathBuf {
        self.root.join("mods.json")
    }
    pub fn manifest(&self) -> PathBuf {
        self.server().join("steamapps").join("appmanifest_730.acf")
    }
    pub fn versions(&self) -> BTreeMap<String, String> {
        fs::read_to_string(self.versions_file()).ok().and_then(|s| serde_json::from_str(&s).ok()).unwrap_or_default()
    }
    pub fn game_installed(&self) -> bool {
        self.exe().is_file() && fs::read_to_string(self.manifest()).is_ok_and(|s| manifest_complete(&s))
    }
    pub fn mods_installed(&self) -> bool {
        let v = self.versions();
        MODS.iter().all(|m| v.contains_key(m.key))
    }
}

fn acf_number(acf: &str, key: &str) -> Option<u64> {
    acf.lines().find_map(|l| {
        let mut p = l.split('"').filter(|s| !s.trim().is_empty());
        if p.next() == Some(key) {
            p.next()?.parse().ok()
        } else {
            None
        }
    })
}

/// (bytes done, bytes in total) from Steam's own bookkeeping, when it has any.
pub fn steam_download(acf: &str) -> Option<(u64, u64)> {
    let total = acf_number(acf, "BytesToDownload").filter(|t| *t > 0)?;
    Some((acf_number(acf, "BytesDownloaded")?.min(total), total))
}

pub fn folder_size(d: &Path) -> u64 {
    fs::read_dir(d)
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| match e.metadata() {
            Ok(m) if m.is_dir() => folder_size(&e.path()),
            Ok(m) => m.len(),
            Err(_) => 0,
        })
        .sum()
}

/// StateFlags 4 = fully installed, nothing pending.
pub fn manifest_complete(acf: &str) -> bool {
    acf.lines().any(|l| {
        let mut p = l.split('"').filter(|s| !s.trim().is_empty());
        p.next() == Some("StateFlags") && p.next() == Some("4")
    })
}

/// The mods must never go into the CS2 copy you play on.
pub fn check_install_dir(dir: &Path) -> Res<()> {
    if !dir.is_absolute() {
        return Err("Pick a full folder path.".into());
    }
    if dir.parent().is_none() {
        return Err("Pick a folder, not a whole drive.".into());
    }
    let in_steam = dir.components().any(|c| c.as_os_str().to_string_lossy().eq_ignore_ascii_case("steamapps"));
    if in_steam || dir.join("game").join("csgo").exists() || dir.join("csgo").exists() {
        return Err("That looks like your real CS2 install. Pick a separate folder so your own game stays unmodified.".into());
    }
    Ok(())
}

// ---------------------------------------------------------------- releases

pub enum Source {
    /// Built from mods/ and packed into this exe.
    Bundled,
    Metamod,
    GitHub(&'static str),
}

pub struct Mod {
    pub key: &'static str,
    pub source: Source,
    /// Is this the release file we need?
    pub wants: fn(&str) -> bool,
    /// Where the archive's root goes, relative to game/csgo.
    pub into: &'static str,
}

/// Empty when the exe was built without `mods/` being built first.
static BUNDLE: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/mods.zip"));

pub fn bundle_version() -> String {
    use sha2::{Digest, Sha256};
    Sha256::digest(BUNDLE).iter().take(6).map(|b| format!("{b:02x}")).collect()
}

/// Puts our own mods in place when this exe carries different ones than the
/// server has. Quick and offline, so it runs before every start.
pub fn install_bundle(l: &Layout, force: bool) -> Res<()> {
    if BUNDLE.is_empty() {
        return Err("This copy of EZGG Prac was built without its mods. Use build.cmd or the exe from GitHub Actions.".into());
    }
    let mut have = l.versions();
    let v = bundle_version();
    if !force && have.get("EZGG mods") == Some(&v) {
        return Ok(());
    }
    enable_all(l)?;
    unzip_from(io::Cursor::new(BUNDLE), "the practice mods", &l.csgo())?;
    have.insert("EZGG mods".into(), v);
    write_versions(l, &have)
}

pub fn write_versions(l: &Layout, v: &BTreeMap<String, String>) -> Res<()> {
    fs::write(l.versions_file(), serde_json::to_string_pretty(v).unwrap_or_default()).map_err(err("Could not record mod versions"))
}

pub const MODS: &[Mod] = &[
    Mod { key: "Metamod", source: Source::Metamod, wants: |n| n.starts_with("mmsource-") && n.ends_with("-windows.zip"), into: "" },
    Mod {
        key: "CounterStrikeSharp",
        source: Source::GitHub("roflmuffin/CounterStrikeSharp"),
        wants: |n| n.starts_with("counterstrikesharp-with-runtime-windows-") && n.ends_with(".zip"),
        into: "",
    },
    Mod {
        key: "MatchZy",
        source: Source::GitHub("shobhit-pathak/MatchZy"),
        wants: |n| n.starts_with("MatchZy-") && n.ends_with(".zip") && !n.contains("with-cssharp"),
        into: "",
    },
    Mod { key: "EZGG mods", source: Source::Bundled, wants: |_| false, into: "" },
];

#[derive(Debug, Clone, PartialEq)]
pub struct Asset {
    pub version: String,
    pub name: String,
    pub url: String,
    pub sha256: Option<String>,
}

#[derive(Deserialize)]
pub struct GhRelease {
    tag_name: String,
    #[serde(default)]
    draft: bool,
    #[serde(default)]
    prerelease: bool,
    assets: Vec<GhAsset>,
}

#[derive(Deserialize)]
pub struct GhAsset {
    name: String,
    browser_download_url: String,
    #[serde(default)]
    digest: Option<String>,
}

/// Newest release that actually has the file we need; stable ones first.
pub fn pick_github(list: &[GhRelease], wants: fn(&str) -> bool) -> Option<Asset> {
    let find = |pre: bool| {
        list.iter().filter(|r| !r.draft && r.prerelease == pre).find_map(|r| {
            r.assets.iter().find(|a| wants(&a.name)).map(|a| Asset {
                version: r.tag_name.clone(),
                name: a.name.clone(),
                url: a.browser_download_url.clone(),
                sha256: a.digest.as_deref().and_then(|d| d.strip_prefix("sha256:")).map(str::to_lowercase),
            })
        })
    };
    find(false).or_else(|| find(true))
}

/// The Metamod dev page lists builds newest first.
pub fn pick_metamod(html: &str, wants: fn(&str) -> bool) -> Option<Asset> {
    html.split(['"', '\'']).filter(|s| s.starts_with("https://")).find_map(|url| {
        let name = url.rsplit('/').next()?;
        wants(name).then(|| Asset {
            version: name.trim_start_matches("mmsource-").trim_end_matches("-windows.zip").into(),
            name: name.into(),
            url: url.into(),
            sha256: None,
        })
    })
}

pub fn agent() -> ureq::Agent {
    ureq::Agent::config_builder().user_agent("EZGG-Prac").timeout_connect(Some(std::time::Duration::from_secs(20))).build().into()
}

pub fn latest(m: &Mod) -> Res<Asset> {
    let what = format!("Could not check for {}", m.key);
    let get = |url: &str| -> Res<String> {
        agent().get(url).call().map_err(err(&what))?.body_mut().with_config().limit(50 << 20).read_to_string().map_err(err(&what))
    };
    let found = match m.source {
        Source::Bundled => None,
        Source::Metamod => pick_metamod(&get("https://www.metamodsource.net/downloads.php?branch=dev")?, m.wants),
        Source::GitHub(repo) => {
            let body = get(&format!("https://api.github.com/repos/{repo}/releases?per_page=20"))?;
            let list: Vec<GhRelease> = serde_json::from_str(&body).map_err(err(&what))?;
            pick_github(&list, m.wants)
        }
    };
    found.ok_or_else(|| format!("{what}: no Windows download on its release page."))
}

/// `progress` gets a percentage and returns false to cancel.
pub fn download(url: &str, to: &Path, sha256: Option<&str>, mut progress: impl FnMut(f64) -> bool) -> Res<()> {
    use sha2::{Digest, Sha256};
    let what = format!("Download failed ({url})");
    let mut resp = agent().get(url).call().map_err(err(&what))?;
    let total = resp.headers().get("content-length").and_then(|v| v.to_str().ok()?.parse::<u64>().ok()).unwrap_or(0);
    make_parent(to)?;
    let mut out = fs::File::create(to).map_err(err(&what))?;
    let (mut hash, mut done, mut buf) = (Sha256::new(), 0u64, vec![0u8; 1 << 16]);
    let mut body = resp.body_mut().as_reader();
    loop {
        let n = body.read(&mut buf).map_err(err(&what))?;
        if n == 0 {
            break;
        }
        out.write_all(&buf[..n]).map_err(err(&what))?;
        hash.update(&buf[..n]);
        done += n as u64;
        let pct = if total > 0 { done as f64 / total as f64 * 100.0 } else { 0.0 };
        if !progress(pct) {
            return Err("Cancelled.".into());
        }
    }
    if total > 0 && done != total {
        return Err(format!("{what}: the connection dropped early."));
    }
    if let Some(want) = sha256 {
        let got: String = hash.finalize().iter().map(|b| format!("{b:02x}")).collect();
        if got != want {
            return Err(format!("{what}: the file doesn't match its published checksum."));
        }
    }
    Ok(())
}

fn make_parent(p: &Path) -> Res<()> {
    match p.parent() {
        Some(d) => fs::create_dir_all(d).map_err(err("Could not create a folder")),
        None => Ok(()),
    }
}

/// Files that are yours once they exist; updates must not reset them.
fn is_user_file(rel: &Path) -> bool {
    let s = rel.to_string_lossy().replace('\\', "/").to_lowercase();
    ["cfg/matchzy/savednades.json", "cfg/matchzy/admins.json", "cfg/matchzy/whitelist.cfg", "cfg/matchzy/database.json"]
        .iter()
        .any(|f| s.ends_with(f))
}

pub fn unzip(archive: &Path, dest: &Path) -> Res<()> {
    let name = archive.display().to_string();
    unzip_from(fs::File::open(archive).map_err(err(&format!("Could not open {name}")))?, &name, dest)
}

fn unzip_from(src: impl Read + io::Seek, name: &str, dest: &Path) -> Res<()> {
    let what = format!("Could not unpack {name}");
    let mut z = zip::ZipArchive::new(src).map_err(err(&what))?;
    for i in 0..z.len() {
        let mut f = z.by_index(i).map_err(err(&what))?;
        // enclosed_name refuses paths that climb out of the destination
        let rel = f.enclosed_name().ok_or_else(|| format!("{what}: unsafe path in archive"))?;
        let to = dest.join(&rel);
        if f.is_dir() {
            fs::create_dir_all(&to).map_err(err(&what))?;
            continue;
        }
        if to.exists() && is_user_file(&rel) {
            continue;
        }
        make_parent(&to)?;
        let mut out = fs::File::create(&to).map_err(err(&what))?;
        io::copy(&mut f, &mut out).map_err(err(&what))?;
    }
    Ok(())
}

// ---------------------------------------------------------------- gameinfo.gi

/// Returns None when already patched. CS2 updates restore the original file,
/// so this runs before every start.
pub fn patch_gameinfo(src: &str) -> Res<Option<String>> {
    let is = |l: &str, a: &str, b: &str| {
        let mut w = l.split_whitespace();
        w.next() == Some(a) && w.next() == Some(b)
    };
    if src.lines().any(|l| is(l, "Game", "csgo/addons/metamod")) {
        return Ok(None);
    }
    let eol = if src.contains("\r\n") { "\r\n" } else { "\n" };
    let mut out = String::with_capacity(src.len() + 64);
    let mut done = false;
    for l in src.split_inclusive('\n') {
        out.push_str(l);
        if !done && is(l, "Game_LowViolence", "csgo_lv") {
            if !l.ends_with('\n') {
                out.push_str(eol);
            }
            out.push_str("\t\t\tGame\tcsgo/addons/metamod");
            out.push_str(eol);
            done = true;
        }
    }
    if done {
        Ok(Some(out))
    } else {
        Err("gameinfo.gi changed in a CS2 update, so the mod loader can't be hooked in.".into())
    }
}

pub fn ensure_gameinfo(l: &Layout) -> Res<()> {
    let p = l.csgo().join("gameinfo.gi");
    let src = fs::read_to_string(&p).map_err(err("Could not read gameinfo.gi"))?;
    if let Some(new) = patch_gameinfo(&src)? {
        fs::write(&p, new).map_err(err("Could not write gameinfo.gi"))?;
    }
    Ok(())
}

// ---------------------------------------------------------------- modes

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Mode {
    Prefire,
    Crossfire,
    Nades,
    Dm,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Options {
    pub mode: Mode,
    pub map: String,
    /// Route to start on joining; empty opens the in-game menu instead.
    pub route: String,
    pub reaction: u16,
    pub adaptive: bool,
    pub gun: String,
    pub bot_weapon: u8,
    pub bot_health: u16,
    pub heal: u8,
    pub full: bool,
    pub headshot: bool,
    pub xray: bool,
    pub jitter: u8,
    pub repeat: i16,
    pub auto_skip: u8,
    pub simple_bots: bool,
    pub harmless: bool,
    pub cross_kills: u8,
    pub cross_at_once: u8,
    pub cross_pace: String,
    pub cross_style: String,
    pub cross_range: String,
    pub cross_repeat: bool,
    pub cross_skip: u8,
    pub dm_bots: u8,
    pub dm_skill: u8,
    pub dm_headshot: bool,
    pub dm_ffa: bool,
}

impl Default for Options {
    fn default() -> Self {
        Self {
            mode: Mode::Prefire,
            map: "de_mirage".into(),
            route: String::new(),
            reaction: 300,
            adaptive: false,
            gun: "ak".into(),
            bot_weapon: 2,
            bot_health: 100,
            heal: 3,
            full: false,
            headshot: false,
            xray: false,
            jitter: 0,
            repeat: 0,
            auto_skip: 0,
            simple_bots: false,
            harmless: false,
            cross_kills: 8,
            cross_at_once: 1,
            cross_pace: "normal".into(),
            cross_style: "mix".into(),
            cross_range: "any".into(),
            cross_repeat: false,
            cross_skip: 3,
            dm_bots: 10,
            dm_skill: 2,
            dm_headshot: false,
            dm_ffa: true,
        }
    }
}

impl Options {
    pub fn plugin(&self) -> Option<&'static str> {
        match self.mode {
            Mode::Prefire => Some("OpenPrefirePrac"),
            Mode::Crossfire => Some("EZGGCrossfire"),
            Mode::Nades => Some("MatchZy"),
            Mode::Dm => None,
        }
    }
}

pub fn valid_map(m: &str) -> bool {
    !m.is_empty() && m.len() < 64 && m.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_')
}

const SWITCHED: [&str; 3] = ["OpenPrefirePrac", "MatchZy", "EZGGCrossfire"];

fn move_plugin(l: &Layout, name: &str, on: bool) -> Res<()> {
    let live = l.plugins().join(name);
    let parked = l.plugins().join("disabled").join(name);
    let (from, to) = if on { (parked, live) } else { (live, parked) };
    if !from.exists() {
        return Ok(());
    }
    if to.exists() {
        return Err(format!("There are two copies of {name} in the plugins folder. Delete {} and try again.", from.display()));
    }
    make_parent(&to)?;
    fs::rename(&from, &to)
        .map_err(|e| format!("Could not switch mods. Close any CS2 server window that is still open, then try again. ({e})"))
}

/// Both plugins take over bots, warmup and cvars, so only one is ever live.
pub fn set_active_plugin(l: &Layout, active: Option<&str>) -> Res<()> {
    SWITCHED.iter().try_for_each(|p| move_plugin(l, p, active == Some(p)))
}

/// Updates unpack into the live folder, so bring everything back first.
pub fn enable_all(l: &Layout) -> Res<()> {
    SWITCHED.iter().try_for_each(|p| move_plugin(l, p, true))
}

pub fn dm_cfg(o: &Options) -> String {
    let skill = o.dm_skill.min(5);
    [
        "// Written by EZGG Prac on every start".to_string(),
        "mp_do_warmup_period 0".into(),
        "mp_timelimit 60".into(),
        "mp_maxrounds 0".into(),
        "mp_autoteambalance 0".into(),
        "mp_limitteams 0".into(),
        "mp_autokick 0".into(),
        "bot_join_after_player 0".into(),
        format!("bot_difficulty {}", skill.min(3)),
        format!("custom_bot_difficulty {skill}"),
        "bot_quota_mode normal".into(),
        format!("bot_quota {}", o.dm_bots.min(20)),
        format!("mp_damage_headshot_only {}", o.dm_headshot as u8),
        format!("mp_teammates_are_enemies {}", o.dm_ffa as u8),
        String::new(),
    ]
    .join("\n")
}

const NADES_CFG: &str = "// Written by EZGG Prac on every start
matchzy_autostart_mode 2
matchzy_everyone_is_admin true
matchzy_demo_recording_enabled false
matchzy_kick_when_no_match_loaded false
matchzy_save_nades_as_global_enabled true
";

pub fn prepare(l: &Layout, o: &Options) -> Res<()> {
    if !valid_map(&o.map) {
        return Err("Pick a map first.".into());
    }
    ensure_gameinfo(l)?;
    set_active_plugin(l, o.plugin())?;
    if let Some(p) = o.plugin() {
        if !l.plugins().join(p).join(format!("{p}.dll")).is_file() {
            return Err(format!("{p} is missing. Run Update to put it back."));
        }
    }
    let (path, text) = match o.mode {
        Mode::Prefire => (
            l.plugins().join("OpenPrefirePrac").join("default_cfg.json"),
            serde_json::json!({
                "Difficulty": o.heal.min(5),
                "TrainingMode": o.full as u8,
                "BotWeapon": o.bot_weapon.min(7),
                "PlayerGun": o.gun,
                "Jitter": o.jitter.min(64),
                "HeadshotOnly": o.headshot as u8,
                "Xray": o.xray as u8,
                "Repeat": o.repeat.max(-1),
                "AutoSkip": o.auto_skip,
                "ReactionMs": o.reaction.clamp(50, 1000),
                "Adaptive": o.adaptive as u8,
                "BotHealth": o.bot_health.clamp(1, 1000),
                "Harmless": o.harmless as u8,
                "BotAimLock": if o.simple_bots { 0 } else { 2 },
                "EquipPlayer": 1
            })
            .to_string(),
        ),
        Mode::Crossfire => (
            l.plugins().join("EZGGCrossfire").join("settings.json"),
            serde_json::json!({
                "Kills": o.cross_kills,
                "AtOnce": o.cross_at_once,
                "Pace": o.cross_pace,
                "Style": o.cross_style,
                "Range": o.cross_range,
                "Repeat": o.cross_repeat,
                "SkipAfter": o.cross_skip,
                "ReactionMs": o.reaction,
                "Adaptive": o.adaptive,
                "HeadshotOnly": o.headshot,
                "PlayerGun": o.gun,
                "BotWeapon": o.bot_weapon,
                "BotHealth": o.bot_health,
                "Heal": o.heal,
                "SimpleBots": o.simple_bots,
                "Harmless": o.harmless
            })
            .to_string(),
        ),
        Mode::Nades => (l.csgo().join("cfg").join("MatchZy").join("config_override.cfg"), NADES_CFG.to_string()),
        Mode::Dm => (l.csgo().join("cfg").join("gamemode_deathmatch_server.cfg"), dm_cfg(o)),
    };
    make_parent(&path)?;
    fs::write(path, text).map_err(err("Could not write settings"))?;
    if o.mode == Mode::Nades {
        crate::lineups::merge_owners(l)?;
    }
    let bridge = l.bridge();
    fs::create_dir_all(bridge.join("inbox")).map_err(err("Could not write settings"))?;
    let _ = fs::remove_file(bridge.join("state.json"));
    fs::write(bridge.join("welcome.txt"), welcome(o)).map_err(err("Could not write settings"))
}

fn welcome(o: &Options) -> String {
    match o.mode {
        Mode::Prefire if valid_map(&o.route) => format!("css_freefrag prac {}\n", o.route),
        Mode::Prefire => "css_freefrag\n".into(),
        _ => String::new(),
    }
}

/// Must match `Allowed` in mods/Bridge/EZGGBridge.cs.
const ALLOWED: [&str; 11] = [
    "css_freefrag",
    "css_cross",
    "css_loadnade",
    "css_savenade",
    "css_rethrow",
    "css_last",
    "css_ff",
    "css_clear",
    "css_noflash",
    "css_bot",
    "css_nobots",
];

/// Hands a practice command to the server as if you had typed it in chat.
pub fn send(l: &Layout, line: &str) -> Res<()> {
    let ok =
        line.split(' ').next().is_some_and(|c| ALLOWED.contains(&c)) && line.chars().all(|c| c.is_alphanumeric() || " -_.+()".contains(c));
    if !ok {
        return Err("That command can't be sent.".into());
    }
    let n = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_micros();
    let inbox = l.bridge().join("inbox");
    // Written under another name first, so the server never reads half a file.
    let (tmp, done) = (inbox.join(format!("{n}.tmp")), inbox.join(format!("{n}.txt")));
    fs::write(&tmp, line).and_then(|_| fs::rename(&tmp, &done)).map_err(err("Could not reach the server"))
}

#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
#[serde(default)]
pub struct Live {
    pub map: String,
    pub player: Option<String>,
    pub playing: bool,
}

/// None until our mod has loaded in this session.
pub fn live(l: &Layout) -> Option<Live> {
    serde_json::from_str(&fs::read_to_string(l.bridge().join("state.json")).ok()?).ok()
}

pub fn server_args(o: &Options, port: u16) -> Vec<String> {
    let alias = if o.mode == Mode::Dm { "deathmatch" } else { "competitive" };
    let port = port.to_string();
    [
        "-dedicated",
        "-console",
        "-insecure",
        "-condebug",
        "-conclearlog",
        "-port",
        &port,
        "-maxplayers_override",
        "64",
        "+sv_lan",
        "1",
        "+sv_hibernate_when_empty",
        "0",
        "+game_alias",
        alias,
        "+map",
        &o.map,
    ]
    .map(String::from)
    .to_vec()
}

fn names(d: PathBuf) -> Vec<String> {
    let mut v: Vec<String> =
        fs::read_dir(d).into_iter().flatten().flatten().map(|e| e.file_name().to_string_lossy().into_owned()).collect();
    v.sort();
    v
}

#[derive(Serialize, Debug, PartialEq)]
pub struct Route {
    pub id: String,
    pub name: String,
}

#[derive(Serialize, Debug)]
pub struct MapInfo {
    pub id: String,
    pub routes: Vec<Route>,
}

/// Every bomb map the server has, with its prefire routes.
pub fn maps(l: &Layout) -> Vec<MapInfo> {
    let live = l.plugins().join("OpenPrefirePrac");
    let mod_dir = if live.exists() { live } else { l.plugins().join("disabled").join("OpenPrefirePrac") };
    let labels: BTreeMap<String, String> = fs::read_to_string(mod_dir.join("lang").join("en.json"))
        .ok()
        .and_then(|s| serde_json::from_str(s.trim_start_matches('\u{feff}')).ok())
        .unwrap_or_default();
    names(l.csgo().join("maps"))
        .into_iter()
        .filter_map(|n| n.strip_suffix(".vpk").map(String::from))
        .filter(|n| n.starts_with("de_") && !n.ends_with("_vanity") && !n.ends_with("_preview"))
        .map(|id| MapInfo {
            routes: names(mod_dir.join("maps").join(&id))
                .iter()
                .filter_map(|f| f.strip_suffix(".txt"))
                .map(|r| Route {
                    id: r.into(),
                    // A misspelling in the original mod's text
                    name: labels.get(&format!("map.{id}.{r}")).map_or_else(|| r.replace('_', " "), |n| n.replace("Attach ", "Attack ")),
                })
                .collect(),
            id,
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tmp(n: &str) -> PathBuf {
        let d = std::env::temp_dir().join(format!("ezggprac-{n}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&d);
        fs::create_dir_all(&d).unwrap();
        d
    }
    fn put(p: PathBuf, s: &str) {
        make_parent(&p).unwrap();
        fs::write(p, s).unwrap();
    }
    fn make_zip(p: &Path, files: &[(&str, &str)]) {
        let mut z = zip::ZipWriter::new(fs::File::create(p).unwrap());
        for (n, s) in files {
            z.start_file(*n, zip::write::SimpleFileOptions::default()).unwrap();
            z.write_all(s.as_bytes()).unwrap();
        }
        z.finish().unwrap();
    }

    #[test]
    fn gameinfo_patch() {
        let src =
            "\tSearchPaths\r\n\t{\r\n\t\t\tGame_LowViolence\tcsgo_lv // Perfect World content override\r\n\r\n\t\t\tGame\tcsgo\r\n\t}\r\n";
        let out = patch_gameinfo(src).unwrap().unwrap();
        assert!(out.contains("override\r\n\t\t\tGame\tcsgo/addons/metamod\r\n"));
        assert_eq!(patch_gameinfo(&out).unwrap(), None);
        assert_eq!(out.replace("\t\t\tGame\tcsgo/addons/metamod\r\n", ""), src);
        assert!(patch_gameinfo("nothing here").is_err());
    }

    #[test]
    fn release_picking() {
        let j = r#"[
          {"tag_name":"v3-beta","prerelease":true,"assets":[{"name":"MatchZy-3.zip","browser_download_url":"u3"}]},
          {"tag_name":"v2","assets":[{"name":"MatchZy-2-with-cssharp-windows.zip","browser_download_url":"x"}]},
          {"tag_name":"v1","assets":[{"name":"MatchZy-1.zip","browser_download_url":"u1","digest":"sha256:AB"}]}]"#;
        let l: Vec<GhRelease> = serde_json::from_str(j).unwrap();
        let a = pick_github(&l, MODS[2].wants).unwrap();
        assert_eq!((a.version.as_str(), a.url.as_str(), a.sha256.as_deref()), ("v1", "u1", Some("ab")));
        let html = "<a href='https://x/mmsource-2.0.0-git1491-linux.tar.gz'>\n<a href='https://x/mmsource-2.0.0-git1491-windows.zip'>";
        assert_eq!(pick_metamod(html, MODS[0].wants).unwrap().version, "2.0.0-git1491");
    }

    #[test]
    fn refuses_real_game() {
        let d = tmp("dir");
        assert!(check_install_dir(&d).is_ok());
        assert!(check_install_dir(&d.join("SteamApps").join("common")).is_err());
        fs::create_dir_all(d.join("game").join("csgo")).unwrap();
        assert!(check_install_dir(&d).is_err());
    }

    #[test]
    fn unzip_keeps_user_files_and_blocks_escape() {
        let d = tmp("zip");
        let out = d.join("out");
        put(out.join("cfg/MatchZy/savednades.json"), "mine");
        make_zip(&d.join("a.zip"), &[("cfg/MatchZy/savednades.json", "theirs"), ("cfg/MatchZy/prac.cfg", "new")]);
        unzip(&d.join("a.zip"), &out).unwrap();
        assert_eq!(fs::read_to_string(out.join("cfg/MatchZy/savednades.json")).unwrap(), "mine");
        assert_eq!(fs::read_to_string(out.join("cfg/MatchZy/prac.cfg")).unwrap(), "new");
        make_zip(&d.join("b.zip"), &[("../evil.txt", "x")]);
        assert!(unzip(&d.join("b.zip"), &out).is_err());
        assert!(!d.join("evil.txt").exists());
    }

    #[test]
    fn only_one_plugin_live_per_mode() {
        let l = Layout::new(tmp("mode"));
        put(l.csgo().join("gameinfo.gi"), "Game_LowViolence csgo_lv\nGame csgo\n");
        for p in SWITCHED {
            put(l.plugins().join(p).join(format!("{p}.dll")), "");
        }
        let live = || SWITCHED.map(|p| l.plugins().join(p).exists());
        let mut o = Options::default();
        prepare(&l, &o).unwrap();
        assert_eq!(live(), [true, false, false]);
        o.mode = Mode::Crossfire;
        prepare(&l, &o).unwrap();
        assert_eq!(live(), [false, false, true]);
        assert!(fs::read_to_string(l.plugins().join("EZGGCrossfire/settings.json")).unwrap().contains("\"Kills\":8"));
        o.mode = Mode::Nades;
        prepare(&l, &o).unwrap();
        assert_eq!(live(), [false, true, false]);
        o.mode = Mode::Dm;
        prepare(&l, &o).unwrap();
        assert_eq!(live(), [false, false, false]);
        let cfg = fs::read_to_string(l.csgo().join("cfg/gamemode_deathmatch_server.cfg")).unwrap();
        assert!(cfg.contains("bot_quota 10\n"));
        enable_all(&l).unwrap();
        assert_eq!(live(), [true, true, true]);
        assert_eq!(fs::read_to_string(l.bridge().join("welcome.txt")).unwrap(), "");
        o.map = "de_x; quit".into();
        assert!(prepare(&l, &o).is_err());
    }

    #[test]
    fn commands_and_welcome() {
        let l = Layout::new(tmp("send"));
        fs::create_dir_all(l.bridge().join("inbox")).unwrap();
        send(&l, "css_loadnade Window-from-mid").unwrap();
        for bad in ["quit", "css_freefrag; quit", "css_loadnade \"x", "css_ff\nquit", ""] {
            assert!(send(&l, bad).is_err(), "{bad}");
        }
        assert_eq!(names(l.bridge().join("inbox")).len(), 1);
        let mut o = Options { route: "a_ramp".into(), ..Default::default() };
        assert_eq!(welcome(&o), "css_freefrag prac a_ramp\n");
        o.route = "x; quit".into();
        assert_eq!(welcome(&o), "css_freefrag\n");
    }

    #[test]
    fn map_and_route_names() {
        let l = Layout::new(tmp("maps"));
        let m = l.plugins().join("disabled/OpenPrefirePrac");
        for f in ["de_mirage.vpk", "de_mirage_vanity.vpk", "cs_office.vpk", "de_cache.vpk"] {
            put(l.csgo().join("maps").join(f), "");
        }
        put(m.join("maps/de_mirage/a_ramp.txt"), "");
        put(m.join("lang/en.json"), r#"{"map.de_mirage.a_ramp":"Attach A site"}"#);
        let got = maps(&l);
        assert_eq!(got.iter().map(|m| m.id.as_str()).collect::<Vec<_>>(), ["de_cache", "de_mirage"]);
        assert_eq!(got[1].routes, [Route { id: "a_ramp".into(), name: "Attack A site".into() }]);
    }

    #[test]
    fn manifest_state() {
        assert!(manifest_complete("\t\"StateFlags\"\t\t\"4\"\n"));
        assert!(!manifest_complete("\t\"StateFlags\"\t\t\"1026\"\n"));
        assert_eq!(steam_download("\"BytesToDownload\"\t\"200\"\n\"BytesDownloaded\"\t\"50\""), Some((50, 200)));
        assert_eq!(steam_download("\"BytesToDownload\"\t\"0\"\n\"BytesDownloaded\"\t\"0\""), None);
    }

    /// Real downloads. CI runs this on Windows: `cargo test -- --ignored`
    #[test]
    #[ignore]
    fn live_mod_downloads() {
        let l = Layout::new(tmp("live"));
        for m in MODS.iter().filter(|m| !matches!(m.source, Source::Bundled)) {
            let a = latest(m).unwrap();
            println!("{} {} {}", m.key, a.version, a.name);
            let z = l.downloads().join(&a.name);
            download(&a.url, &z, a.sha256.as_deref(), |_| true).unwrap();
            unzip(&z, &l.csgo().join(m.into)).unwrap();
        }
        assert!(l.csgo().join("addons/metamod/bin").is_dir());
        fs::create_dir_all(&l.root).unwrap();
        install_bundle(&l, true).unwrap();
        assert!(l.bridge().join("EZGGBridge.dll").is_file());
        assert!(l.css().join("bin/win64/counterstrikesharp.dll").is_file());
        for p in SWITCHED {
            assert!(l.plugins().join(p).join(format!("{p}.dll")).is_file(), "missing {p}");
        }
        assert!(l.plugins().join("OpenPrefirePrac/maps/de_mirage").is_dir());
    }
}
