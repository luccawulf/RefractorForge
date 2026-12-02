# Collaboration moderation - design

Date: 2026-12-02. Size: a project (relay protocol + relay enforcement + editor panel).

## Why

When the user works on a map online with others, they want to be able to remove someone, or stop them doing things
that belong at the end of a map's life (baking lightmaps) - without changing anything for anyone by default.

## Goals

- **Everyone has full permissions by default.** With no admin key set on the relay, nothing changes at all.
- **Admin key set on the server** (user's decision): the relay reads `RF_ADMIN_KEY` from its environment (the service
  unit, like `RF_PASS`; never on the command line, never logged). Whoever enters it is admin for that connection.
- **Kick** disconnects someone; they may rejoin. **Ban** disconnects them and refuses their address until an admin
  lifts it or the relay restarts (user's decision: both, separately).
- **Restrict** someone from any of four categories (user's decision: all four):
  - **Lighting and lightmaps:** LIGHT, LIGHTRIG, LIGHTBAKE, and the files a bake writes (object lightmaps, `.lsb`,
    lightmapped ground tiles).
  - **Terrain and painting:** TERRAIN, ATLAS, MATERIAL, OVERGROWTH, WATER.
  - **Objects and gameplay:** ADD, DEL, MOVE, ROT, SCALE, TPL, GAMEPLAY, OBJMESH, ANNOT.
  - **Level files and map upload:** LVLFILE, other FILE ops, and uploading a whole map / "Upload my changes".

## How it works

- **The relay enforces.** A restricted user's op in a blocked category is dropped and answered `DENIED <category>`;
  the editor's own greying-out is a convenience, never the protection.
- **Protocol (new lines; older editors and relays ignore them):** client `ADMIN <key>` -> `ADMINOK` or an error
  (five wrong tries end the connection). Admin: `KICK <client>`, `BAN <client>`, `UNBAN <address>`,
  `RESTRICT <client> <categories>`. Relay to everyone: `PERMS <client> <categories>`, so each editor can grey out
  what its user may not do and show why.
- **Restrictions survive a reconnect** for the relay's lifetime, keyed by name + address, so disconnecting does not
  clear them. Bans are by address. Both are cleared by an admin or a relay restart.
- **Multi-map relay:** admin, kick, ban and restrictions apply to the whole relay, all maps.
- **Editor:** Collab > **Admin...** opens a panel. Until unlocked it asks for the admin key (typed, not remembered);
  then it lists everyone connected (name, address, map) with **Kick**, **Ban** and four category checkboxes, plus a
  banned list with **Unban**. A restricted user sees the blocked tools greyed with "Restricted by an admin", and a
  toast if a change was refused.

## Non-goals / anti-goals

- No accounts or identities: names are self-chosen, so a determined user can rename; the address ban is the
  backstop. Fine for a hobby server; stated plainly in the panel's help text.
- No persistence of bans across relay restarts.
- Anti-goal: anything that changes behaviour for anyone when no admin key is configured.

## Decisions made by me (the user can override)

- The admin key is typed in the Admin panel after connecting, not stored in `prefs.json` (it can kick and ban).
- ANNOT (map notes) counts as Objects and gameplay.
- Five wrong admin-key tries close that connection.

## Deployment

A relay binary update (same swap script as before) plus `Environment=RF_ADMIN_KEY=...` in the unit (mode 600). The
key is generated on the server and read by the user with an ssh command they run themselves, as with the join
password - never printed in chat. Deployed only after the user says go.

## Verification

Relay tests over real TCP (like `RelayConnectionResetTests`): no key -> no admin and no change in behaviour; right /
wrong key; a non-admin cannot kick, ban or restrict; kick disconnects and allows rejoin; ban refuses the address
until unbanned; a restricted op is dropped with DENIED while others still flow; PERMS reach everyone; a restriction
survives reconnect. Category mapping unit-tested verb by verb. Then the editor against a local relay with scripted
peers, checked by screenshot.
