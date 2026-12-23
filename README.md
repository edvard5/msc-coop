# MSC Co-op

A multiplayer mod for **My Summer Car** (Steam), written from scratch. Two to eight players join one lobby over
Steam and play in the same Finland.

> Early version. What works now and what comes next is listed below.

## Install and play

1. Download **MSCCoop-Launcher.exe** from the [latest release](../../releases/latest) and put it anywhere.
2. Start it. It finds My Summer Car, downloads the mod and keeps both itself and the mod up to date on every start.
3. Press **PLAY** (or start the game from Steam; the mod stays installed and does nothing until you host or join).
4. **Host:** in the main menu press **F9** and *Host a game*. Your save loads and the lobby code is copied.
   Invite friends with the *Invite* button (Steam overlay) or send them the code.
5. **Join:** accept the Steam invite (or *Join game* in the Steam friends list, or F9 and the code) while in the main
   menu, or even with the game closed. The host's save comes over and you load into the host's world. Your own save is
   kept aside and comes back when you leave or quit.

All players need the same mod version; the launcher takes care of that. *Remove mod* in the launcher takes it out
again and puts back any `doorstop_config.ini` another mod had.

## What it does (0.12)

- Steam lobby for up to 8 players: host, invite, join by code or from the friends list; version check.
- Joining loads the host's world: the host's save files are sent over; the joiner's own save is backed up and
  restored afterwards (also after a crash, at the next start).
- Players: real MSC characters (built at runtime from the game's own people), customizable live in F9 > Character
  (body, shirt, pants, face from the game's own textures, with a preview of yourself). Walk and stand animations,
  head look, the seated pose of the game's NPC drivers in vehicles, crouching, and what your hands do, using the
  game's own NPC gesture clips where it has them (waving, drinking, smoking, punching, carrying) and poses for the
  rest (the finger, checking the watch); moved with snapshot interpolation
- Voice: swearing, drunk talk, "yes" and the finger's line play from your character for the others (same line).
  timed by the sender's clock, so they move smoothly at any frame rate and through packet loss.
- Vehicles: the player in the driver's seat simulates the vehicle and streams it at 25 Hz; the others play the
  stream back (cubic interpolation from position and velocity, brief extrapolation on loss). Players sitting in a
  vehicle are placed relative to it, so they stay in their seat.
- Items: every loose item has one owner who simulates it; the others play it back smoothly and put it down exactly
  where it came to rest. Picking something up (or knocking it over nearby) makes you the owner. A joining player gets
  the current item positions from the host.
- Car parts: attaching a part to its place (wiring too), detaching it, tightening/loosening its bolts and adjusting it (camshaft gear,
  distributor) happen on everyone's game (the game's own assembly, removal and bolt FSMs are driven through the same steps).
- Ignition keys and starters.
- NPCs, jobs, fires and the radio (grandma, police, strawberry field, house jobs, fireplaces, grills, garbage barrel,
  house fire, radio stations, the home telephone's calls) run as on the host: every state they enter on the host is forced on the others;
  what a joining player clicks on them still goes through.
- Pedestrians and traffic (highway cars, police, bus, NPC cars) are where they are on the host, for anything within
  400 m of another player.
- Sleeping: when anyone sleeps, the time moves for everyone.
- Joining in the middle of a game: the host saves first, so the joiner gets the world as it is right now.
- Saving: the host's game saves the shared world every 10 minutes and with "Save now" in F9. A joining player's PC
  keeps a copy of the shared world in its save folder (MSCCoop_last_coop_world) before putting its own save back.
- Time of day and weather follow the host.
- Doors on hinges (car doors, hatches, hoods, house doors): whoever is closest moves them and the others see the same
  swing; a joining player gets every door as the host has it (the game itself loads all doors shut).
- Remotely driven vehicles: engine sound from the driver's rpm/throttle, spinning and steering wheels, the
  tractor's front loader arm.
- Vehicles nobody drives (pushed, lifted with the loader, towed, rolling) are simulated by the player they move near
  and come to rest at the same spot for everyone; a joining player gets the host's vehicle positions.
- Everything you use: switches, dashboard buttons and knobs, turn signals, wipers, lights, car and house doors,
  the handbrake, shop counters, the post office, lottery, video poker, opening part boxes... Every state an object
  enters because someone pressed something is replayed on the others' copy of that object (about 400 objects).
  Things that act on the player themselves (getting into a car, sleeping, eating's effect) and on-screen menus stay
  local.
- New items (bought in the shop, unpacked from a grocery bag, moose meat, spray cans...) appear for everyone: the
  game's own item creators run on each machine and the new item gets the same ID and position.
- Items keep the same state for everyone: bottles left in a beer crate, food eaten, fuel in a can, items used up or
  hidden. Money is shared.
- Proximity voice chat from the speaker's character: Opus up to 128 kbit/s (default), RNNoise noise suppression,
  microphone by key (hold or press), by voice (level slider over a live meter), always or off, microphone and voice
  volumes, distance falloff, device choice and "hear myself" (F9 > Voice).
- A modern in-game interface (F9): Play (host, join by code or invite, lobby code, players with talking
  indicator), Character, Chat and Settings (name tags, chat overlay, notifications) and Voice.
  Notifications top right, a chat overlay with quick chat (F8), a status pill bottom left; scales with the screen.
- A modern launcher: one window with status, PLAY, updates, game folder and the release notes. PLAY presses the game's
  "Configuration" window for you, so the game starts straight away.

## Planned

- Items bought, eaten or spawned during the session
- Engine and wheel sound / visuals on remotely driven vehicles

## Developer mode

Create `_MSCCoop_dev.txt` in the game folder: `_MSCCoop_dev\packets.log` gets every event message and per-type
counts, and any `*.dll` dropped into `_MSCCoop_dev\` with a `public static class Probe { public static void
Run(System.Action<string> log) }` runs inside the game (output next to it). `Dev.InjectReceive(bytes)` feeds a
packet into the game as if a player sent it.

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
[Opus](https://opus-codec.org) 1.5.2 and [RNNoise](https://github.com/xiph/rnnoise) (BSD 3-Clause) for voice chat,
built into `msccoop_voice.dll` by `native/build.sh`.
