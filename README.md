# MSC Co-op

A multiplayer mod for **My Summer Car** (Steam), written from scratch. Two to eight players join one lobby over
Steam and play in the same Finland.

> Early version. What works now and what comes next is listed below.

## Install and play

1. Download **MSCCoop-Launcher.exe** from the [latest release](../../releases/latest) and put it anywhere.
2. Start it. It finds My Summer Car, downloads the mod and keeps both itself and the mod up to date on every start.
3. Press **PLAY**. The game starts through Steam with the mod switched on for that session. Leave the launcher open;
   when the game closes it switches the mod back off, so starting the game straight from Steam stays single player.
4. In the game press **F9**: *Host a game* creates a friends-only lobby and copies its code. Friends join with the
   code, from a Steam invite (*Invite* button) or with *Join game* in the Steam friends list.
5. Everyone loads into the game as usual (Continue).

All players need the same mod version; the launcher takes care of that. Other mods that use the same loader
(`winhttp.dll`, UnityDoorstop) keep working: the launcher only changes `doorstop_config.ini` while you play and
puts the old one back afterwards.

## What it does (0.1)

- Steam lobby for up to 8 players: host, invite, join by code or from the friends list; version check.
- Players: everyone sees everyone (a simple figure with a name tag for now), moved with snapshot interpolation
  timed by the sender's clock, so they move smoothly at any frame rate and through packet loss.
- Vehicles: the player in the driver's seat simulates the vehicle and streams it at 25 Hz; the others play the
  stream back (cubic interpolation from position and velocity, brief extrapolation on loss). Players sitting in a
  vehicle are placed relative to it, so they stay in their seat.
- Chat in the F9 window.

## Planned

- Real character model and animations
- Items and physics objects (ownership on grab, smooth hand-off)
- Car parts, bolts and wiring; doors, lights, radio
- World: time of day, weather, shops, jobs; the host's save loaded on every client
- Engine and wheel sound / visuals on remotely driven vehicles

## Building

Needs the .NET SDK and the game installed (it references the game's own assemblies).

```
tools/build.sh 0.1.0        # dist/v0.1.0/msc-coop.zip + MSCCoop-Launcher.exe
```

`src/MSCCoop.Loader` is started by UnityDoorstop before Unity's domain is set up and loads `src/MSCCoop` once Unity
is up. `launcher/` is the WinForms launcher. A release needs exactly two assets: `msc-coop.zip` (laid out like the
game folder) and `MSCCoop-Launcher.exe`; the launcher compares the release tag with what is installed.

## Credits

[UnityDoorstop](https://github.com/NeighTools/UnityDoorstop) 3.4 by NeighTools (CC0) loads the mod.
