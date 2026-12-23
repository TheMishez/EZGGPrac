//! Saved grenade lineups. MatchZy keeps them in one JSON file and re-reads it on
//! every command, so the launcher can list, add and delete them while you play.

use crate::mods::{err, Layout, Res};
use serde::Serialize;
use serde_json::{json, Map, Value};
use std::fs;
use std::path::PathBuf;

/// With `matchzy_save_nades_as_global_enabled` everything lives under this owner.
const OWNER: &str = "default";
/// `getpos` reports eye height, lineups are stored at foot height.
const EYE: f64 = 64.0;

#[derive(Serialize, Debug, PartialEq)]
pub struct Lineup {
    pub name: String,
    pub map: String,
    pub kind: String,
    pub note: String,
    /// `.importnade` format, for sharing.
    pub code: String,
}

fn file(l: &Layout) -> PathBuf {
    l.csgo().join("cfg").join("MatchZy").join("savednades.json")
}

fn read(l: &Layout) -> Res<Map<String, Value>> {
    let p = file(l);
    if !p.exists() {
        return Ok(Map::new());
    }
    let s = fs::read_to_string(&p).map_err(err("Could not read your lineups"))?;
    if s.trim().is_empty() {
        return Ok(Map::new());
    }
    serde_json::from_str(&s).map_err(err("Your lineups file is damaged"))
}

fn write(l: &Layout, all: &Map<String, Value>) -> Res<()> {
    let p = file(l);
    let save = || -> std::io::Result<()> {
        if let Some(d) = p.parent() {
            fs::create_dir_all(d)?;
        }
        let tmp = p.with_extension("tmp");
        fs::write(&tmp, serde_json::to_string_pretty(all)?)?;
        fs::rename(&tmp, &p)
    };
    save().map_err(err("Could not save your lineups"))
}

fn text(v: &Value, k: &str) -> String {
    v.get(k).and_then(Value::as_str).unwrap_or_default().to_string()
}

pub fn list(l: &Layout) -> Res<Vec<Lineup>> {
    let mut out: Vec<Lineup> = read(l)?
        .values()
        .filter_map(Value::as_object)
        .flatten()
        .map(|(name, v)| Lineup {
            name: name.clone(),
            map: text(v, "Map"),
            kind: text(v, "Type"),
            note: text(v, "Desc"),
            code: format!("{name} {} {}", text(v, "LineupPos"), text(v, "LineupAng")),
        })
        .collect();
    out.sort_by_key(|n| n.name.to_lowercase());
    Ok(out)
}

pub fn delete(l: &Layout, name: &str) -> Res<()> {
    let mut all = read(l)?;
    for nades in all.values_mut().filter_map(Value::as_object_mut) {
        nades.shift_remove(name);
    }
    write(l, &all)
}

/// Lineups saved from chat before the shared list was on sit under a SteamID.
/// Move them over so there is one list.
pub fn merge_owners(l: &Layout) -> Res<()> {
    let mut all = read(l)?;
    if all.keys().all(|k| k == OWNER) {
        return Ok(());
    }
    let mut shared = Map::new();
    if let Some(Value::Object(m)) = all.shift_remove(OWNER) {
        shared = m;
    }
    for (_, nades) in all {
        let Value::Object(nades) = nades else { continue };
        for (name, v) in nades {
            let mut key = name.clone();
            let mut n = 2;
            while shared.get(&key).is_some_and(|old| *old != v) {
                key = format!("{name}-{n}");
                n += 1;
            }
            shared.insert(key, v);
        }
    }
    let mut out = Map::new();
    out.insert(OWNER.into(), Value::Object(shared));
    write(l, &out)
}

/// "Window from top mid" -> "Window-from-top-mid"
pub fn clean_name(s: &str) -> Res<String> {
    let n = s
        .split_whitespace()
        .collect::<Vec<_>>()
        .join("-")
        .chars()
        .filter(|c| c.is_alphanumeric() || "-_.+()".contains(*c))
        .take(48)
        .collect::<String>();
    if n.is_empty() {
        Err("Give the lineup a name first.".into())
    } else {
        Ok(n)
    }
}

/// MatchZy keys lineups by name alone, so reusing a name on another map would
/// overwrite the first one. Add the map to the name when that would happen.
pub fn free_name(l: &Layout, name: &str, map: &str) -> Res<String> {
    let name = clean_name(name)?;
    let have = list(l)?;
    let taken = |n: &str| have.iter().find(|x| x.name == n);
    match taken(&name) {
        None => Ok(name),
        Some(x) if x.map == map => Err(format!("You already have \"{name}\" on this map.")),
        Some(_) => {
            let n = format!("{name}-{}", map.trim_start_matches("de_"));
            if taken(&n).is_some() {
                Err(format!("You already have \"{n}\"."))
            } else {
                Ok(n)
            }
        }
    }
}

type Spot = (Option<String>, [f64; 6]);

/// Accepts what people actually have on their clipboard:
/// `setpos x y z;setang p y r`, the `_exact` version, or a `name x y z p y r` code.
pub fn parse(s: &str) -> Option<Spot> {
    let num = |t: &str| t.trim_end_matches(',').parse::<f64>().ok().filter(|n| n.is_finite());
    let six = |v: &[&str]| -> Option<[f64; 6]> { v.iter().map(|t| num(t)).collect::<Option<Vec<_>>>()?.try_into().ok() };
    let cleaned = s.replace(';', " ");
    let w: Vec<&str> = cleaned.split_whitespace().collect();
    if let Some(i) = w.iter().position(|t| t.starts_with("setpos")) {
        let ang = w.iter().position(|t| t.starts_with("setang"))?;
        if ang != i + 4 {
            return None;
        }
        let mut nums: Vec<&str> = w[i + 1..ang].to_vec();
        nums.extend(w.get(ang + 1..ang + 3)?);
        nums.push(w.get(ang + 3).copied().filter(|t| num(t).is_some()).unwrap_or("0"));
        let mut p = six(&nums)?;
        if w[i] == "setpos" {
            p[2] -= EYE;
        }
        return Some((None, p));
    }
    match w.len() {
        7 => Some((Some(w[0].to_string()), six(&w[1..])?)),
        6 => Some((None, six(&w)?)),
        _ => None,
    }
}

pub fn import(l: &Layout, spot: &str, name: &str, kind: &str, map: &str) -> Res<String> {
    let (own, p) = parse(spot).ok_or("That isn't a position. Type getpos in the CS2 console and paste the whole line.")?;
    let given = if name.trim().is_empty() { own.unwrap_or_default() } else { name.to_string() };
    let key = free_name(l, &given, map)?;
    let mut all = read(l)?;
    let shared = all.entry(OWNER).or_insert_with(|| json!({}));
    let shared = shared.as_object_mut().ok_or("Your lineups file is damaged")?;
    shared.insert(
        key.clone(),
        json!({
            "LineupPos": format!("{} {} {}", p[0], p[1], p[2]),
            "LineupAng": format!("{} {} {}", p[3], p[4], p[5]),
            "Desc": "", "Map": map, "Type": kind
        }),
    );
    write(l, &all)?;
    Ok(key)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn layout(n: &str) -> Layout {
        let d = std::env::temp_dir().join(format!("ezggprac-nades-{n}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&d);
        Layout::new(d)
    }

    #[test]
    fn reads_clipboard_formats() {
        assert_eq!(parse("setpos 1.5 -2 164.03;setang -10 90 0.000000").unwrap().1, [1.5, -2.0, 100.03, -10.0, 90.0, 0.0]);
        assert_eq!(parse("setpos_exact 1 2 3;setang_exact 4 5 0").unwrap().1, [1.0, 2.0, 3.0, 4.0, 5.0, 0.0]);
        assert_eq!(parse("win 1, 2, 3, 4, 5, 0").unwrap(), (Some("win".into()), [1.0, 2.0, 3.0, 4.0, 5.0, 0.0]));
        assert_eq!(parse("setpos 1 2 3"), None);
        assert_eq!(parse("hello there"), None);
        assert_eq!(parse("a 1 2 3 4 5 NaN"), None);
    }

    #[test]
    fn import_list_delete() {
        let l = layout("crud");
        assert!(list(&l).unwrap().is_empty());
        assert_eq!(import(&l, "setpos 1 2 67;setang 4 5 0", "Window from mid", "Smoke", "de_mirage").unwrap(), "Window-from-mid");
        assert!(import(&l, "1 2 3 4 5 6", "Window from mid", "Smoke", "de_mirage").is_err());
        assert_eq!(import(&l, "1 2 3 4 5 6", "Window from mid", "Flash", "de_dust2").unwrap(), "Window-from-mid-dust2");
        let all = list(&l).unwrap();
        assert_eq!(all.len(), 2);
        assert_eq!(all[0].code, "Window-from-mid 1 2 3 4 5 0");
        delete(&l, "Window-from-mid").unwrap();
        assert_eq!(list(&l).unwrap()[0].map, "de_dust2");
    }

    #[test]
    fn merges_old_owners_without_losing_any() {
        let l = layout("merge");
        let nade = |x: &str| json!({"LineupPos": x, "LineupAng": "0 0 0", "Desc": "", "Map": "de_nuke", "Type": "Smoke"});
        let mut m = Map::new();
        m.insert("7656".into(), json!({"a": nade("1 1 1"), "b": nade("2 2 2")}));
        m.insert("default".into(), json!({"a": nade("9 9 9")}));
        write(&l, &m).unwrap();
        merge_owners(&l).unwrap();
        let names: Vec<String> = list(&l).unwrap().into_iter().map(|n| n.name).collect();
        assert_eq!(names, ["a", "a-2", "b"]);
        assert_eq!(read(&l).unwrap().len(), 1);
    }
}
