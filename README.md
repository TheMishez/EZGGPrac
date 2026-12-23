# EZGG Prac

Local CS2 practice for Windows: prefire routes, crossfire, a lineup library and bot deathmatch, on a server that runs on your own PC. Built with Rust and Tauri.

## Get it

Download `EZGG-Prac.exe` from [Releases](https://github.com/TheMishez/EZGGPrac/releases/latest). It tells you when a new version is out and updates itself. Or build it yourself with `build.cmd`, which needs [Rust](https://rustup.rs) and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

## Use it

1. Pick a folder with about 70 GB free and press **Install**.
2. Pick a mode and a map, then press **Play**. The server starts and CS2 connects by itself.
3. Pick a team. From then on the app is a remote control: change the route, difficulty or lineup and it happens in game.

If CS2 doesn't connect, open its console and paste. The command is already copied. If Windows Firewall asks about the server, you can press Cancel.

### Prefire

Difficulty sets how fast bots react and how well they aim, from 500 ms on Easy to 50 ms on Nightmare. **Harmless** bots look at you but never shoot. **Adaptive** starts at 300 ms, gets 15% faster after each deathless route and 20% slower when you keep dying. **More settings** has guns, headshots only, see-through walls, shifting bot positions, health, repeat and auto-skip.

The Cache and Cobblestone routes were generated from the maps themselves, starting at the entrances and holding spots Valve uses for Retakes.

### Crossfire

You hold a spot and bots swing at you from the corners in front of you. Clear them and you move to the next spot. Pick the kind of peek, the distance and how many bots come at once.

The spots come from the map itself: the mod starts from common holding positions and looks for places where cover hides a bot completely and one or two steps put it in full view. The first time on a map it keeps searching while you play, then remembers the result. **Hold from where I'm standing** makes a spot out of any position, and **Never show this spot** drops one for good.

In chat: `!cross next`, `prev`, `restart`, `hold`, `never`, `mine`, `all`.

### Nades

Stand on a spot, hold the nade, aim, and save it from the app or with `.savenade name` in chat. You can also paste a `getpos` line or a code a friend shared.

The server stops by itself 5 minutes after everyone has left. **Keep running** cancels that.

## How it stays off your game

The mods go into a second CS2 install that only runs the server, and the app refuses to install into a Steam library folder. The server runs in LAN mode with VAC off (`-insecure`), which applies only to the practice server. The app and server talk through files on your PC, with no open port for it.

## After a CS2 update

Press **Update**. Big CS2 updates can break the mods until their authors release a fix. Saved lineups are kept.

## What's inside

| Part | Where | License |
|---|---|---|
| EZGG Prefire, a fork of [Freefrag](https://github.com/largepelotas/Freefrag) and [OpenPrefirePrac](https://github.com/lengran/OpenPrefirePrac) | `mods/Prefire`, packed into the exe | MIT |
| EZGG Crossfire | `mods/Crossfire`, packed into the exe | |
| EZGG Bridge, the remote control | `mods/Bridge`, packed into the exe | |
| [Metamod:Source](https://www.metamodsource.net) | downloaded on install | zlib/libpng |
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) | downloaded on install | GPL-3.0 with a plugin exception |
| [MatchZy](https://github.com/shobhit-pathak/MatchZy) | downloaded on install | MIT |

Not affiliated with Valve, Refrag, Yprac or CS2.APP.
