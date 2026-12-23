#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod lineups;
mod mods;
mod update;

use mods::*;
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::fs;
use std::io::{Read, Seek, SeekFrom};
use std::net::UdpSocket;
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering::SeqCst};
use std::sync::{Mutex, MutexGuard};
use std::time::{Duration, Instant};
use tauri::{AppHandle, Emitter, Manager, State};

#[derive(Clone, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
struct Settings {
    install_dir: PathBuf,
    options: Options,
}

impl Default for Settings {
    fn default() -> Self {
        let home = std::env::var_os("USERPROFILE").or_else(|| std::env::var_os("HOME")).unwrap_or_default();
        Self { install_dir: PathBuf::from(home).join("EZGGPrac"), options: Options::default() }
    }
}

struct Server {
    child: Child,
    port: u16,
    started: Instant,
    ready: bool,
    plugin: Option<&'static str>,
    /// Log sizes at start, so old sessions aren't mistaken for this one.
    log_start: HashMap<PathBuf, u64>,
    idle: Idle,
}

/// Stops a server that was played on and then left. Waiting for the first join
/// never counts, and "Keep running" holds until someone joins again.
#[derive(Default)]
struct Idle {
    joined: bool,
    empty_since: Option<Instant>,
    keep: bool,
}

const IDLE: Duration = Duration::from_secs(5 * 60);

impl Idle {
    /// Time left before the server should stop, or None if it isn't counting down.
    fn left(&mut self, someone: bool, now: Instant, limit: Duration) -> Option<Duration> {
        if someone {
            *self = Idle { joined: true, ..Default::default() };
        }
        if someone || !self.joined || self.keep {
            return None;
        }
        let since = *self.empty_since.get_or_insert(now);
        Some(limit.saturating_sub(now.duration_since(since)))
    }
}

fn idle_limit() -> Duration {
    // Lets a test build use a shorter wait
    #[cfg(debug_assertions)]
    if let Some(s) = std::env::var("EZGG_IDLE_SECS").ok().and_then(|s| s.parse().ok()) {
        return Duration::from_secs(s);
    }
    IDLE
}

#[derive(Default)]
struct App {
    settings: Mutex<Settings>,
    server: Mutex<Option<Server>>,
    steamcmd: Mutex<Option<Child>>,
    installing: AtomicBool,
    cancel: AtomicBool,
    update: Mutex<Option<update::Update>>,
    /// The last stop was the automatic one
    idled: AtomicBool,
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(|e| e.into_inner())
}

impl App {
    fn layout(&self) -> Layout {
        Layout::new(lock(&self.settings).install_dir.clone())
    }
    fn busy(&self) -> Res<()> {
        if self.installing.load(SeqCst) {
            return Err("Wait for the install to finish first.".into());
        }
        if lock(&self.server).is_some() {
            return Err("Stop the server first.".into());
        }
        Ok(())
    }
    fn stop_all(&self) {
        self.cancel.store(true, SeqCst);
        if let Some(mut s) = lock(&self.server).take() {
            let _ = s.child.kill();
            let _ = s.child.wait();
        }
        if let Some(c) = lock(&self.steamcmd).as_mut() {
            let _ = c.kill();
        }
    }
}

fn settings_path(app: &AppHandle) -> Res<PathBuf> {
    Ok(app.path().app_config_dir().map_err(err("No settings folder"))?.join("settings.json"))
}

fn save(app: &AppHandle, s: &Settings) -> Res<()> {
    let p = settings_path(app)?;
    if let Some(d) = p.parent() {
        fs::create_dir_all(d).map_err(err("Could not save settings"))?;
    }
    fs::write(p, serde_json::to_string_pretty(s).unwrap_or_default()).map_err(err("Could not save settings"))
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Info {
    settings: Settings,
    installed: bool,
    installing: bool,
    versions: std::collections::BTreeMap<String, String>,
    maps: Vec<MapInfo>,
}

#[tauri::command(async)]
fn info(st: State<App>) -> Info {
    let l = st.layout();
    // A newer exe brings newer mods and routes; put them in place before listing maps.
    if st.busy().is_ok() && l.game_installed() && l.mods_installed() {
        let _ = install_bundle(&l, false);
    }
    Info {
        settings: lock(&st.settings).clone(),
        installed: l.game_installed() && l.mods_installed(),
        installing: st.installing.load(SeqCst),
        versions: l.versions(),
        maps: maps(&l),
    }
}

#[tauri::command(async)]
fn pick_folder(app: AppHandle, st: State<App>) -> Res<()> {
    use tauri_plugin_dialog::DialogExt;
    st.busy()?;
    let Some(p) = app.dialog().file().blocking_pick_folder() else { return Ok(()) };
    let mut p = p.into_path().map_err(err("Can't use that folder"))?;
    // Keep everything inside one folder of our own.
    if !p.file_name().is_some_and(|n| n.eq_ignore_ascii_case("EZGGPrac")) {
        p.push("EZGGPrac");
    }
    check_install_dir(&p)?;
    let mut s = lock(&st.settings);
    s.install_dir = p;
    save(&app, &s)
}

#[derive(Clone, Serialize)]
struct Progress {
    step: String,
    pct: Option<f64>,
}

/// "Update state (0x61) downloading, progress: 12.34 (1 / 2)" -> (downloading, 12.34)
fn steam_progress(line: &str) -> Option<(String, f64)> {
    let (_, rest) = line.split_once("Update state (")?;
    let (_, rest) = rest.split_once(") ")?;
    let (what, rest) = rest.split_once(", progress: ")?;
    Some((what.to_string(), rest.split_whitespace().next()?.parse().ok()?))
}

type Say<'a> = dyn Fn(&str, Option<f64>) + Sync + 'a;

fn run_steamcmd(st: &App, l: &Layout, repair: bool, say: &Say) -> Res<()> {
    let mut c = Command::new(l.steamcmd());
    c.current_dir(l.steamcmd_dir()).arg("+force_install_dir").arg(l.server());
    c.args(["+login", "anonymous", "+app_update", "730"]);
    if repair {
        c.arg("validate");
    }
    c.arg("+quit").stdin(Stdio::null()).stdout(Stdio::piped()).stderr(Stdio::null());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        c.creation_flags(0x0800_0000); // no console window
    }
    let mut child = c.spawn().map_err(err("Could not start SteamCMD"))?;
    let mut out = child.stdout.take().ok_or("SteamCMD gave no output")?;
    *lock(&st.steamcmd) = Some(child);
    let (mut buf, mut line) = ([0u8; 4096], Vec::new());
    // SteamCMD holds its own progress lines back when it isn't in a console, so
    // report from what has landed on disk as well.
    let running = AtomicBool::new(true);
    std::thread::scope(|scope| {
        scope.spawn(|| {
            while running.load(SeqCst) {
                for _ in 0..12 {
                    std::thread::sleep(Duration::from_millis(250));
                    if !running.load(SeqCst) {
                        return;
                    }
                }
                let acf = fs::read_to_string(l.manifest()).unwrap_or_default();
                if manifest_complete(&acf) {
                    say("CS2 server: checking files", None);
                } else if let Some((done, total)) = steam_download(&acf).filter(|(d, _)| *d > 0) {
                    let gb = |b: u64| b as f64 / 1e9;
                    say(
                        &format!("CS2 server: {:.1} of {:.1} GB downloaded", gb(done), gb(total)),
                        Some(done as f64 / total as f64 * 100.0),
                    );
                } else {
                    let size = folder_size(&l.server());
                    if size > 50_000_000 {
                        say(&format!("CS2 server: {:.1} GB on disk so far", size as f64 / 1e9), None);
                    }
                }
            }
        });
        while let Ok(n) = out.read(&mut buf) {
            if n == 0 || st.cancel.load(SeqCst) {
                break;
            }
            for &b in &buf[..n] {
                if b == b'\n' || b == b'\r' {
                    if let Some((what, pct)) = steam_progress(&String::from_utf8_lossy(&line)) {
                        say(&format!("CS2 server: {what}"), Some(pct));
                    }
                    line.clear();
                } else {
                    line.push(b);
                }
            }
        }
        running.store(false, SeqCst);
    });
    if let Some(mut c) = lock(&st.steamcmd).take() {
        if st.cancel.load(SeqCst) {
            let _ = c.kill();
        }
        let _ = c.wait();
    }
    Ok(())
}

fn install_all(st: &App, l: &Layout, repair: bool, say: &Say) -> Res<()> {
    let stopped =
        || if st.cancel.load(SeqCst) { Err("Cancelled. Start again any time to pick up where it left off.".to_string()) } else { Ok(()) };
    check_install_dir(&l.root)?;
    fs::create_dir_all(l.server()).map_err(err("Could not create the install folder"))?;

    if !l.manifest().exists() {
        let free = fs4::available_space(&l.root).map_err(err("Could not check free space"))? >> 30;
        if free < 70 {
            return Err(format!("The CS2 server needs about 70 GB free and this drive has {free} GB. Pick a folder on another drive."));
        }
    }
    if !l.steamcmd().is_file() {
        say("Getting SteamCMD", None);
        let z = l.downloads().join("steamcmd.zip");
        download("https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip", &z, None, |_| !st.cancel.load(SeqCst))?;
        unzip(&z, &l.steamcmd_dir())?;
    }
    say("CS2 server: starting SteamCMD", None);
    // SteamCMD often exits early the first time because it updates itself.
    for _ in 0..3 {
        run_steamcmd(st, l, repair, say)?;
        stopped()?;
        if l.game_installed() {
            break;
        }
        say("CS2 server: retrying", None);
    }
    if !l.game_installed() {
        return Err("SteamCMD didn't finish the CS2 download. Check your connection and disk space, then try again.".into());
    }

    enable_all(l)?;
    let mut have = l.versions();
    for m in MODS {
        stopped()?;
        if let Source::Bundled = m.source {
            say("Adding the practice mods", None);
            install_bundle(l, repair)?;
            have = l.versions();
            continue;
        }
        say(&format!("Checking {}", m.key), None);
        let a = latest(m)?;
        if !repair && have.get(m.key) == Some(&a.version) {
            continue;
        }
        let z = l.downloads().join(&a.name);
        let step = format!("Downloading {} {}", m.key, a.version);
        let mut shown = -1.0;
        download(&a.url, &z, a.sha256.as_deref(), |p| {
            if p - shown >= 1.0 {
                shown = p;
                say(&step, Some(p));
            }
            !st.cancel.load(SeqCst)
        })?;
        say(&format!("Unpacking {}", m.key), None);
        unzip(&z, &l.csgo().join(m.into))?;
        let _ = fs::remove_file(&z);
        have.insert(m.key.into(), a.version);
        write_versions(l, &have)?;
    }
    ensure_gameinfo(l)
}

#[tauri::command(async)]
fn install(app: AppHandle, st: State<App>, repair: bool) -> Res<()> {
    st.busy()?;
    if st.installing.swap(true, SeqCst) {
        return Err("Already installing.".into());
    }
    st.cancel.store(false, SeqCst);
    let say = |step: &str, pct: Option<f64>| {
        let _ = app.emit("install", Progress { step: step.into(), pct });
    };
    let r = install_all(&st, &st.layout(), repair, &say);
    st.installing.store(false, SeqCst);
    r
}

#[tauri::command(async)]
fn cancel_install(st: State<App>) {
    st.cancel.store(true, SeqCst);
    if let Some(c) = lock(&st.steamcmd).as_mut() {
        let _ = c.kill();
    }
}

fn free_port() -> Res<u16> {
    (27015..27025)
        // Loopback only, so this check never triggers a firewall prompt.
        .find(|p| UdpSocket::bind(("127.0.0.1", *p)).is_ok() && !answers(*p))
        .ok_or_else(|| "Ports 27015 to 27024 are all in use.".into())
}

fn css_logs(l: &Layout) -> Vec<(PathBuf, u64)> {
    fs::read_dir(l.css().join("logs"))
        .into_iter()
        .flatten()
        .flatten()
        .filter(|e| e.file_name().to_string_lossy().starts_with("log-"))
        .filter_map(|e| Some((e.path(), e.metadata().ok()?.len())))
        .collect()
}

#[tauri::command(async)]
fn start(app: AppHandle, st: State<App>, options: Options) -> Res<()> {
    st.busy()?;
    let l = st.layout();
    if !l.game_installed() {
        return Err("The server isn't fully installed. Run Update.".into());
    }
    install_bundle(&l, false)?;
    prepare(&l, &options)?;
    st.idled.store(false, SeqCst);
    {
        let mut s = lock(&st.settings);
        s.options = options.clone();
        save(&app, &s)?;
    }
    let port = free_port()?;
    let log_start = css_logs(&l).into_iter().collect();
    let exe = l.exe();
    let child = Command::new(&exe)
        .current_dir(exe.parent().unwrap_or(&l.root))
        .args(server_args(&options, port))
        .spawn()
        .map_err(err("Could not start the CS2 server"))?;
    *lock(&st.server) =
        Some(Server { child, port, started: Instant::now(), ready: false, plugin: options.plugin(), log_start, idle: Idle::default() });
    Ok(())
}

#[tauri::command(async)]
fn stop(st: State<App>) {
    if let Some(mut s) = lock(&st.server).take() {
        let _ = s.child.kill();
        let _ = s.child.wait();
    }
}

/// Source server query: any answer means the server is up.
fn answers(port: u16) -> bool {
    let go = || -> std::io::Result<bool> {
        let s = UdpSocket::bind("127.0.0.1:0")?;
        s.set_read_timeout(Some(Duration::from_millis(250)))?;
        s.send_to(b"\xff\xff\xff\xffTSource Engine Query\0", ("127.0.0.1", port))?;
        let mut b = [0u8; 1400];
        Ok(s.recv(&mut b)? >= 5 && b.starts_with(&[0xff; 4]))
    };
    go().unwrap_or(false)
}

fn plugin_loaded(l: &Layout, s: &Server) -> bool {
    // The name each mod reports in the log
    let want = match s.plugin {
        Some("OpenPrefirePrac") => "EZGG Prefire",
        Some("EZGGCrossfire") => "EZGG Crossfire",
        Some(p) => p,
        None => return true,
    };
    css_logs(l).into_iter().any(|(p, _)| {
        let from = s.log_start.get(&p).copied().unwrap_or(0);
        let read = || -> std::io::Result<String> {
            let mut f = fs::File::open(&p)?;
            f.seek(SeekFrom::Start(from))?;
            let mut b = Vec::new();
            f.take(4 << 20).read_to_end(&mut b)?;
            Ok(String::from_utf8_lossy(&b).into_owned())
        };
        read().is_ok_and(|t| t.lines().any(|x| x.contains("Finished loading plugin") && x.contains(want)))
    })
}

#[derive(Serialize, Default)]
#[serde(rename_all = "camelCase")]
struct Status {
    /// stopped | starting | ready | crashed
    state: &'static str,
    connect: String,
    mods_missing: bool,
    live: Option<Live>,
    /// Seconds until the empty server stops by itself
    stops_in: Option<u64>,
    /// It already did
    idled: bool,
}

#[tauri::command(async)]
fn status(st: State<App>) -> Status {
    let l = st.layout();
    let mut guard = lock(&st.server);
    let Some(s) = guard.as_mut() else { return Status { state: "stopped", idled: st.idled.load(SeqCst), ..Default::default() } };
    if let Ok(Some(_)) = s.child.try_wait() {
        // Someone closed the server window, or it fell over while loading.
        let state = if s.ready { "stopped" } else { "crashed" };
        *guard = None;
        return Status { state, ..Default::default() };
    }
    let up = s.started.elapsed();
    if !s.ready {
        s.ready = answers(s.port) || live(&l).is_some() || up > Duration::from_secs(120);
    }
    let live = live(&l);
    Status {
        state: if s.ready { "ready" } else { "starting" },
        connect: format!("connect 127.0.0.1:{}", s.port),
        mods_missing: s.ready && up > Duration::from_secs(40) && (live.is_none() || !plugin_loaded(&l, s)),
        stops_in: s.idle.left(live.as_ref().is_some_and(|x| x.player.is_some()), Instant::now(), idle_limit()).map(|d| d.as_secs()),
        live,
        idled: false,
    }
}

/// Runs in the background, so it works while the window is minimised.
fn watch_idle(app: AppHandle) {
    std::thread::spawn(move || loop {
        std::thread::sleep(Duration::from_secs(1));
        let st = app.state::<App>();
        let l = st.layout();
        let mut guard = lock(&st.server);
        let Some(s) = guard.as_mut() else { continue };
        let Some(live) = live(&l) else { continue };
        if s.idle.left(live.player.is_some(), Instant::now(), idle_limit()) == Some(Duration::ZERO) {
            let _ = s.child.kill();
            let _ = s.child.wait();
            *guard = None;
            st.idled.store(true, SeqCst);
        }
    });
}

#[tauri::command(async)]
fn keep_running(st: State<App>) {
    if let Some(s) = lock(&st.server).as_mut() {
        s.idle.keep = true;
    }
}

#[tauri::command(async)]
fn check_update(st: State<App>) -> Res<Option<update::Update>> {
    let u = update::check()?;
    lock(&st.update).clone_from(&u);
    Ok(u)
}

/// Installs the version found by check_update, then restarts into it.
#[tauri::command(async)]
fn apply_update(app: AppHandle, st: State<App>) -> Res<()> {
    st.busy()?;
    let u = lock(&st.update).clone().ok_or("There is no new version to install.")?;
    let exe = update::install(&u, |p| {
        let _ = app.emit("update", p);
        true
    })?;
    std::process::Command::new(exe).spawn().map_err(err("The new version is in place. Open EZGG Prac again to use it"))?;
    app.exit(0);
    Ok(())
}

#[tauri::command(async)]
fn join(st: State<App>) -> Res<()> {
    let port = lock(&st.server).as_ref().map(|s| s.port).ok_or("Start the server first.")?;
    open::that(format!("steam://connect/127.0.0.1:{port}")).map_err(err("Could not open Steam"))
}

/// Runs a practice command in your game. Only works while the server is up.
#[tauri::command(async)]
fn send_command(st: State<App>, line: String) -> Res<()> {
    if lock(&st.server).is_none() {
        return Err("Start the server first.".into());
    }
    send(&st.layout(), &line)
}

#[tauri::command(async)]
fn save_options(app: AppHandle, st: State<App>, options: Options) -> Res<()> {
    let mut s = lock(&st.settings);
    s.options = options;
    save(&app, &s)
}

#[tauri::command(async)]
fn lineup_list(st: State<App>) -> Res<Vec<lineups::Lineup>> {
    lineups::list(&st.layout())
}

#[tauri::command(async)]
fn lineup_delete(st: State<App>, name: String) -> Res<()> {
    lineups::delete(&st.layout(), &name)
}

#[tauri::command(async)]
fn lineup_import(st: State<App>, spot: String, name: String, kind: String, map: String) -> Res<String> {
    lineups::import(&st.layout(), &spot, &name, &kind, &map)
}

/// Saves where you are standing in game.
#[tauri::command(async)]
fn lineup_save(st: State<App>, name: String, map: String) -> Res<()> {
    let l = st.layout();
    let name = lineups::free_name(&l, &name, &map)?;
    send_command(st, format!("css_savenade {name}"))
}

/// Fixed list, so the page can never open an arbitrary address.
#[tauri::command(async)]
fn open_site(which: String) -> Res<()> {
    let url = match which.as_str() {
        "cs2app" => "https://www.cs2.app/nade-directory",
        "yprac" => "steam://url/CommunityFilePage/3070715607",
        _ => return Err("Unknown link".into()),
    };
    open::that(url).map_err(err("Could not open it"))
}

#[tauri::command(async)]
fn open_folder(st: State<App>) -> Res<()> {
    open::that(st.layout().root).map_err(err("Could not open the folder"))
}

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .manage(App::default())
        .setup(|app| {
            let h = app.handle();
            if let Some(s) = settings_path(h).ok().and_then(|p| fs::read_to_string(p).ok()).and_then(|s| serde_json::from_str(&s).ok()) {
                *lock(&h.state::<App>().settings) = s;
            }
            update::clean_up();
            watch_idle(h.clone());
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            info,
            pick_folder,
            install,
            cancel_install,
            start,
            stop,
            status,
            join,
            open_folder,
            send_command,
            save_options,
            lineup_list,
            lineup_delete,
            lineup_import,
            lineup_save,
            open_site,
            keep_running,
            check_update,
            apply_update
        ])
        .build(tauri::generate_context!())
        .expect("could not start EZGG Prac")
        .run(|h, e| {
            if let tauri::RunEvent::Exit = e {
                h.state::<App>().stop_all();
            }
        });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_steamcmd_progress() {
        let l = " Update state (0x61) downloading, progress: 12.34 (123 / 1000)";
        assert_eq!(steam_progress(l), Some(("downloading".into(), 12.34)));
        assert_eq!(steam_progress("Loading Steam API...OK"), None);
    }

    #[test]
    fn detects_a_live_server() {
        let s = UdpSocket::bind("127.0.0.1:0").unwrap();
        let port = s.local_addr().unwrap().port();
        let t = std::thread::spawn(move || {
            let mut b = [0u8; 64];
            let (n, from) = s.recv_from(&mut b).unwrap();
            assert_eq!(&b[..n], b"\xff\xff\xff\xffTSource Engine Query\0");
            s.send_to(b"\xff\xff\xff\xffA1234", from).unwrap();
        });
        assert!(answers(port));
        t.join().unwrap();
        assert!(!answers(port));
    }

    #[test]
    fn idle_only_counts_after_someone_left() {
        let (mut i, t, five) = (Idle::default(), Instant::now(), IDLE);
        let at = |s| t + Duration::from_secs(s);
        assert_eq!(i.left(false, at(0), five), None, "nobody has joined yet");
        assert_eq!(i.left(true, at(1000), five), None);
        assert_eq!(i.left(false, at(1001), five), Some(five));
        assert_eq!(i.left(false, at(1061), five), Some(Duration::from_secs(240)));
        assert_eq!(i.left(true, at(1100), five), None, "came back");
        assert_eq!(i.left(false, at(1200), five), Some(five), "starts over");
        assert_eq!(i.left(false, at(1500), five), Some(Duration::ZERO));
        i.keep = true;
        assert_eq!(i.left(false, at(9999), five), None);
        i.left(true, at(10000), five);
        assert_eq!(i.left(false, at(10001), five), Some(five), "keep running ends when someone joins");
    }

    #[test]
    fn old_settings_still_load() {
        let s: Settings = serde_json::from_str(r#"{"options":{"mode":"dm"}}"#).unwrap();
        assert!(s.options.mode == Mode::Dm && s.options.dm_bots == 10);
    }
}
