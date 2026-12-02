# Collaboration moderation - Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin key on the relay (RF_ADMIN_KEY); kick, ban (by address), restrict four categories; enforced by the
relay; an Admin panel in the editor.

**Architecture:** One relay-wide `Collab/Moderation.cs` shared by every map, plugged into `TcpRelayHost.Converse`
(the one place every client line passes): ban check at accept, `Connected/Disconnected`, moderation lines consumed,
restricted OPs / map uploads refused with DENIED. New protocol lines in `Protocol.cs`. Editor: `CollabDrain` handles
ADMINOK/ADMINNO/PERMS/DENIED/MOD*; Collab > Admin... window; local guards at the bake / mapper / upload entry points.

**Tech Stack:** C#, existing line protocol over TCP, xUnit over real sockets (target clients bound to 127.0.0.2 so a
ban by address does not hit the admin).

**Spec:** `docs/superpowers/specs/2026-12-02-collab-moderation-design.md`

## Global Constraints

- No RF_ADMIN_KEY -> no admin possible and behaviour identical to today (an ADMIN line gets ADMINNO).
- The key is never on a command line, never logged, never printed. Five wrong tries close that connection.
- A rejected admin key is ADMINNO, never ERROR (the editor treats ERROR as a dropped connection).
- Categories: lighting = LIGHT, LIGHTRIG, LIGHTBAKE, FILE under objectlightmaps/ or *.lsb or "lightmap" in the path;
  terrain = TERRAIN, ATLAS, MATERIAL, OVERGROWTH, WATER; objects = ADD, DEL, MOVE, ROT, SCALE, TPL, GAMEPLAY, OBJMESH,
  ANNOT; files = LVLFILE, other FILE, BASEPUT/BASEDATA/BASEDONE (map upload).
- Restrictions persist for the relay's lifetime keyed by name + address; bans by address; both lifted by an admin.
- Old editors / relays ignore the new lines. No commits; no deploy without the user's go-ahead.

## Review Focus

1. A non-admin sending KICK/BAN/RESTRICT -> nothing happens to anyone.
2. An admin banning someone who shares the admin's own address -> refused (would lock the admin out).
3. A restricted op must not reach the relay's document or other peers, and must not advance the sequence.
4. Multi-map relay: kick/ban/restrict across maps (admin on map A acts on a user on map B).
5. A kicked user reconnecting is not mistaken for a banned one; a restriction survives their reconnect.

### Task M1: Protocol + Moderation core
**Files:** `Collab/Protocol.cs`, `Collab/Moderation.cs`; tests `ModerationTests.cs`.
**Produces:** `[Flags] enum Restriction { None, Lighting, Terrain, Objects, LevelFiles }`, `Moderation(string? adminKey)`,
`Moderation.CategoryOf(string payload) -> Restriction`, `RestrictionText.ToWire/Parse`; messages ADMIN, ADMINOK,
ADMINNO, KICK, BAN, UNBAN, RESTRICT, PERMS, DENIED, MODLIST, MODUSER, MODBAN, MODEND.
- [ ] Tests: category verb by verb; wire round trip of every new message.
### Task M2: Relay enforcement over TCP
**Files:** `Collab/TcpTransport.cs`, `Collab/RelayServer.cs` (Kick reason), `Collab/RelayHost.cs` (RF_ADMIN_KEY).
- [ ] Tests (real TCP, single- and multi-map): the five Review Focus items + no-key, right/wrong key, 5 tries,
  kick + rejoin, ban + unban, restricted op dropped with DENIED and not seen by others while allowed ops flow, PERMS
  delivered, restriction survives reconnect.
### Task M3: Editor
**Files:** `Viewer/CollabSession.cs` (send a line), `Program.cs`, `ja.json`.
- [ ] CollabDrain cases; Admin window; restriction banner + DENIED toast; guards at bake / mapper / upload / object edits.
- [ ] Build 0 errors; full suite; live check with a local relay (RF_ADMIN_KEY set) + scripted peer, screenshots.
