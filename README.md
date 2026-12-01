# SaveCloud

Keeps your PC game saves in sync across computers through your own server, like Steam Cloud but for any game.

- **No setup per PC.** Install, and it finds your server through Tailscale and signs in with your Tailscale
  account. No addresses, passwords or keys.
- **Finds games automatically** using the [Ludusavi manifest](https://github.com/mtkennerly/ludusavi-manifest)
  (save locations for ~22,000 Windows games, sourced from PCGamingWiki), launcher records, installed programs,
  shortcuts, and a search of every drive for folders with a game engine or store SDK inside.
- **Works out save folders by itself** for games the manifest doesn't cover: Unity (`AppData\LocalLow\<studio>\<game>`),
  Unreal (`AppData\Local\<project>\Saved\SaveGames`), RPG Maker and Ren'Py save folders, folders named after the
  game in Documents / My Games / Saved Games / AppData, save folders inside the game folder, and Steam emulator
  folders. A folder found on one PC is used by every PC that has the game. "Wrong save folder" on a game's menu
  undoes it.
- **Updates itself** from this repository's releases (every push to `master` publishes one), never while a game
  is running. Can be turned off in Settings.
- **At sign-in** it downloads saves that another PC uploaded since last time. Unchanged games aren't downloaded again.
- **When a game closes** it uploads that game's saves. A background check every 5 minutes catches games it
  couldn't track.
- **Never silently overwrites.** If a game was played on two PCs since the last sync, you pick which save to keep.
  Local files are zipped to `%LocalAppData%\SaveCloud\Backups` before anything is replaced, and the server keeps
  the last 10 versions of every game.
- **Portable paths.** Saves restore correctly on a PC with a different username, a OneDrive Documents folder, or
  the game on another drive.

## Using it

1. Install [Tailscale](https://tailscale.com/download/windows) and sign in with an account that can see the server.
2. Download **SaveCloudSetup.exe** from the
   [latest release](https://github.com/hanzulika/CloudGameSaves/releases/latest) and run it (no admin needed).
3. That's it. If the window says *Waiting for approval*, send the login it shows to the server owner.

Start with the PC that has your **newest** saves. On other PCs, games whose saves differ show up once as
"Choose a save".

SaveCloud starts with Windows and lives in the system tray. Closing the window keeps it syncing.

## Server

A small Python service on a Proxmox container, reachable only over Tailscale: see
[server/DEPLOY.md](server/DEPLOY.md) (and [docs/SERVER_SETUP.md](docs/SERVER_SETUP.md) for the container itself).
Access is controlled by an allowlist of Tailscale logins. Saves are currently **shared by everyone on the
allowlist** (`--mode shared`); `--mode per-user` gives each login its own.

## Known limits

- **Registry saves** (including Unity games that only use PlayerPrefs) and **Xbox/Game Pass (UWP) games** aren't synced.
- Unknown games with no engine/SDK footprint, and games that save to a folder with an unrelated name, still need
  "Choose save folder" once. Other PCs with the game then use the same folder, unless it's outside the usual
  per-user save locations (another drive, for example).
- Updates trust whoever can publish releases on this GitHub repository: protect that account with 2FA.
- **Steam Cloud games installed through Steam are skipped by default** so the two systems don't fight. This can
  be changed in Settings.
- **Settings files (graphics, keybinds) aren't synced by default**, since they're usually PC-specific.
- **Shared mode:** if two people play the same game, their saves collide. It's flagged as a choice, never
  silently merged.
- **Starting a game before the sign-in sync finishes** may load the older save; the next upload then becomes a
  choice instead of overwriting.
- The window needs the WebView2 runtime (built into Windows 11 and current Windows 10). Syncing works without it.

## Development

```bash
dotnet test SaveCloud.Tests                      # .NET 8, any OS; includes end-to-end tests against the Python server
python3 -m unittest discover -s server/tests     # server tests
dotnet build SaveCloud/SaveCloud.csproj -c Release
```

The UI is plain HTML/CSS/JS in `SaveCloud/web/`. Open `index.html` in a browser to see it with sample data
(`?state=notAuthorized`, `?state=tailscaleMissing`, … for the setup screens).

CI builds and tests on Windows, builds the installer, and publishes a release for every push to `master`.

```
SaveCloud/Core/      platform-independent logic (manifest, scanning, sync, server client), unit-tested
SaveCloud/Platform/  Windows specifics: known folders, game libraries, Tailscale, process monitor, startup
SaveCloud/UI/        tray app, WebView2 window;  SaveCloud/web/  the HTML interface
server/              the Python server, systemd unit, installer, tests
installer/           Inno Setup script for SaveCloudSetup.exe
```
