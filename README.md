# Floppy Arcade

**Insert a floppy. Play the game.**

Floppy Arcade is a free Windows game launcher for a USB floppy drive. Every game gets its own floppy disk. Push the disk into the drive and the game starts on your PC. Eject it and you are back at your library.

Website and docs: https://floppyarcade.example *(replace with your domain)*

## What it does

- A library of your games shown as a shelf of floppy disks, with cover art, favourites, tags, search and sorting.
- Starts the game when you insert its disk. Steam, Epic, GOG and plain `.exe` files all work.
- A game page with description, release date, genres and your Steam achievements.
- An achievement pop-up with a sound over your game when a Steam achievement unlocks.
- Play time and last played for each game.
- Couch mode: a fullscreen, controller-style view for the TV.
- A phone page on your home network to browse the library and start a game on the PC.
- Printable disk labels.
- Backup and restore of the whole library.
- Optional arcade mode: games only start when their own floppy is in the drive.

Nothing is sent anywhere unless you add a Steam or RAWG key. Then the app asks those services for game info and achievements, and nothing else.

## Requirements

- Windows 10 or 11. The app uses the .NET Framework that comes with Windows, so there is nothing to install.
- A USB floppy drive and 3.5 inch disks.

Floppy Arcade is Windows only.

## Quick start

1. Download the latest release from the **Releases** page and unzip it anywhere. *(Releases are coming soon. Until then, see "Build from source" below.)*
2. Run `FloppyArcade.exe`. Windows may warn that the app is from an unknown publisher because it is not code signed. Choose **More info**, then **Run anyway**.
3. Put a floppy in the drive. If your drive is not `A:`, change the drive letter in **Settings**.
4. Click **Add game**, pick the game's file or launcher link, and give it a title. Or use **Import games** to add your Steam, Epic and GOG games in one go.
5. In the game's window, click **Prepare floppy** to write the disk's ID to the floppy.
6. Eject the disk and insert it again. The game starts.

Each floppy holds one small marker file called `FLOPPY.ARC`, which contains an 8-character ID. The app matches that ID to a game in your library. The disk does not hold the game itself.

## Optional: game info and achievements

The app works without any keys. To get more info, open **Settings** and fill in:

| Setting | What it gives you | Where to get it |
|---|---|---|
| Steam Web API key | The full list of achievements for a game | https://steamcommunity.com/dev/apikey |
| Steam ID (17 digits) | Which achievements you have unlocked | Your Steam profile URL, or a lookup site such as steamid.io |
| RAWG API key | Descriptions for games that are not on Steam | https://rawg.io/apidocs |

Your Steam profile's **Game details** must be set to public for achievements to load. The keys are stored on your PC, encrypted for your Windows account.

## Keyboard shortcuts

| Key | Action |
|---|---|
| `Ctrl` + `Alt` + `F` | Turn the floppy drive check on or off (works from anywhere) |
| `F11` | Couch mode on or off |
| `M` | Sound on or off |
| `F` | Favourite the selected game |
| `S` | Change the sort order |
| `T` | Filter by tag |
| `Enter` | Open or play the selected game |
| `E` | Edit the game (on a game page) |
| `Esc` or `Backspace` | Back to the library |

## Phone companion

Turn on **Phone companion** in Settings. Settings then shows an address like `http://192.168.1.20:8765`. Open it on a phone on the same Wi-Fi to browse your library, see a game's achievements, and press **Play** to start a game on the PC.

- It is off by default.
- Only devices on your home network (and private ranges such as Tailscale) can connect.
- There is no password. While it is on, anyone on your network can browse the library and start games, so only use it on a network you trust.
- Windows will ask you to allow the app through the firewall the first time.

## Your data

Everything lives in `%AppData%\FloppyArcade`:

- `library.json` (and `library.json.bak`): your games and disks
- `art\`: cover images
- `steam.cfg`: your keys, encrypted for your Windows account
- `error.log`: problems the app ran into, useful when you report a bug

**Settings > Export library** saves the library and art to one backup file. **Restore from backup** brings it back.

## Build from source

You do not need Visual Studio. The app is a single C# file that Windows can compile itself.

1. Download or clone this repository.
2. Double-click `build.bat`.
3. When it finishes, `FloppyArcade.exe` starts.

The code is written for C# 5 and the .NET Framework 4.x so it works with the compiler that ships with Windows. Please keep contributions compatible with that (no newer language features).

## 3D-printable parts

The printable files are in the `hardware/` folder (STL, dimensions in millimetres):

| File | What it is | Size |
|---|---|---|
| `floppy_dock_base.stl` | The base with the rack that holds your floppy disks | 148 x 148 x 40 |
| `lid_black.stl` | The lid: black plate with the raised buttons | 119 x 148 x 4 |
| `lid_text_white.stl` | The white lettering that sits on the lid | 99 x 132 x 1 |
| `lid_hearts_red.stl` | The three red hearts that sit on the lid | 37 x 10 x 1 |

The three lid files share the same coordinates. Load them into your slicer together so they line up, and give each file its own colour (black, white and red). The white and red parts are 1 mm thick and sit on top of the black plate.

Print settings, the parts list for the electronics and the assembly steps are not written down yet. *(Add them here once you have them.)*

## Troubleshooting

- **The game does not start when I insert the disk.** Check that Drive check is on (`Ctrl` + `Alt` + `F`) and that the drive letter in Settings matches your floppy drive.
- **"The marker is damaged" message.** Open the game's window and click **Prepare floppy** to write a fresh marker.
- **"The floppy could not be read".** Try another disk, or clean the drive heads. Old disks fail often.
- **No description or achievements.** Check your keys in Settings and that your Steam game details are public. Use **Refresh info** on the game page, or **Wrong match?** if the wrong game was found.
- **Play time stays empty.** For shortcuts that open a launcher, set the game's **process to watch** in **Edit game**. The app also tries to learn it on the first launch.
- **Something else.** Open Settings and use **Open data folder**, then include `error.log` when you open an issue.

## Contributing

Bug reports, ideas and pull requests are welcome. Please open an issue first for bigger changes. By contributing you agree that your contribution is released under the same licence as the part of the project it changes.

## Licence

- **Code:** MIT *(proposed, confirm before publishing)*. See `LICENSE`.
- **3D files and other hardware designs:** Creative Commons Attribution-NonCommercial-ShareAlike 4.0 *(proposed, confirm before publishing)*. See `hardware/LICENSE`.

## Credits

- Game descriptions and release info come from [RAWG](https://rawg.io). Please keep this credit if you fork the project.
- Achievements and Steam store info come from Steam.
- Floppy Arcade is a hobby project and is not affiliated with Valve, Steam, or any game publisher. All game names and artwork belong to their owners.
