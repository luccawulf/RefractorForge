# Collaboration presence + automatic texture detail - design

Date: 2026-12-02. Size: a small change (Viewer only; no relay or wire-format change).

## Why

Testing collaboration from a second PC showed that other users are hard to see and hard to read: name labels are
small plain text, and each user is a stretched diamond. Separately, a PC with little RAM should not have to know to
lower *Object texture detail* before a texture-heavy map will draw.

## Goals

1. **Bigger name labels.** The editor's 20 px semibold title font (scaled with the UI scale), centred above the user's
   marker on a dark rounded backing outlined in the user's colour, so it reads over bright terrain and sky.
2. **Object texture detail picks itself from installed RAM.** A new first entry, **Auto**, and the default:
   8 GB or less -> 512; more than 8 GB and up to 16 GB -> 1024; more than 16 GB -> Full (the map's own).
   The list shows what Auto chose, e.g. `Auto (32 GB RAM: Full)`, and the load log states it.
3. **New user marker (chosen: A + badge when far + Plus):**
   - **Near:** a small camera in the user's colour - body plus lens - turned by their heading and pitch, with a
     see-through view cone showing where they are looking. Screen-constant size, as the diamond is today. It
     replaces the diamond and the look-direction line.
   - **Far:** when the camera would be too small to read, it becomes a flat badge: a disc with their initials, a
     notch for the way they face, a dashed stalk down to the ground under them, and the name label beside it.
   - **Off screen:** an arrow at the edge of the viewport pointing toward them, in their colour, with initials.
   - **Their selection:** coloured corner brackets around the selected object's on-screen bounds with a small name
     tag, instead of a diamond floating above it.
4. **Other users on the minimap:** the same marker the minimap uses for you (dot + heading line), in each user's
   colour; hovering one shows their name. Yours stays yellow and is drawn on top.
5. **Change notifications (toggleable):** a feed in the bottom-left of the viewport, just above the status bar, that
   says when someone else changes the map - e.g. `lucas placed M113`, `lucas moved 3 objects`, `lucas sculpted the
   terrain`, `lucas changed the water`. Each line carries the user's colour dot, fades after a few seconds, and at
   most five show at once. A switch in the Collab menu, **Change notifications**, turns it on and off; it is
   remembered in `prefs.json` and is on by default.

## Non-goals / anti-goals

- No change to the relay, the presence message or the collab protocol: everything is drawn from what a peer already
  sends (camera position, heading, pitch, selection id, name).
- No real field of view per user (not sent); the cone is a fixed nominal shape.
- Not a failure mode to accept: a user's marker, label, minimap dot and brackets showing different colours.

## Constraints

- `Program.cs` is one top-level-statements file: new locals obey the CS0841/CS0136 rules in CLAUDE.md.
- ImGui text goes through the existing helpers; strings through `Loc.T`/`Loc.TL`, appended to `ja.json` as text.
- `prefs.json` written by older builds must keep loading.

## Approaches considered

- **A - camera with view cone** (chosen, near): shows what the user is looking at, including pitch.
- **B - avatar badge** (chosen, far only): always legible at any distance, but shows heading only.
- A alone was rejected: at several km a 3D camera is a speck; B alone was rejected: it cannot show pitch.
- Decided by the user 2026-12-02: "A with the badge when far, also include the Plus option", plus the minimap markers.

## Decisions made by me (the user can override)

- **RAM read:** `GetPhysicallyInstalledSystemMemory` (what is fitted, so a 16 GB PC is exactly 16, not the ~15.8 GB
  Windows reports); falls back to the GC's total-memory figure rounded up to whole GB.
- **12 GB** (between the user's tiers) -> 1024.
- **Existing prefs:** a saved 512/1024/2048 is an explicit choice and stays; a saved 0 (Full) cannot be told apart from
  the old default, so it becomes Auto. Choosing any fixed size switches Auto off; choosing Auto switches it back on.
- **Near/far switch:** by the camera's projected size on screen (badge below roughly 14 px), with a little hysteresis
  so it does not flicker at the boundary.
- **One colour helper** feeds every peer drawing, so marker, label, minimap and brackets always agree.
- Selection brackets use the template's mesh bounds (scaled and rotated with the object); an object with no bounds
  gets a small fixed-size bracket.
- **Notifications are grouped**, not one per message: a drag streams many MOVEs and a sculpt stroke many TERRAIN
  ops, so edits by the same user of the same kind within ~3 s fold into one line whose count updates ("moved 3
  objects" counts distinct objects). Object ops read ADD/DEL/MOVE/ROT/SCALE/TPL; world ops read TERRAIN, ATLAS,
  MATERIAL, GAMEPLAY, WATER, OVERGROWTH, LIGHT/LIGHTRIG, ANNOT, OBJMESH, LVLFILE/FILE. LIGHTBAKE stays silent (it is
  ignored on arrival). Your own edits echoed back by the relay never notify.
- **Click a notification to fly there** when the change has a place (object edits); world-wide ones have none.
- **While your copy is not in step with the server's map** (sync pending), the line still shows, ending "(not in your
  copy yet - Download changes)", since the edit is held back from your map until you download.
- The feed sits bottom-left so it never stacks with the existing toasts, which are bottom-centre.
- The AI bridge's edits notify like anyone else's, under the name it joins with.

## Left to the builder

Exact pixel sizes and alpha of the cone, badge and labels; geometry construction for the camera body; where the
RAM-tier function lives so it can be unit-tested.

## Verification

Build; unit tests for the RAM tiers (boundaries 8, 12, 16, 16.01, 32 GB), the prefs migration, and the
notification grouping and wording (a drag of one object = one line, a burst from two users = two lines, own echo =
none); the full test suite; then the editor against a local relay with two clients, checked by screenshots near, far, off-screen, with a
selection, and on the minimap.
