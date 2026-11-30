# RefractorForge

**A from-scratch, open-source native Windows map editor for Battlefield 1942 (2002) and Battlefield
Vietnam (2004).**

> ⚠️ **Beta software.** RefractorForge is under active development. It reads and writes real game files -
> **keep a backup of any map you care about before saving over it.** Every tool that changes an archive in place
> makes a dated backup beside it first, but your own copy is the one that counts.

RefractorForge opens a level, draws it in real time - terrain, the real object meshes, water, sky, fog, lighting -
and lets you edit it the way Battlecraft does, without Battlecraft's structural limits. The 1024-template,
2048-object and 4096-metre walls of the 2004 editor come from one fixed-size in-memory structure; they are not in the
map *files*, which are plain-text `.con` scripts, raw heightmaps and textures inside `.rfa` archives. A tool that
works on those files directly inherits none of those limits.

It ships as one self-contained `RefractorForge.exe` with a dark, Battlecraft-style Dear ImGui interface, and reads
the game's own assets from your installed copy at runtime. A Japanese interface is included.

**Download:** the latest build is on the [Releases page](https://github.com/luccawulf/RefractorForge/releases).
**Read next:** [USER_GUIDE.md](USER_GUIDE.md) - every window, tool and key, with what each setting really does in
the game.

---

## Contents

- [What it does](#what-it-does)
- [New in v0.34.0](#new-in-v0340)
- [Getting started](#getting-started)
- [System requirements](#system-requirements)
- [Command-line tools](#command-line-tools)
- [Building from source](#building-from-source)
- [Project layout](#project-layout)
- [Documentation](#documentation)
- [How it was made, and how it is checked](#how-it-was-made-and-how-it-is-checked)
- [License](#license)
- [Acknowledgments](#acknowledgments)

---

## What it does

### Editing a level

- **Real-time 3D editor** - terrain, the game's own StandardMesh / TreeMesh geometry with its textures and render
  states, water, skybox, fog, animated clouds and a free-fly camera.
- **Objects** - place, move, rotate, scale, duplicate and delete, multi-select, groups, prefab stamps, snapping, and
  a double-click 3D model viewer. Saving is lossless: objects you did not touch stay byte for byte as they were.
- **Gameplay for every game mode** - control-point flags, vehicle spawns and soldier spawns with full Battlecraft-style
  dialogs (double-click a marker), including the BF1942 control-point fields; Conquest, CTF, TDM, Single Player and
  Co-op; a check, and a one-click fix, for ships and carriers whose built-in spawns belong to the other team.
- **Terrain and painting** - heightmap sculpt and smooth, gameplay-material painting, surface texture painting with a
  texture library, copy and paste of ground, undergrowth and overgrowth, a spline **road tool**, and AI pathfinding
  ("search map") painting and generation, on the ground or on a level plane for bridges, ships and platforms.
- **Battlefield Vietnam growth, exactly** - overgrowth trees and undergrowth placed by the game's own algorithm,
  reversed from `BfVietnam.exe` and matching a capture of the running game tree for tree (41,559 of 41,559 positions).
- **Combat area and out of bounds** - the combat rectangle, and the engine's second rule (material 7,
  `deathMaterial`, kills even inside it), with a repaint tool for content laid across it.
- **Collision and AI meshes** - see an object's COL01 / COL02 collision meshes, and which objects carry an AI mesh.
- **Tunnels (BFV 1.2)** - the tunnel system: entry points, tunnel water, underground objects and maps.
- **Free models** - search Poly Haven and Poly Pizza inside the editor and import a model straight into the map
  (native glTF reader, no Blender needed); the credit each licence asks for is written into the map.
- **Decals, sounds and video** - picture decals, imported MP3/WAV sounds with their rings previewed as you fly through
  them, and `.bik` playback (with FFmpeg).

### Lighting

- **Realistic lighting** (both games) - describe the light as a sun, a sky and your placed lamps; the editor
  ray-traces it, with bounces, and solves it into what the game draws with: the ground tiles in colour, every
  object's lightmap, and the level's four light colours, fitted to the engine's own formula (read from its shaders
  and exe - see [docs/Realistic_Lighting.md](docs/Realistic_Lighting.md)).
- **Four quality tiers** - Draft, Good, High and Ultra. Ultra traces twice High's rays, a third bounce and 4 x 4
  samples a texel: smoother soft light, the same sharpness (sharpness comes from lightmap resolution, not rays).
- **GPU baking** - on a card with hardware ray tracing (RTX / RX 6000 class) the bake traces on Vulkan ray queries,
  checked against the CPU tracer on every bake (they agree to 0.00 % on sun shadows, 0.02 % on soft light). A full
  High bake of a large level went from 45 minutes to about 5.
- **Live traced view** - the traced light in the viewport while you work: Vulkan hardware ray tracing where the card
  has it (an RTX 4060 traces a 4K view of a 900,000-triangle level at 32-100 fps), an OpenGL compute kernel
  otherwise.
- **Lamps** - placed point and spot lights with presets, one-click lights at every bulb modelled into an object (the
  BFV sewer's 48 fittings), coordinate fields, a lamp-bounce slider, glows, and underground lights.
- **Lightmap-only objects** - converted copies of objects that make the game draw texture x lightmap on every face, so
  lamp colour, interiors and ceilings come through as baked.
- **A lightmap budget per level** - 24-bit colour lightmaps are big; the budget halves the largest maps until the
  level fits the game's memory, and is saved with the level's lights.
- **Light volumes** (BFV) - shaped fog, darkness and lamp shafts as a lattice of nearly transparent planes.
- **Classic bakes** - terrain sun shadows (`LightmapShadowBits.lsb`, byte-exact), per-object lightmaps, ground
  lighting, minimap generation.
- Everything lighting - presets, lamps, fog, preview, both kinds of bake and the game's own colours - is in one
  **Lighting** window with a reset to the level's saved state.

### Files, sharing and automation

- **The game's formats** - `.rfa` archives read and write (LZO1X, archives over 2 GB, byte-exact round trips),
  `.con` scripts, StandardMesh, heightmaps, material and growth maps, lightmaps (8-bit, 24-bit, `.lsb`), DDS/TGA.
- **New maps, copies and patches** - new-map creation, **Copy Level To** (a level under a new name with every path
  re-pointed), save-as-patch `.rfa`, `.obj` and glTF import, TGA to DDS conversion, map validation.
- **Collaboration** - real-time multi-user editing, and offline map sync with a three-way merge through a relay
  server ([docs/RelayServer.md](docs/RelayServer.md)).
- **AI assistant bridge** - an MCP server that lets an AI assistant edit the map live in the running editor
  ([docs/MCP_SERVER.md](docs/MCP_SERVER.md)).

---

## New in v0.34.0

- **Colour lightmaps keep the lamp's colour.** Over-bright light is scaled as a whole (orange stays orange instead of
  clipping to red, yellow or white), and the bake's smoothing treats red, green and blue together, so shadow edges no
  longer grow green or magenta fringes.
- **Splitting a big object for sharper lightmaps.** One mesh gets one lightmap of at most 1024 x 1024. The new mesh
  splitter cuts a big interior into pieces, each with its own unwrap and its own map, and keeps the original
  template, collision and anything bound to it. The BFV sewer went from 2.7 to 8-18 texels a metre with 32 pieces;
  its stairs stopped coming out in random stripes. *Make lightmap-ready* keeps a split object split.
- **Lamp glass that glows.** A glow object built from a lamp's own glass faces, in the light's colour, placed on
  every lamp of that type - the street lamps' lenses and the sewer's caged globes on al_vietnas.
- **Ultra quality** for the traced bake, and a measured answer to what it buys (smoother, not sharper).
- **The traced scene is what the viewport draws.** Bakes, the traced view and sun shadows took only the first mesh
  of a multi-part object; now every child mesh blocks and receives light. Bakes of objects with child meshes (the
  split sewer, lamp fittings) were letting light through walls before this.
- **Lightmaps in the viewport** - each child mesh of an object shows its own lightmap, also straight after a bake.
- **Lamps** - one-click lights at the bulbs modelled into an object, placed 15 cm out from the wall; coordinate
  fields; a lamp-bounce slider; a GPU gather pass for the bake.
- **Appearance** - the self-illumination of an object shown live in the viewport, with *Apply and save*.
- **Memory** - a per-level lightmap budget, and `tools/bfv_mem4gb` (see below) for Battlefield Vietnam's 2 GB crash.
- **Ground bakes** start from the level's kept original ground even when its size changed, so repeated bakes never
  stack, and lightmap-ready runs no longer drop copies they cannot rebuild.

Full notes are on the release page.

---

## Getting started

1. Download the zip from the [Releases page](https://github.com/luccawulf/RefractorForge/releases) and unpack it
   anywhere. Run `RefractorForge.exe` - nothing to install.
2. **File > Open Level / .rfa** and pick a level folder or a level `.rfa` from your game's `Mods\<mod>\archives\...`
   folder (or **File > Open Mod**). The editor finds the game's meshes and textures from there.
3. Fly with the right mouse button held and WASD; select with a click; the six mapper tabs along the ribbon (F1-F6)
   switch between terrain, material, object, surface, growth and AI-path editing.
4. **File > Save** writes the level back (into its `.rfa` if you opened one). Then load the map in the game.

[USER_GUIDE.md](USER_GUIDE.md) walks through everything, and **Help > User Guide** shows it inside the editor.

> **Game content is not included** in this repository or the download (it is copyrighted). RefractorForge reads the
> assets from your own installed copy of Battlefield 1942 or Battlefield Vietnam. Bink video playback (`.bik`)
> additionally needs FFmpeg, which you supply.

## System requirements

- Windows 10 or 11, 64-bit.
- A graphics card with OpenGL 3.3 or newer (4.3 for the OpenGL traced view and GPU lightmap kernel).
- Optional: a card with hardware ray tracing (NVIDIA RTX, AMD RX 6000 or newer) and a current driver, for the
  Vulkan traced view and GPU baking. Without one both fall back to the CPU and an OpenGL compute kernel.
- An installed Battlefield 1942 and/or Battlefield Vietnam.

---

## Command-line tools

These live in `tools/` and work on a level archive directly. Close the editor and the game first: they rewrite the
archive, after making a dated backup beside it.

**`tools/lightcal`** - inspection and lighting surgery (`dotnet run --project tools/lightcal -c Release -- <command>`).
A few of its commands:

| Command | What it does |
|---|---|
| `lmstat <level.rfa> <name>` | decode an object lightmap as the game does and report its range |
| `lmfaces <level.rfa> <mesh> <map.tga>` | what a lightmap holds on the mesh's ceilings, floors and walls |
| `stairs <level.rfa> <mesh> <map.tga>` | find flights of stairs and how many texels each tread gets |
| `split <level.rfa> <mesh> <pieces> <out>` | cut a mesh into pieces with their own unwraps, checked triangle by triangle |
| `applysplit ...` | record a split in the lightmap-ready copies' scripts |
| `fitglow <level.rfa> <lamp template> <lamp mesh> <texture.png> <r> <g> <b> <out>` | a glow made from the lamp's glass, placed on every lamp |
| `lampblock <level.rfa> <mesh> <x y z yaw> <lights.json>` | how enclosed each placed lamp is by a fitting mesh |
| `put <level.rfa> <path>=<file> ... --write` / `drop <level.rfa> <regex> --write` | replace, add or remove archive entries |

**`tools/bfv_mem4gb/patch_mem4gb.py`** - an exe-only patch for Battlefield Vietnam 1.21's crash when a level's
textures and lightmaps push the game past 2 GB. The game is already large-address-aware and had memory left above
2 GB; the effect code linked into the exe mistakes anything placed up there. The patch places large reservations from
the top of memory down while keeping the exe's own heap (and the effect data) low. Needs Python with `pefile`,
`keystone-engine` and `capstone`:

```
python tools/bfv_mem4gb/patch_mem4gb.py "<game>\BfVietnam.exe" --write    # backup: BfVietnam.exe.before_mem4gb
python tools/bfv_mem4gb/patch_mem4gb.py "<game>\BfVietnam.exe" --undo
```

It is a patch to a game executable: keep the backup, and use it only on your own copy.

---

## Building from source

Requires the **.NET 10 SDK** on Windows.

```
dotnet build -c Release                                    # the whole solution
dotnet run --project src/RefractorForge.Viewer -c Release  # launch the editor
dotnet test src/RefractorForge.Tests -c Release            # the test suite (1,639 tests)
```

- The Vulkan shaders (`src/RefractorForge.VkTrace/Shaders/*.comp`) are checked in compiled (`*.spv`), so a build
  needs no Vulkan SDK. After changing one, run `tools/compile-vktrace.ps1` (needs the SDK's `glslangValidator`).
- `tools/pack-beta.ps1 -Version vX.Y.Z-beta` builds the self-contained release zip into `dist/`.
- [docs/BUILD_AND_RUN.md](docs/BUILD_AND_RUN.md) covers offline builds, the relay server and collaboration sessions.

## Project layout

| Project | What it is |
|---|---|
| `src/RefractorForge.Formats` | the game's file formats: RFA (LZO1X), `.con` read/write, StandardMesh, terrain, lightmaps, the mesh splitter and lightmap unwrapper, editing and undo. No external dependencies. |
| `src/RefractorForge.Render` | engine-independent rendering and lighting: mesh and texture libraries, the ray tracer and bakes, the game's light formulas, minimap, shadows. |
| `src/RefractorForge.VkTrace` | Vulkan hardware ray tracing: the live traced view and the GPU bake gather. |
| `src/RefractorForge.Viewer` | the editor (Silk.NET OpenGL, a WinForms host, Dear ImGui). |
| `src/RefractorForge.Collab` | multi-user editing and the relay protocol. |
| `src/RefractorForge.Server` | the relay server for collaboration and map sync. |
| `src/RefractorForge.Mcp` | the MCP server for AI assistants. |
| `src/RefractorBridge` | research into porting BF1942 content to Battlefield Vietnam. |
| `src/RefractorForge.Tests` | the test suite. |
| `tools/` | command-line tools (above), packaging and relay deployment. |
| `docs/` | reverse-engineered format notes and design documents. |

## Documentation

- **[USER_GUIDE.md](USER_GUIDE.md)** - every control and feature.
- **[docs/Realistic_Lighting.md](docs/Realistic_Lighting.md)** - how the traced light is solved into the game's lighting.
- **[docs/MCP_SERVER.md](docs/MCP_SERVER.md)** - editing maps with an AI assistant.
- **[docs/RelayServer.md](docs/RelayServer.md)** - the relay server for collaboration and map sync.
- Reverse-engineered file formats and engine behaviour, for contributors:
  [validated format facts](docs/Validated_Format_Facts.md),
  [RFA archives](docs/RFA_Format_Notes.md),
  [StandardMesh collision](docs/SM_Collision_RE.md),
  [skeletal animation](docs/Skeletal_Animation_Format.md),
  [BFV growth placement](docs/BFV_Growth_Placement.md) ([overgrowth](docs/BFV_Overgrowth_RE.md),
  [undergrowth](docs/BFV_Undergrowth_RE.md)),
  [the BFV tunnel system](docs/BFV_Tunnel_System.md),
  [vehicle spawn teams](docs/Vehicle_Spawn_Teams.md),
  [copying and renaming a level](docs/Level_Copy.md),
  [the 3ds Max toolkit's conventions](docs/Max_Toolkit_Conventions.md),
  [dedicated-server debugging](docs/Dedicated_Server_Debugging.md),
  [a survey of 325 levels](docs/Map_Corpus.md).

## How it was made, and how it is checked

The game's formats and rules were worked out from the files and the executables, not guessed: lighting formulas read
from the shaders and the exe and then measured in the game on calibration levels, growth placement reversed
instruction by instruction, archive and lightmap formats round-tripped byte for byte. The test suite holds those
facts down, and changes that touch the game are checked headlessly against the game's own dedicated server before
anyone loads them. What has and has not been confirmed in the running game is stated in the release notes.

## License

Licensed under the **GNU General Public License v3.0** - see [LICENSE](LICENSE).
Copyright © 2026 Lucas Ludwiczak.

## Acknowledgments

Created by **Lucas Ludwiczak**, an experienced BF1942/BFV modder, with substantial engineering assistance from
**Claude (Anthropic)** - design direction, file-format reverse-engineering, testing, and the in-game validation that
made it work were the author's.

Built on the open-source [Silk.NET](https://github.com/dotnet/Silk.NET),
[ImGui.NET](https://github.com/ImGuiNET/ImGui.NET) and [NAudio](https://github.com/naudio/NAudio) (all MIT-licensed).
Battlefield 1942 and Battlefield Vietnam are trademarks of their respective owners; this project is an independent,
unofficial tool and is not affiliated with or endorsed by them.
