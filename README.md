# EZGG Prac

Local CS2 practice for Windows. It runs a CS2 server on your own PC with prefire routes, nade practice and bot deathmatch, and you join it from your normal game. Built with Rust and Tauri.

## Use it

1. Run `build.cmd` (needs [Rust](https://rustup.rs)), or download `EZGG-Prac` from the latest run under Actions.
2. Pick a folder with about 70 GB free and press **Install**.
3. Pick a mode and map, press **Start server**, then **Join in CS2**. If Steam doesn't connect you, open the CS2 console and paste. The connect command is already copied.

If Windows Firewall asks about the server, you can press Cancel. Joining from the same PC still works.

## How it stays off your game

The mods go into a second CS2 install that only runs the server. The app refuses to install into a Steam library folder. The server runs in LAN mode with VAC off (`-insecure`), and that applies only to the practice server.

## After a CS2 update

Press **Update**. Big CS2 updates can break the mods until their authors release a fix, usually in the form of a new CounterStrikeSharp version. Saved nades are kept.

## Mods it downloads

Nothing here is bundled in this repo. The app downloads each one from its own release page.

| Mod | License |
|---|---|
| [Metamod:Source](https://www.metamodsource.net) | zlib/libpng |
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) | GPL-3.0 with a plugin exception |
| [MatchZy](https://github.com/shobhit-pathak/MatchZy) | MIT |
| [OpenPrefirePrac](https://github.com/lengran/OpenPrefirePrac) | MIT |

Not affiliated with Valve or Refrag.
