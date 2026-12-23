# CS2 Highlights

A desktop app (C# / Avalonia) that analyses a **Counter-Strike 2 demo**, finds the good and funny moments for the players you choose, and plays them back in CS2 as a playlist — optionally fully automatic, with OBS recording one continuous highlight film.

Runs on **Linux (X11)** and **Windows**.

**[Step-by-step manual with screenshots](https://gamle.dk/cs2hl/en)** · [Manual på dansk](https://gamle.dk/cs2hl)

---

## Features

### Highlight detection
- **Multi-kills** – 3K, 4K, ACE (minimum configurable). Long gaps between kills split the clip into parts, e.g. `4K (1/2)`.
- **Clutches** – 1vN (minimum configurable), optionally including lost clutches.
- **Sniper shots** – AWP headshot / noscope, Scout headshot / noscope.
- **Kills with low HP** – the killer had at most N HP.
- **Team kills** – only between selected focus players.
- **Dual grenade clips** (optional) – an HE/molotov kill or grenade team damage becomes two clips: part 1 follows the thrower until just before the grenade goes off, part 2 follows the victim from just after the throw. The parts overlap in time on purpose; each has its own view dropdown (first-person, auto camera, shoulder …).
- **Grenade damage** (optional, off by default) – HE or molotov/incendiary damage from a focus player, no kill needed, on enemies and/or teammates. One clip per grenade (all hits from the same throw); kept when the grenade's total damage reaches the minimum (default 30 HP). The tag shows kind, total HP and how many enemies/teammates were hit, with 💀 for kills and 😬 when a teammate was hit. Friendly hits are left out here when "Damage to teammates → Grenades/fire" is on, so they are not found twice. Works with dual grenade clips.
- **Plant denied / defuse denied** (on by default) – a planter or defuser killed while planting/defusing. With focus players on one team, only denials made by that team (the enemy's plant/defuse stopped); with focus players on both teams, every denial. The clip follows the denier if he is a focus player, otherwise the planter/defuser; details show who, the weapon and how close the plant/defuse was to done.
- **Damage to teammates** (optional, off by default) – a focus player hurting any teammate, filtered by kind: grenades/fire (HE, molotov/incendiary, grenade impacts), knife and shots. Hits less than 4 s apart become one clip; the clip is kept when the total reaches the minimum HP (default 10). The tag shows total HP, victim(s) and kind, with 💀 if a teammate died.
- **Funny kills** – wallbang, through smoke, blind, in the air, knife, Zeus, HE, collateral, killed with a flashbang/smoke/decoy.
- **Bomb** (decided per round from which side the focus players are on, so halftime side switches are handled):
  - T focus: the **bomb plant** (if the bomb later explodes) and the **explosion**.
  - CT focus: the **defuse**.
- **Massacre** – three or more players **from the same team** dying close together in a short time (e.g. a rush running into a Negev), when a focus player is involved.
- **Overlap warning** – clips that share footage are marked with an orange ⚠ line, so you can untick one of them.

### Clip list
- Round number and **round clock** for start and end of each clip (`1:32 → 1:05`, `C4 0:28`, `freeze`).
- Expected length of the finished video, shown above the list.
- Per-clip **view dropdown**:
  - First-person (the player)
  - Chase cam (third person behind the player)
  - Victim view (first-person of the victim)
  - **Automatic cameras** built on the fly: `auto side` (killer and victim in frame), `auto shoulder` (over the killer's shoulder) or, when no position sees both, `auto killer`
  - The three nearest cameras from the camera file (if any) — one of them is the camera nearest the victim, marked `(victim)`
- Clips start on the first automatic camera (untick *Camera by default* for first-person). If no automatic camera with a verified free view was found, the clip starts on first-person (camera-file cameras are still in the dropdown). HE kills start on *Victim view*, knife kills on *Chase cam*.
- Bomb explosions and defuses get an automatic camera aimed at the bomb (`auto bomb A`, `auto defuse B`).

### Playback in CS2
- Exports a `cs2hl.cfg` playlist and copies the demo into the game folder.
- Numpad keys step through the clips; the last step is the end-of-match scoreboard.
- Optional **spawn camera intro** at the start of round 1 (T or CT spawn).
- Options: clean HUD (kill feed only), hide demo controls, X-ray.

### Auto-play
- Presses the keys for you and waits for each seek to finish by reading CS2's console log.
- Re-applies the camera a few times after each seek (CS2 may move the camera right after seeking).
- **Controls OBS** via its WebSocket server: starts the recording, **pauses during seeks/transitions** and stops at the end — the result is one clean film without jumps.
- Log window showing every step and the relevant console lines.
- **Load playlist…** plays a playlist `.cfg` from disk, without analyzing the demo again.
- With the web server running: records the **intro page** before the first clip, shows the **overlay** on the focus players' clips and records the **outro page** over the end of the match.

### Web pages for OBS (tab *Web / OBS*)
A built-in web server (ASP.NET Core / Kestrel, Linux and Windows) serves pages that OBS shows as **Browser sources**:

| Page | Address | Shows |
|---|---|---|
| Intro | `http://localhost:8765/intro` | optional heading and text, a line with the focus players |
| Outro | `http://localhost:8765/outro` | optional heading and text, scoreboard (you choose which players are in it) |
| Overlay | `http://localhost:8765/overlay` | name tag on the focus players' clips: round, player, tags and weapons (leaves after 6 s) |

- Put all three on top of the game capture **in the same scene**, each with the same width and height as OBS' base (canvas) resolution. Only the page that is *on* is visible; the others are transparent, so no scene switching is needed.
- Intro and outro have their own **show time**; *Show in OBS now* shows a page for that time (handy for testing). Auto-play records each page for exactly that time.
- **Templates**: each page is an HTML file. Pick it in the dropdown; `standard.html` is included. Edit it in the built-in editor, *Save as new* to make your own, or drop your own `.html` files in the folder. *Restore standard.html* brings back the original.
- Template folder: `~/.config/CS2highlight/web/` (Linux), `%APPDATA%\CS2highlight\web\` (Windows), with `intro/`, `outro/`, `overlay/` and `assets/` (images: `/assets/logo.png`).
- Placeholders such as `{{title}}`, `{{content}}`, `{{players}}`, `{{scoreboard}}`, `{{player}}`, `{{tags}}` are filled in by the app — the list is in the comment at the top of each standard template and under *Placeholders* in the editor. While a page is on, `<html>` has the class `cs2hl-show`; `--cs2hl-seconds` holds its show time.
- The control page `http://localhost:8765/` lists the addresses, has previews and *Show / Hide* buttons — it also works from a phone or another PC when *Allow other computers* is ticked (Windows may ask to allow the app through the firewall).
- **Sound**: intro and outro can each play a sound file from `assets/sounds/` (mp3/ogg/wav …, picked in a dropdown, with a volume setting). In OBS, tick *Control audio via OBS* on the intro and outro Browser sources so the sound is recorded. Auto-play starts the sound when the recording starts. The demo is **paused under the intro**, so no game sound is recorded there; the outro lies **over the end of the match**, so the win sound and the MVP music are recorded with it. CS2's own sounds (e.g. a music kit's MVP anthem) are inside the game's `.vpk` files; export them to `.wav` with *Source 2 Viewer* and drop them in the sounds folder.
- Settings are saved in `web-settings.json` next to the template folder.

### Remembered choices
All check boxes, numbers and folders in the main window and the auto-play window (including the OBS host, port and password) are saved in `ui-settings.json` in the same folder (`~/.config/CS2highlight/` or `%APPDATA%\CS2highlight\`) and restored at the next start. Delete the file to go back to the defaults. Note: the OBS password is stored as plain text there.

---

## Requirements

- Counter-Strike 2 (Steam)
- OBS Studio 28+ (only for automatic recording)
- **Linux:** an **X11** session (auto-play key presses use XTest and do not work under Wayland)
- **Windows:** CS2 must not run as administrator (otherwise key presses from the app are blocked)

The downloads include .NET, so nothing else has to be installed.

---

## Installation

1. Download the package for your system from the [latest release](../../releases/latest).
2. Unpack the whole archive into a folder.
3. Start `CS2highlight.exe` (Windows) or `CS2highlight` (Linux).

Keep the `Cameras`, `Maps` and `Web` folders next to the program. The Windows version is not signed, so Windows may warn about an unknown program the first time.

---

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/). From the repository folder:

```bash
dotnet run --project CS2highlight
```

Packages that include .NET:

```bash
dotnet publish CS2highlight -c Release -r win-x64 --self-contained -o out/win-x64
dotnet publish CS2highlight -c Release -r linux-x64 --self-contained -o out/linux-x64
```

The `Cameras`, `Maps` and `Web` folders are copied next to the executable. Pushing a tag such as `v1.0.0` makes GitHub Actions build both packages and publish them as a release (`.github/workflows/release.yml`).

NuGet packages: `Avalonia` 12, `DemoFile.Game.Cs` 0.46.

---

## One-time setup

### 1. CS2 launch options (Steam → CS2 → Properties → Launch options)

| Platform | Launch options |
|---|---|
| Linux (with OBS game capture) | `OBS_VKCAPTURE=1 %command% -condebug` |
| Linux (without) | `%command% -condebug` |
| Windows | `-condebug` |

`-condebug` makes CS2 write its console to `game/csgo/console.log`, which auto-play reads. Add `-conclearlog` to empty the file on every start.

> `con_logfile` does **not** work in the CS2 client — use `-condebug`.

### 2. OBS

- **Tools → WebSocket Server Settings** → enable, note the port (default `4455`). With authentication on, enter the password (*Show Connect Info*) in the auto-play window; without it, leave the field empty – but then others on your network can control OBS.
- **Settings → Output → Recording**: *Recording Quality* must **not** be "Same as stream", and the type must be *Standard* — otherwise OBS cannot pause the recording.
- **Settings → Video**: set *Base (Canvas)* to your monitor resolution and *Output (Scaled)* to the same aspect ratio (e.g. 3440×1440 → 2560×1080). For a 16:9 film, run CS2 at 1920×1080 in *Fullscreen Windowed*.
- Add a **Game Capture** source (on Linux, see below) → right-click → *Transform → Fit to screen*.
- For intro/outro/overlay: add three **Browser** sources above it (`/intro`, `/outro`, `/overlay`, same size as the canvas, see *Web pages for OBS*).

#### Linux: Vulkan game capture

On Linux, OBS' *Window Capture* can show CS2 (Vulkan) as black. If it does, use [obs-vkcapture](https://github.com/nowrep/obs-vkcapture):

- Use **native OBS** (e.g. `ppa:obsproject/obs-studio`), not Flatpak — Steam/CS2 run natively, and mixing Flatpak OBS with a native game is fragile.
- Build obs-vkcapture against your installed OBS:

```bash
sudo apt install build-essential cmake git pkg-config libsimde-dev glslang-tools \
  libvulkan-dev libgl-dev libegl-dev libx11-dev libx11-xcb-dev \
  libxcb1-dev libxcb-dri3-dev libxcb-xfixes0-dev libwayland-dev wayland-protocols
git clone https://github.com/nowrep/obs-vkcapture.git
cd obs-vkcapture && mkdir build && cd build
cmake -DCMAKE_INSTALL_PREFIX=/usr -DCMAKE_BUILD_TYPE=Release ..
make && sudo make install
```

- Start CS2 with `OBS_VKCAPTURE=1 %command% -condebug`. If the capture stays black on X11, start OBS with `OBS_USE_EGL=1 obs`. NVIDIA needs driver ≥ 515 and `nvidia-drm.modeset=1`.

---

## Automatic cameras

Cameras are built on the fly – no camera file is needed.

### Maps with known geometry

The `Maps` folder contains the walls, floors and props of these maps as a voxel grid: **Ancient, Anubis, Cache, Inferno, Mirage and Nuke**. On them CS2highlight

- keeps every camera at least 32 units from walls, floors and ceilings,
- only uses a camera if the line to the players does not pass through the geometry (the last 40 units at the camera and the target are not checked, because players stand there),
- raises the camera as high as the room allows, never through a floor or into a ceiling.

Camera positions are chosen among places where players have stood, so a camera is always inside the playable area. The status line under *Cameras* shows whether the map's file was used.

### Other maps

On other maps the app guesses the open space from the demo itself, so there are fewer cameras and they are placed more carefully:

- **Floors** – a level where players have stood on the ground at least 3 times is a solid floor. Cameras never look or move through it.
- **Free sight lines** – shots that hit without going through a wall, bullets up to their first impact and the paths of flying grenades prove that the air is free.
- **Walls** – found from grenade bounces, bullet impacts and wallbangs, and from spots right next to a much-used floor where nobody has ever stood. They get a safety margin of up to 64 units.

A camera is only placed where players have stood in all four neighbouring cells too, so it is never against a wall. Walls that nothing in the demo touched can be missed.

### When no camera sees both players

For long-range kills and tight corners an **`auto killer`** camera is used: it sees the killer from the side or behind, looking in the direction of the shot. If no camera with a verified free view is found, the clip starts in first-person.

---

## Camera files (optional)

Camera files are for special positions you want to choose yourself; they appear in the dropdown next to the automatic cameras.

Cameras are defined per map in `CS2highlight/Cameras/cam_<map>.cfg`, e.g. `cam_inferno.cfg` (the `de_` prefix is dropped; `cam_de_inferno.cfg` also works).

**Getting coordinates:** in a demo, switch to the free camera, move to the spot and type `getpos` in the console. Paste everything after `setpos`:

```
// name;<output of getpos>
A1;-1250.5 640.2 210.0;setang 12.4 -35.7 0.000000
B2;1980.0 2875.1 260.3;setang 18.0 -120.5 0.000000
T-spawn;-2102.640625 635.241455 233.857651;setang 23.712042 -44.581783 0.000000
CT spawn;2410.0 2050.0 160.0;setang 10.0 -170.0 0.000000
A-bomb-site;1950.0 450.0 250.0;setang 25.0 -90.0 0.000000
A-defuse-site;2100.0 300.0 230.0;setang 30.0 135.0 0.000000
B-bomb-site;300.0 2900.0 280.0;setang 28.0 -60.0 0.000000
B-defuse-site;450.0 2700.0 240.0;setang 35.0 110.0 0.000000
```

- Numbers: `x y z` (setpos) and `pitch yaw roll` (setang). Decimal point, not comma. The old format `A1;-1250.5;640.2;210.0;` also works.
- Lines starting with `//` and lines without numbers are ignored.

**How cameras behave**

- With `setang`, the camera's **direction (yaw) is locked**; only up/down (pitch) follows the action. A camera is **not used** when the action is behind it or more than *Camera view ±* degrees (default 40°) to the side.
- Without `setang`, the camera turns freely toward the player.
- *Shift toward victim* moves the aim point a bit toward the victim (max ~20° from the player), so more of the situation is in frame.

**Special camera names** (several of the same kind are allowed; one is picked at random)

| Name contains | Used for |
|---|---|
| `spawn` + starts with `T` / `CT` | Intro at round 1 (uses its `setang`) |
| `bomb` + starts with `A` / `B` | Extra choice for bomb explosions on that site (an automatic camera is built anyway) |
| `defuse` + starts with `A` / `B` | Extra choice for defuses on that site |

---

## Usage

1. **Open CS2 demo…** and wait for the analysis.
2. Tick the **players to focus on**.
3. Choose what counts as a highlight and press **Find highlights**.
4. Review the list: untick clips you don't want, pick a view per clip, watch for ⚠ overlaps.
5. Check the **CS2 csgo folder** (found automatically via Steam's `libraryfolders.vdf`) and press **Export to CS2**.
6. In CS2: open the console and run `exec cs2hl` — the demo loads.

### Manual playback

| Key | Action |
|---|---|
| Numpad + | Next clip (hold ~1 s, then release) |
| Numpad − | Previous clip |
| Numpad Enter | Replay current clip |
| Numpad 5 | Re-apply player/camera without seeking |
| Numpad * | Pause the demo |
| Numpad 0 | Resume the demo |
| Numpad . | Stop the demo (`disconnect`) |

Pressing seeks; releasing sets the view. The demo is paused while the key is held.

### After recording

CS2 remembers key binds, so the numpad keys keep working after the demo is closed – including **Numpad . = `disconnect`**, which would throw you out of a match. Paste this into the console before you play again:

```
unbind KP_DEL; unbind KP_PLUS; unbind KP_MINUS; unbind KP_ENTER; unbind KP_5; unbind KP_MULTIPLY; unbind KP_INS; spec_autodirector 1; cl_draw_only_deathnotices 0
```

If you use the numpad yourself, bind those keys again (or run your autoexec). Each exported demo is copied to the `csgo` folder as `cs2hl_….dem`; delete the copies when the film is done.

### Auto-play

1. Export, then press **Auto-play…**.
2. Press **Check console log** — `console.log` should be found.
3. Fill in the OBS password if authentication is on (or untick *Control OBS*).
4. Press **Start** and click into the CS2 window before the countdown ends. Don't touch keyboard/mouse while it runs; CS2 must stay the active window.

For every step auto-play: pauses OBS → presses Numpad + → waits for `Demo Skipping finished at tick N` in the log → releases → taps Numpad 5 at 0.25 / 0.7 / 1.5 s → resumes OBS after 1.7 s → waits for the clip to end.

About 1.7 s of each clip's lead-in is cut by the pause; raise *Sec. before* if you want more build-up.

### Load a playlist

**Load playlist…** (next to *Auto-play…*) opens the auto-play window with the clips from a `.cfg` file. Use it to record an earlier export again, or a playlist made by another program in the same format. No demo has to be open in CS2highlight.

1. In CS2, run the **same** file, e.g. `exec cs2hl` — otherwise clips and lengths don't match. The auto-play window shows the file's name.
2. Press **Load playlist…** and choose the file in CS2's `cfg` folder.
3. Continue from step 2 under *Auto-play* above.

Good to know:

- Every export overwrites `cs2hl.cfg`. To keep a playlist, copy it to another name in the same folder (e.g. `mymatch.cfg`, run with `exec mymatch`) and keep its `cs2hl_….dem` in the `csgo` folder.
- The overlay page is not shown, because the kill data is not in the file. Intro and outro pages still are, if they are turned on.
- An outro longer than what is left of the demo can end in CS2's menu.

**For other programs:** use the same `+hl_N` / `-hl_N` aliases and keys as `cs2hl.cfg`, and put a comment line before each clip. The title is the rest of the line:

```
// clip 3 tick=48210 seconds=8.5 player=Name title=Any text
```

Without that line, the length is read from `(8s)` in the clip's `echo` text.

---

## How it works

- The demo is parsed with [DemoFile.Net](https://github.com/saul/demofile-net): kills, rounds, positions, HP, bomb events and each player's entity slot.
- CS2 has no `.vdm` scripting like CS:GO, so playback is an **alias chain** in `cs2hl.cfg`. Keys are bound to `+`/`−` aliases: *press* runs `demo_gototick`, *release* sets the view.
- The view is set on release because CS2 ignores `spec_player` on the same tick as `demo_gototick`.
- First-person uses `spec_mode 1; cl_demo_freecam 1; spec_player <slot>` — the entity slot, because `spec_lock_to_accountid` doesn't work when watching your own demo.
- Cameras use `cl_demo_freecam 0; spec_goto x y z pitch yaw`.
- Auto-play reads `console.log`, because the seek runs over several frames and can take from 0.1 s to several seconds. Note that `echo` output is **not** written to `console.log`.

Several of these findings come from the source and notes of [CS Demo Manager](https://github.com/akiver/cs-demo-manager).

---

## Troubleshooting

| Problem | Fix |
|---|---|
| `exec: couldn't exec cfg/cs2hl.cfg` | The csgo folder must be `…/Counter-Strike Global Offensive/game/csgo`, not the root folder. |
| Wrong player in first-person | Re-analyse the demo after updating (player slots are read during analysis). |
| Camera doesn't switch / sticks | Make sure auto-play finds `console.log` (`-condebug`) so it waits for each seek. |
| *Console log not found* | Add `-condebug` to the launch options and restart CS2. |
| `OBS … 503 OutputNotPaused` | Recording Quality is "Same as stream" — choose a real quality. |
| `Could not start on port 8765` | The app is open twice, or another program uses the port. If you change the port, change the addresses in OBS too. |
| `not open in OBS` in the log | A Browser source is missing or hidden – check its address and the eye icon. |
| The intro is always visible | The address in OBS ends in `?preview=1` – remove it. |
| No sound on the intro/outro | Tick *Control audio via OBS* on the Browser source. |
| `OBS closed the connection (4009)` | Wrong WebSocket password (*Show Connect Info* in OBS). |
| Black Game/Window Capture (Linux) | Install obs-vkcapture and use `OBS_VKCAPTURE=1 %command%`. |
| CS2 crashes on FACEIT/other demos | Demos from other CS2 versions may not play; use Valve matchmaking demos. |
| Keys do nothing (Linux) | You're on Wayland — auto-play needs an X11 session. |
| Keys do nothing (Windows) | CS2 runs as administrator; run it normally. |

---

## Credits

- [DemoFile.Net](https://github.com/saul/demofile-net) – CS2 demo parser
- [Avalonia UI](https://avaloniaui.net/)
- [CS Demo Manager](https://github.com/akiver/cs-demo-manager) – valuable notes on CS2 demo playback quirks
- [obs-vkcapture](https://github.com/nowrep/obs-vkcapture) – Vulkan game capture for OBS on Linux

## License

Copyright © 2026 Gamle Gamere – [gamle.dk/cs2hl](https://gamle.dk/cs2hl)

The source code is released under the [MIT License](LICENSE). Licenses for the libraries in the packages are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). The files in `Maps` are made from Valve's maps and are not covered by it.

Not affiliated with Valve. Counter-Strike is a trademark of Valve Corporation.
