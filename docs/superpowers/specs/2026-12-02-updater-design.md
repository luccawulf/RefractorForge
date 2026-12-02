# In-editor updater - design

Date: 2026-12-02. Size: a project (editor + release tooling + files on the server).

## Why

So a mapper's RefractorForge (the user's own spare PC first) can learn about a new release from the user's server and
install it, instead of the user downloading and unzipping each zip by hand.

## Goals

- **A switch in the main menu, off by default:** Help > **Check for updates on start** (remembered in `prefs.json`).
  While it is off the editor never contacts the update server on its own.
- When on, at startup the editor asks the server in the background whether a newer version exists; if one does, a
  small notice offers **Download**. After download and verification it offers **Restart to update**.
- Help > **Check for updates now** does the same once, on demand, whether or not the switch is on.

## Decisions made by the user (2026-12-02)

- **Source: the user's server, via nginx** (already serving HTTPS on 443 with a Let's Encrypt certificate for the IP).
- **Signed:** every release is signed with a private key that never leaves the user's PC; the editor has the public
  key built in and refuses anything else (same model as the DataField Vietnam updates).
- **Install on restart:** swap in the new files, keep prefs, keep the old version as a backup, relaunch.

## How it works

- **On the server:** `https://188.245.154.232/refractorforge/updates/` holds `latest.json`, `latest.json.sig` and the
  release zip, in a folder of their own mapped by one nginx rule (`location ^~ /refractorforge/updates/`).
- **`latest.json`:** `{ "version": "v0.36.0-beta", "zip": "<file name>", "size": <bytes>, "sha256": "<hex>",
  "notes": "<one paragraph>" }`. **`latest.json.sig`:** base64 ECDSA P-256 / SHA-256 signature over the exact bytes of
  `latest.json`. The zip is trusted only through the signed size + SHA-256.
- **The editor's own version** is stamped by `tools/pack-beta.ps1` (`-p:InformationalVersion=<tag>`). A build without
  a stamp (a developer build) reports `dev` and never offers an update.
- **Download** to `%LOCALAPPDATA%\RefractorForge\updates\<version>\`; size, SHA-256 and signature are checked before
  anything is unpacked; a mismatch deletes the download and says so.
- **Install:** the zip is unpacked to a staging folder; *Restart to update* starts the NEW exe from staging with
  `--apply-update "<install dir>" <old pid>`. It waits for the old editor to exit, moves each file the update
  replaces into `<install dir>\_previous\` (only the most recent previous version is kept), copies the new files
  in, and launches the installed editor. Any failure puts `_previous` back and launches the old version.
  Files the release does not ship (a mapper's own textures, brushes) are never touched. Prefs, language and recent
  files live in `%APPDATA%` and are untouched.
- **Release side:** `tools/publish-update.ps1 -Version <tag>` writes `latest.json` for the zip `pack-beta.ps1` made,
  signs it with the key at `%USERPROFILE%\.refractorforge\update-signing-key.pem` (created once by
  `-NewKey`; never in the repo), and uploads the three files over ssh. Publishing is the user's
  call each time.

## Non-goals / anti-goals

- No background re-checking while the editor runs; no silent install - the user clicks both Download and Restart.
- No update channel for the relay server or the Linux tarball (those stay manual).
- Anti-goal: any path by which a file not signed by the user's key gets executed.

## Decisions made by me (the user can override)

- The switch lives in **Help**; *Check for updates now* works even with the switch off (it is an explicit request).
- The private key's location and the `-NewKey` step above; the public key is a constant in the editor source.
- One previous version kept in `_previous`.

## Verification

Unit tests: version compare (`v0.35.0-beta` < `v0.36.0-beta`, `dev` never updates), manifest parse, signature
good / bad / tampered byte / wrong key, and the apply step's file plan in temp folders (including failure ->
rollback). End to end: a local HTTP server serving a test-key-signed release to a build carrying the test public
key, then a real install into a throwaway install folder. Nothing goes to the VPS until the user approves it.
