# PZA's WASD & Controller Support for Meitou (beta 0.16.0)

[![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/V1V52D7I3O)

**Version 0.16.0 (beta, 2026-12-28; the game shows 0.16.0-mp.7). Needs Meitou 0.33.0 or newer;** checked up to 0.55.1, in test runs, not in long play yet.

- **Climb walls (0.16):** press jump facing a wall 1.1 to 2.5 m high to grab the edge and pull yourself up. Needs both arms and legs. On by default (Settings > Mods). Works in multiplayer too (little tested).
- **Falls hurt on impact (0.16):** the damage comes as the body hits the ground, not once it lies still, and each landing counts by its own height.
- **Multiplayer (0.16):** the server and all players need the same version. Driving in a joined game also needs a VehicleFramework that sends its vehicles to other players; 0.5.3 does not yet.
- **Build mode (0.15.7):** W A S D and the left stick move the view.
- **Your own IEDs (0.15.6):** detonate them from the dial's vehicle page, with PZA's Stobe's Foundry.
- **Vehicles (0.15.5):** W A S D and the stick steer a vehicle directly instead of sending it along a planned route, so it keeps its power uphill. Pull back to reverse cars and boats. The dial has a page with lights and crew, and the control strip shows the vehicle's own controls.
- **Meitou 0.47 (0.15.3):** first person works again.
- **Group speed works while you steer (0.15.2):** your character keeps to the slowest squad member set to Group within 150 m, with the keys and the controller.
- **First person (0.15.2):** at a full run your arms swing lower, out of the view.
- **Falling NPCs can explode (0.15):** NPCs, animals and corpses burst when they drop about 12 m (40 ft) or more; your own characters never do. Settings > Mods, off by default.
- **Fall damage for everyone (0.14):** anyone who falls as a limp body from more than 3 m is hurt (Settings > Mods, on by default), dead NPCs and animals too since 0.15.4; high falls can cost a leg (off by default).
- **Beds, cages and playing dead:** you can get out with WASD on. Let go of the keys or stick, then hold a direction. A locked cage tells you to right-click for the menu (Pick Lock).
- **Gates:** the camera no longer jumps up when you walk under one, in third or first person. The same goes for houses dug into a hillside in third person.
- **Black walls and missing ceilings:** buildings keep their real walls, ceilings and beams in the close views, also while the free camera, a conversation or Photo Mode has the view.
- **Since 0.12.5:** Y cycles the camera views and X opens the inventory; hold LB and use the D-pad to page through screens, stances, tasks, weapons and vehicles; dials on Meitou's own interface; the Scrap Carbine with Stobe's Foundry; a setting to hide your own head in first person; Shift+F also works with WASD off.

**0.12.2:** a hotfix for the Meitou 0.27.1 nightlies, where the mod stayed off, and the views' crosshair draws again there. **0.12.1 (2026-12-10):** The flying update: a glider, controlled flight and vehicles, plus a new jump key.

**0.12.1:** getting in and out of a vehicle moved from Shift+O to **Shift+Enter**, so Shift+O is LEAF on Meitou's window key alone.

- **[BETA] Glider.** Press jump again in the air, or jump toward a drop of 2.5 m or more, and a glider opens: drift down, steer with W A S D or the stick, land softly with no fall damage. Hold Shift (or L3) to dive; jump again to let go.
- **[BETA] Controlled flight.** Shift+T (or hold A) takes off. Fly where you look; RT / LT climb and descend; Shift or L3 boosts; a jump press opens the glider; Shift+T lands. On / off in Settings > Mods.
- **[BETA] Vehicles.** With deseven's VehicleFramework (and MadBeep's vehicles): Shift+Enter gets in and out, W A S D or the stick drive, and pulling back reverses cars and boats. A parked helicopter takes off with the jump key or a push (the rotor spins up for about 3 s), then hovers; the jump key switches Hover and Land.
- **New jump key: Shift+Space,** and it does not pause the game (plain Space still pauses). Settings > Mods > Jump key also offers Shift+I or Ctrl+Shift+U. Shift+U is now free for PZA's Supply Lines.
- **Weapon pick for keyboard and mouse.** AUTO / HIP / FISTS on the window's Control tab; it was only on the controller's orders dial.
- **Also in this release (0.11.5):** the over-the-shoulder camera no longer jumps onto gates and arches; an Over-the-shoulder distance setting; runs on Meitou 0.27.

**0.11.5 (2026-12-07):** the over-the-shoulder camera no longer jumps onto gates and arches, and a new **Over-the-shoulder distance** setting (1.2 to 6 m, default 2) sets how far behind you it sits. Runs on Meitou 0.26.3 nightlies and 0.27.0; the jump shows over leftover combat poses on 0.27.0; the field-of-view hints say 45 degrees from Meitou 0.27.

**0.11.4 (2026-12-04):** the walk / jog the left stick sets is always put back, so characters no longer stay stuck at a jog; with the Manual Combat mod the controller moves, dodges and fights again in a fight.

Play Meitou like a third-person game: steer your character yourself with **W A S D** or a **game controller** (Xbox, PlayStation,
Switch Pro and others), the camera following, with an over-the-shoulder view and a first-person view. Press **V** (or the pad's View / -
button) to switch it on and off; while it is off, Meitou plays as usual.

**Steam Workshop:** https://steamcommunity.com/sharedfiles/filedetails/?id=3841676799

**Download:** the mod zip and its source zip are on the [Releases page](https://github.com/PZA-Mods/PZAMeitouWASDController/releases). Building from source: [BUILD.md](BUILD.md).

![PZA's WASD & Controller Support: the controller layout](media/controller-layout.png)

## New in 0.11.0
- **[BETA] Jump:** the jump key (Shift+Space since 0.12.0), or A with nothing under the crosshair. A hop from standing; walk and run jumps on the move. On / off in Settings > Mods.
- **[BETA] Ledges: Fall** (off by default): push on at a drop and you tumble over it as a ragdoll; jump at a drop to leap off. Legs are hurt
  by how hard you land. **R3 during a jump:** dive.
- **[BETA] Leap:** jump at a small gap, lip or low step and you leap across onto the ground beyond.
- D-pad left at normal speed: slow motion (PZA's SlowMo if installed, else 0.30x).
- The controller in the **title, Esc, save and load menus** (D-pad moves, A presses; an on-screen keyboard types save names) and in
  **conversations** and PZA's windows (D-pad picks, A says).
- First-person field of view slider; HIDE UI on the screens dial (menus still show).
- With PZA's Director's Kit: flick the right stick to step its locked camera a quadrant; its kill-cam shots take over the WASD views cleanly
  and hand back.
- Fixed on Meitou 0.22: L3 sneak and two orders-dial tasks pressed the wrong game action.
- No steering in cages and beds; a way out when stuck on rough ground.
- Window places and rebound keys now stay after a restart; loading a save or starting a new game no longer carries the last game's steering,
  slow motion or view over.
- **Weapon swapping:** the Orders dial's **third page is for swapping weapons** (AUTO = the game's pick, HIP weapon, FISTS). Fixed: a dial
  could stay stuck open.

**The jump, ledge-fall and dive features are BETA** and will likely be split off later into separate frameworks other mods can build on.

## In action

![Pick someone up and carry them, then "Follow me!" from the squad dial](https://images.steamusercontent.com/ugc/16769140161264887818/8A45C3B57042E28C195DB73EA50B95C9CB5681C7/)

![Trading with the controller: the right stick moves the pointer, A clicks, B closes](https://images.steamusercontent.com/ugc/17742831332842439697/1260C85EE06802644CA95B194D0656FE443C2713/)

| Squad dial (hold RB) | Screens dial (hold LB) |
|---|---|
| ![Squad dial](media/wasd-squad-dial.jpg) | ![Screens dial](media/wasd-screens-dial-map.jpg) |

## Keyboard and mouse

| Key | What it does |
|---|---|
| **V** | WASD Control on / off |
| **W A S D** (or the arrows) | Move the first selected character, relative to the camera; let go and they stop. Stairs, walls and ledges are followed as with a right click |
| **Z** | Over-the-shoulder view on / off |
| **N** | First-person view on / off (look all the way round; your character turns with you) |
| **Mouse** | In a view: turns the camera; a small cross marks the middle, and left / right click act on what it is on (looking past your own character) |
| **G** | Point at one of your characters and press G: control moves to them |
| **Shift+Space** | Jump; again in the air, the glider (BETA; the key is a setting) |
| **Shift+T** | Controlled flight on / off (BETA) |
| **Shift+Enter** | Get in or out of a vehicle (with deseven's VehicleFramework) |
| **Shift+F** | The rest of your squad follows you; again: they stop |
| **Alt** (held) | Frees the mouse pointer |
| **X** | Meitou's own run speed (walk, jog, run, squad pace) |
| Q / E, middle mouse, wheel | Turn, tilt and zoom the camera as usual |

Ctrl and P are left alone on purpose (Meitou's camera orbit and photo mode). Nothing fires while you type in a text box. Trade, inventory
and loot windows free the pointer by themselves.

## Game controller

- **Left stick:** move. A light push walks, a medium push jogs, a full push runs (with squad pace on, the full push keeps the squad together).
- **Right stick:** look around, up and down too.
- **RT / ZR:** interact: a tap does what a right click does (attacks a hostile, talks to a friend, loots). **Hold ZR** for the full menu
  (stealth knockout and the other attacks too), aim with the stick, let go to pick.
- **A** (bottom button): **the safe action** for what the crosshair is on, named on a line under it: talk, trade, first aid, pick up, loot;
  open, close, lock a door; your own chest's inventory. Never an attack, a lockpick or a theft: those stay on hold RT. In a window (trade,
  inventory, loot, the map and the other screens) A is the click (the right stick moves the pointer there).
- **B** (right button): select / inspect; closes a window; cancels a dial.
- **Y:** next camera view (normal, over the shoulder, first person). **X:** inventory.
- **A with nothing under the crosshair:** jump; again in the air, the glider. **Hold A:** controlled flight (BETA).
- **LB / RB:** previous / next squad member.
  - **Hold LB** for the **screens dial:** map, inventory, character, squads, build, crafting, tech, faction, always in the same places;
    aim and let go to open, **B** cancels. D-pad left / right turns the page: stances, tasks, weapons, vehicles.
  - **Hold RB** for the **squad dial:** your squad's faces in a circle; aim and let go to take control, **B** cancels. Top: **everyone**. Bottom: **squad
    pace** on / off. Left: **follow me** (your character calls "Follow me!" and the rest of the squad follows you; choose it again and they
    stop). Big squads get pages (D-pad or LB).
  - **Hold LB + RB together** for the **orders dial:** **Stances** (Kenshi's eight orders: hold, block, passive, ranged, jobs, taunt,
    sneak, chase, each lit when on) and, on its next pages (D-pad left / right), **Tasks:** stop, medic, rescue, prospect, put down,
    clear jobs, rest, select all; **Weapons:** auto, hip weapon, fists; **Vehicles**. A slice that doesn't apply now is dimmed and stays in its place.
- **LT / ZL (hold):** highlight; with ZR: loot / steal. **LT + B:** stop.
- **L3:** sneak. **R3:** camera behind you; hold to look back.
- **D-pad:** zoom (normal view), game speed. **Menu / +:** pause; hold for the game menu. **View / -:** on / off.

**While a dial is open time runs at a quarter** (or Pause /
Normal, in the window); your own pause or speed change wins. Every pick is checked a moment later: if it changed nothing in the game, a
short note says so. While you use the controller, **a line at the top of the screen** says what its buttons do right now (setting
"Controller prompts").

The full layout is in the picture above and on the window's KEYS tab. A Switch Pro controller works best when Meitou is started through
Steam (as a non-Steam game), so Steam Input handles it.

## The window
Starts as a tiny **WASD ON / OFF** button (top right): click to switch, **+** opens the window, drag it, mouse wheel for its opacity. Tabs:
CONTROL (on / off, camera view, look speed, invert, shoulder side, time under a dial), KEYS (change the keys; the controller list) and HELP. Everything is also
on **Settings > Mods** under the mod's row.

## Requires
**Meitou 0.33.0 or newer** (0.14.0 checked on 0.33.0 through 0.44.0 and 0.46.2). **Linux and Steam Deck:** not tested; reports are welcome.

## Install
- **Workshop:** subscribe, then tick **PZAWASDControlMeitou** in Meitou's mod list.
- **By hand (GitHub):** unpack `PZAWASDControl.Meitou-0.14.0-beta.zip` into Kenshi's folder (`Kenshi\mods\PZAWASDControl\`), then tick
  **PZAWASDControl** in Meitou's mod list.
- No items or world data; load order doesn't matter. Safe to remove at any time.

## This is a beta
The basics (walking, stairs, the views, the controller, ZR, the squad and screens dials, "Follow me!") were played a lot. **This build
(0.13.8) passed its offline checks on Meitou 0.33.0 through 0.44.0 and test runs on 0.44.0; its newest parts are not played much yet:** the bed, gate and ceiling fixes, the
orders dial on LB + RB, A's safe action, time slowing under a dial, the line of prompts at the top, and the checks after each pick. Tell us
how they feel.

Known limits:
- Removing a single job from a character's job list has no controller shortcut yet (CLEAR JOBS on the orders dial removes them all).
- A's safe action covers people, doors and your own containers; beds and buildings still go through RT.
- A right click on your own squad member in a view usually opens nothing (Meitou has no action for them there).
- The squad dial shows the squad bar's members, at most 30.
- Follow me's on / off only knows the follows it started itself.
- With Settings' Hardware mouse on there is no crosshair (the look still works).
- It steers one character at a time (the first selected one); the rest follow Meitou's own orders, or you (follow me).
- No manual combat (attack / block / dodge with keys); ZR gives the game's own attack orders.
- D-pad zoom works in the normal view only.
- Controller buttons cannot be rebound yet (keyboard keys can).
- Texts are in English only for now.

## Planned
Ideas, no dates: jobs on the controller (remove one from a dial; clearing them all is in), A's safe action for beds and buildings, actions for your own squad members in a view, mouse-wheel
steps into the views, vibration when your character is hit, texts in Russian, Chinese and Japanese.

## Reporting a bug
What happened, how to make it happen again, keyboard or which controller, your Meitou version and mod list, and Meitou's `log.txt` (in your
Meitou folder) copied right after that session. Our lines start with `pza.wasdcontrol`. Post it in its thread on the Meitou Discord or in the
Workshop page's Bug reports discussion.

## For modders
Other mods can read WASD's state and hold its steering through `WasdApi` (found by type name, no reference to our DLL): see [docs/api.md](docs/api.md).

## Licence and source
GNU GPL version 3 or later; the source is attached to the release (`-source.zip`). Made by **PZA**. Inspired by Direct Control for Kenshi
(smokefoolius); no code shared. Thanks to **BeatTheCount**, whose Gamepad mod for Meitou gave us the ideas of a safe extra button named on
screen, lighting the stances from your character's orders, and the line of prompts; we rewrote them in our own code. Unofficial fan-made mod; not affiliated with Lo-Fi Games.
