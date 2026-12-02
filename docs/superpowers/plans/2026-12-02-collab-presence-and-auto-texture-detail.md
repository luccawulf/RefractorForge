# Collaboration presence + automatic texture detail - Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bigger peer name labels, a camera/view-cone peer marker that becomes a badge when far, edge arrows,
selection brackets, peers on the minimap, a toggleable change-notification feed, and object texture detail chosen
from installed RAM.

**Architecture:** Pure, unit-tested helpers in their own Viewer files (`TextureDetailAuto`, `ChangeFeed`,
`PeerVisuals`) and one Render mesh (`MarkerMeshes.PeerCamera`); `Program.cs` only wires them into the existing
startup, Environment panel, CollabDrain, BuildUi overlay, 3D presence pass and minimap. `BuildUi()` runs BEFORE
the 3D pass in `OnRender` (Program.cs:10285), so the 2D overlay decides badge-vs-camera per peer and the 3D pass
reads that decision in the same frame.

**Tech Stack:** C# / .NET, Silk.NET OpenGL 3.3, ImGui.NET, xUnit (`src/RefractorForge.Tests` references the Viewer).

**Spec:** `docs/superpowers/specs/2026-12-02-collab-presence-and-auto-texture-detail-design.md`

## Global Constraints

- RAM tiers: <= 8 GB -> 512; > 8 GB and <= 16 GB -> 1024; > 16 GB -> 0 (Full). GB = 2^30 bytes of *installed* RAM.
- Saved prefs: `ObjectTextureAuto` missing -> Auto iff saved `ObjectTextureCap` is 0. `ChangeNotifications` default on.
- No relay, protocol or presence-message change.
- Program.cs: new top-level locals declared in the pre-load declaration block (CS0841); no shadowing (CS0136).
- UI strings through `Loc.T` / `Loc.TL`; Japanese appended to `Assets/lang/ja.json` as text. ASCII in ImGui literals.
- Never call `ImGui.Combo/InputText/...` directly (use the `Cbo/CboZ/...` wrappers).
- Commit only when the user asks (user rule): the plan's commit steps are skipped.

## Review Focus

1. A peer that has never sent PRESENCE but sends OPs (name unknown) -> notifications say "Someone", never crash.
2. A peer behind the camera -> an edge arrow on the correct side (projection with w < 0 flips; handle it).
3. A peer whose selected object id no longer exists (deleted) -> no brackets, no exception.
4. Peers leaving and rejoining -> colours never collide among present peers and stay stable while present.
5. A drag that streams 60 MOVEs/s of one object for 5 s -> exactly one feed line, "moved an object".

---

### Task 1: Texture detail from installed RAM

**Files:** Create `src/RefractorForge.Viewer/TextureDetailAuto.cs`; modify `src/RefractorForge.Viewer/AppPrefs.cs`,
`Program.cs:2582` (startup) and `Program.cs:16840-16848` (combo); test `src/RefractorForge.Tests/TextureDetailAutoTests.cs`.

**Produces:** `TextureDetailAuto.CapForRam(long bytes) -> int`, `TextureDetailAuto.InstalledRamBytes() -> long`,
`AppPrefs.ObjectTextureAuto`, `AppPrefs.ChangeNotifications`, `AppPrefs.AutoFromSaved(bool? savedAuto, int? savedCap) -> bool`.

- [ ] Tests: `CapForRam` at 4, 8 -> 512; 8 GiB + 1 byte, 12, 16 -> 1024; 16 GiB + 1 MiB, 32, 64 -> 0.
  `AutoFromSaved(null, null)`, `(null, 0)` -> true; `(null, 1024)` -> false; `(false, 0)` -> false; `(true, 512)` -> true.
- [ ] Implement. `InstalledRamBytes`: `GetPhysicallyInstalledSystemMemory` (KB) else
  `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` rounded UP to a whole GiB.
- [ ] Startup: `GlObjects.MaxObjectTexture = AppPrefs.ObjectTextureAuto ? CapForRam(ram) : AppPrefs.ObjectTextureCap;`
  log `Object texture detail: Auto (N GB RAM) -> Full|1024|512` or `... set by hand: X`.
- [ ] Combo gets a first entry `Auto (N GB RAM: X)`; picking it sets Auto on; picking a size sets Auto off.
- [ ] Run tests: PASS.

### Task 2: Peer camera mesh

**Files:** Modify `src/RefractorForge.Render/MarkerMeshes.cs`; test `src/RefractorForge.Tests/MarkerMeshTests.cs`.

**Produces:** `MarkerMeshes.PeerCamera() -> (float[] Verts, uint[] Indices)` - body box x +-0.5, y +-0.35,
z -0.6..0.25 plus an octagonal lens z 0.25..0.55, facing +Z, built with `Extrude`.

- [ ] Test: positive `SignedVolume6`, every index in range, max |x| <= 0.6, lens is the +Z extreme.
- [ ] Implement; run: PASS.

### Task 3: PeerVisuals helpers

**Files:** Create `src/RefractorForge.Viewer/PeerVisuals.cs`; test `src/RefractorForge.Tests/PeerVisualsTests.cs`.

**Produces:**
- `Initials(string name) -> string` ("lucas" -> "LU", "John Smith" -> "JS", "  " -> "?").
- `UseBadge(float cameraPx, bool wasBadge) -> bool` (badge below 14 px; back to camera at 18 px or more).
- `EdgePoint(Vector4 clip, Vector2 min, Vector2 max, float inset, out Vector2 at, out float angle) -> bool`
  (true when the point is off screen or behind; `at` on the inset border, `angle` toward the point; behind = mirrored).
- `ScreenBounds(Matrix4x4 world, Vector3 bmin, Vector3 bmax, Matrix4x4 viewProj, Vector2 fb) -> (Vector2, Vector2)?`.
- `class ColorSlots { int SlotFor(string clientId, ICollection<string> present, int slots) }` (lowest free slot,
  sticky while present).

- [ ] Tests for each (Review Focus 2 and 4 included: behind-camera point lands on the opposite edge; leaving frees a
  slot; two present peers never share one).
- [ ] Implement; run: PASS.

### Task 4: ChangeFeed

**Files:** Create `src/RefractorForge.Viewer/ChangeFeed.cs`; test `src/RefractorForge.Tests/ChangeFeedTests.cs`.

**Produces:** `ChangeFeed.Note(string clientId, string who, uint color, string payload, Vector3? where, bool pending, double now)`,
`ChangeFeed.Visible(double now) -> IReadOnlyList<ChangeFeed.Entry>` (newest last, max 5, life 6 s),
`ChangeFeed.Text(Entry e) -> string`, `ChangeFeed.KindOf(string payload) -> string?`. Groups same client + kind within
3 s; object kinds count distinct ids; single ADD names its template.

- [ ] Tests: 300 MOVEs of one id -> one entry, "lucas moved an object"; MOVEs of 3 ids -> "moved 3 objects";
  two clients -> two entries; LIGHTBAKE -> nothing; ADD single -> "lucas placed M113"; TERRAIN -> "sculpted the terrain";
  pending -> text ends "(not in your copy yet - Download changes)"; entries older than 6 s gone; at most 5.
- [ ] Implement; run: PASS.

### Task 5: Wire into Program.cs

**Files:** `src/RefractorForge.Viewer/Program.cs`, `src/RefractorForge.Viewer/Assets/lang/ja.json`.

- [ ] Declarations (pre-load block near 2290): `peerSlots`, `peerBadge` (Dictionary<string,bool>), `changeFeed`,
  `peerCamVao/peerCamCount`, `coneProg` + uniform ids, `coneVao/coneVbo`; `PeerCol(string clientId)` local function.
- [ ] Shaders: `ConeFrag` (`uniform vec3 uColor; uniform float uAlpha;`) with `MarkerVert`.
- [ ] 3D pass (10750): camera mesh with `Scale * RotX(-pitch) * RotY(heading) * T`, translucent cone (alpha 0.18,
  depth test on, depth write off) + edge lines; skip both when `peerBadge[id]`; remove selection diamond + pointer.
- [ ] Overlay (20485): name pill (FontTitle, `Theme.S(20)`), badge (disc + initials + heading notch + dashed stalk to
  ground + pill), edge arrows, selection brackets (`ScreenBounds` of `LevelScene.MeshWorld(o)` with template bounds;
  24 px fallback). Replace `peerColors[i % n]` everywhere with `PeerCol`.
- [ ] Minimap (19831): peers' dot + heading line in `PeerCol`, tooltip with name within 6 px; own marker last.
- [ ] CollabDrain: `Note` for every OP from another client (before the not-in-step `continue`, pending = true there);
  `where` from the payload (ADD/MOVE) or the object's position (others).
- [ ] Feed window bottom-left (`##changefeed`, no decoration, no focus), click a line with a place flies there;
  Collab menu `Change notifications` checkbox -> `AppPrefs.ChangeNotifications` + `Save()`.
- [ ] ja.json strings; brace balance 0/0; `dotnet build -c Release` clean.

### Task 6: Verify

- [ ] `dotnet test` (full suite; ClipboardTests may fail environmentally as at v0.35).
- [ ] Local relay + two editors (`--relay` + two Viewer instances), screenshots: near camera + cone, far badge,
  off-screen arrow, selection brackets, minimap peers, a feed line after a move. Report what was and was not seen.
