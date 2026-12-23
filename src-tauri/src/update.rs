//! Updates EZGG Prac itself from the repo's Releases page. The CS2 server and
//! your lineups live in another folder and are never touched by this.

use crate::mods::{agent, download, err, Res};
use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Path, PathBuf};

const LATEST: &str = "https://api.github.com/repos/TheMishez/EZGGPrac/releases/latest";
const EXE: &str = "EZGG-Prac.exe";

#[derive(Deserialize)]
struct Release {
    tag_name: String,
    #[serde(default)]
    body: Option<String>,
    assets: Vec<Asset>,
}

#[derive(Deserialize)]
struct Asset {
    name: String,
    browser_download_url: String,
    #[serde(default)]
    digest: Option<String>,
}

#[derive(Serialize, Clone, Debug, PartialEq)]
pub struct Update {
    pub version: String,
    pub notes: String,
    #[serde(skip)]
    url: String,
    #[serde(skip)]
    sha256: String,
}

fn number(v: &str) -> Option<(u32, u32, u32)> {
    let mut p = v.trim_start_matches('v').split('.').map(|x| x.parse().ok());
    let n = (p.next()??, p.next()??, p.next()??);
    p.next().is_none().then_some(n)
}

/// Only a newer version with a published checksum counts.
fn pick(body: &str, current: &str) -> Option<Update> {
    let r: Release = serde_json::from_str(body).ok()?;
    if number(&r.tag_name)? <= number(current)? {
        return None;
    }
    let a = r.assets.into_iter().find(|a| a.name == EXE)?;
    Some(Update {
        version: r.tag_name.trim_start_matches('v').into(),
        notes: r.body.unwrap_or_default(),
        url: a.browser_download_url,
        sha256: a.digest?.strip_prefix("sha256:")?.to_lowercase(),
    })
}

pub fn check() -> Res<Option<Update>> {
    let what = "Could not check for a new version";
    match agent().get(LATEST).call() {
        Ok(mut r) => Ok(pick(&r.body_mut().read_to_string().map_err(err(what))?, env!("CARGO_PKG_VERSION"))),
        // No release published yet
        Err(ureq::Error::StatusCode(404)) => Ok(None),
        Err(e) => Err(format!("{what}: {e}")),
    }
}

fn beside(exe: &Path, ext: &str) -> PathBuf {
    exe.with_extension(ext)
}

/// Swaps the running exe for the new one. Windows won't overwrite a running
/// program but does let it be renamed.
fn swap(exe: &Path, new: &Path) -> std::io::Result<()> {
    let old = beside(exe, "old");
    let _ = fs::remove_file(&old);
    fs::rename(exe, &old)?;
    fs::rename(new, exe).inspect_err(|_| {
        let _ = fs::rename(&old, exe);
    })
}

/// Downloads, checks and puts the new version in place. Returns the exe to start.
pub fn install(u: &Update, progress: impl FnMut(f64) -> bool) -> Res<PathBuf> {
    let exe = std::env::current_exe().map_err(err("Could not find this app's file"))?;
    let new = beside(&exe, "new");
    download(&u.url, &new, Some(&u.sha256), progress).inspect_err(|_| {
        let _ = fs::remove_file(&new);
    })?;
    swap(&exe, &new).map_err(err("Could not replace the app. Move it to a normal folder like Downloads and try again"))?;
    Ok(exe)
}

/// The previous version can only be deleted once it has closed.
pub fn clean_up() {
    std::thread::spawn(|| {
        let Ok(exe) = std::env::current_exe() else { return };
        let old = beside(&exe, "old");
        for _ in 0..20 {
            if !old.exists() || fs::remove_file(&old).is_ok() {
                return;
            }
            std::thread::sleep(std::time::Duration::from_millis(500));
        }
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    fn release(tag: &str, digest: &str) -> String {
        format!(
            r#"{{"tag_name":"{tag}","body":"n","assets":[{{"name":"EZGG-Prac.exe","browser_download_url":"https://x/e","digest":{digest}}}]}}"#
        )
    }

    #[test]
    fn only_offers_newer_checked_versions() {
        let sum = r#""sha256:AB""#;
        assert_eq!(pick(&release("v0.10.0", sum), "0.9.1").unwrap().version, "0.10.0");
        assert_eq!(pick(&release("v0.10.0", sum), "0.9.1").unwrap().sha256, "ab");
        assert!(pick(&release("v0.3.0", sum), "0.3.0").is_none());
        assert!(pick(&release("v0.2.9", sum), "0.3.0").is_none());
        assert!(pick(&release("v0.4.0", "null"), "0.3.0").is_none());
        assert!(pick(&release("nightly", sum), "0.3.0").is_none());
    }

    /// Real Releases page; nothing published yet is fine too.
    #[test]
    #[ignore]
    fn live_check() {
        if let Ok(mut r) = agent().get(LATEST).call() {
            let u = pick(&r.body_mut().read_to_string().unwrap(), "0.0.1").expect("the published release can't be installed");
            println!("newest release: {}", u.version);
        }
        check().unwrap();
    }

    #[test]
    fn swap_replaces_and_rolls_back() {
        let d = std::env::temp_dir().join(format!("ezggprac-swap-{}", std::process::id()));
        fs::create_dir_all(&d).unwrap();
        let (exe, new) = (d.join("app.exe"), d.join("app.new"));
        fs::write(&exe, "1").unwrap();
        fs::write(&new, "2").unwrap();
        swap(&exe, &new).unwrap();
        assert_eq!(fs::read_to_string(&exe).unwrap(), "2");
        assert_eq!(fs::read_to_string(d.join("app.old")).unwrap(), "1");
        assert!(swap(&exe, &new).is_err(), "nothing to install");
        assert_eq!(fs::read_to_string(&exe).unwrap(), "2");
    }
}
