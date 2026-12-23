use std::{env, fs, path::Path};

fn main() {
    // Packed by mods/build (see build.cmd and the GitHub workflow).
    let from = Path::new("../mods/dist/mods.zip");
    println!("cargo:rerun-if-changed=../mods/dist");
    println!("cargo:rerun-if-changed=../mods/dist/mods.zip");
    let to = Path::new(&env::var("OUT_DIR").unwrap()).join("mods.zip");
    if from.is_file() {
        fs::copy(from, to).unwrap();
    } else {
        println!("cargo:warning=mods/dist/mods.zip is missing, so this build can't install the practice mods");
        fs::write(to, b"").unwrap();
    }
    tauri_build::build()
}
