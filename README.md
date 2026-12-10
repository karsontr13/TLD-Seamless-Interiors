![Seamless Interiors cover image](https://raw.githubusercontent.com/karsontr13/TLD-Seamless-Interiors/main/CoverImage.png?v=2)

# Seamless Interiors for The Long Dark

Seamless Interiors removes the loading screen from building doors. Each building's interior is placed in the open world, so you walk in and out, look through the windows and live in your base without leaving the region.

> **Back up your saves before installing or updating.** The mod changes how your buildings are saved. It is still in active development and may have bugs that have not been found yet.

---

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Updating from an older version](#updating-from-an-older-version)
- [Features](#features)
- [Supported buildings](#supported-buildings)
- [Controls](#controls)
- [Settings](#settings)
- [Performance tips](#performance-tips)
- [Compatibility](#compatibility)
- [Uninstalling](#uninstalling)
- [Reporting a problem](#reporting-a-problem)
- [For mod authors](#for-mod-authors)
- [Code layout](#code-layout)

---

## Requirements

| What | Needed |
|---|---|
| The Long Dark | Tested on version 2.61 |
| MelonLoader | Tested on 0.7.2 |
| [ModData](https://github.com/dommrogers/ModData/releases) | **Required.** Stores the mod's data for each save |
| ComplexLogger | **Required.** Writes the mod's log |
| ModComponent | **Required.** Adds the mod's window glass item. ModComponent needs ModSettings |
| ModSettings | **Required** by ModComponent. Also adds this mod's settings page in the game |

## Installation

1. Install **MelonLoader** for The Long Dark.
2. Put **ModData**, **ComplexLogger** and **ModComponent** in the game's `Mods` folder.
3. Download `SeamlessInteriors.dll` from the **Releases** page of this repository and put it in the `Mods` folder.
4. Install **ModSettings**: ModComponent needs it, and it adds this mod's settings page.
5. Start the game.

**Adding the mod to a save you already play:** the first time a building is filled, the mod brings in what you left there in the base game.

## Updating from an older version

- **ModComponent** and **ModSettings** are required from version 2.6.0.
- **ModData** and **ComplexLogger** are required from version 2.5.5.
- Back up your saves first. The mod's building data moves into ModData the first time you load a save.
- Going back to an older version after saving with 2.5.5 is **not supported**.
- In 2.5.0, moving furniture between two houses of the same type (for example two lake cabins) could lose pieces. The update cannot bring back pieces that were already lost, and a house may still be missing its own copy of a piece you moved that way before updating.

---

## Features

### Doors without loading screens
- Walk through doors with a short fade through black, or turn the fade off.
- Interiors are built only when you come near a building or use its door, which keeps loading short.

### Windows
- **See through windows** in both directions: the room from outside, and the real world, weather and time of day from inside. Windows are set up building by building, so not every window has a view yet.
- **Clean frosted windows by hand:** look at a window up close and hold the interact button. A cleaned window is clean from both sides and is kept with your save.
- **Frost comes back** after two game days by default. A fire burning in the building holds it off, and heavy snow and blizzards bring it back sooner.
- **Snow builds up** against the glass while it snows.
- **Openable windows:** many windows open. Cold air and wind come in, and you can shoot or throw through an open window.

### Life inside the buildings
- Snow and wind particles stay outside.
- Outdoor sound is muffled indoors, and rooms have their indoor wind sound.
- Wildlife cannot walk into buildings.
- Fires and cooking keep going while you are away.
- Chimney smoke, and an optional warm window glow, show that a fire is burning inside.
- Furniture you move, items you drop, container contents and broken or harvested objects are kept with your save.

### Lighting
Choose between two looks with **F8** or in the settings:
- **Outdoor Lighting** (default): rooms are lit to match the world outside.
- **Dark Atmosphere:** the game's original indoor mood.

---

## Supported buildings

More than 120 building interiors are set up, including:

| Region | Interiors |
|---|---|
| Coastal Highway | 35 |
| Mountain Town | 28 |
| Mystery Lake | 15 |
| Pleasant Valley | 14 |
| Bleak Inlet | 8 |
| Desolation Point | 6 |
| Forsaken Airfield | 4 |
| Ash Canyon | 4 |
| Blackrock | 4 |
| Broken Railroad | 2 |
| Other expansion areas, including the Iron Road buildings | 13 |

Some buildings are missing from a save when the game has burned them down. Interiors that are not set up, such as caves and the Zone of Contamination mine complex, work as in the base game.

---

## Controls

| Key | What it does |
|---|---|
| Interact button (hold) | Clean a frosted window, or open and shut a window that opens |
| **Z** (changeable) | Switch doors that have a window to cleaning mode; press again to use the doors |
| **F8** | Switch the interior lighting mode |
| **F7** | Turn verbose logging on or off |

---

## Settings

With **ModSettings** installed, open **Options → Mod Settings → Seamless Interiors**. Without it, the same options are in `UserData/MelonPreferences.cfg`.

| Setting | Default | Notes |
|---|---|---|
| Fade doors through black | On | Off cuts straight to the other side |
| Interior lighting | Outdoor Lighting | Same as F8 |
| Interior build distance (m) | 30 | How close you come before a building's interior is built, 0 to 500. 0 builds it only when you use its door |
| See through windows | On | Off is the cheapest choice on a slow computer |
| Clean windows by hand | On | |
| Openable windows | On | Off keeps every window shut, as in the base game |
| Door window cleaning key | Z | |
| Windows Remove/Install key  | X | |
| Frost and snow build up | On | |
| Windows frost over again after (hours) | 48 | 0 keeps cleaned windows clean for ever |
| Windows start clean | Off | |
| Snow in window frames | On | |
| Window view sharpness | 1.00 | Lower values give more frame rate |
| Windows drawn at once | 10 | Fewer is cheaper |
| Rooms seen from outside within (m) | 100 | |
| Rooms kept ready | 3 | Fewer is cheaper |
| Window glow at night, flicker, strength | On | |
| Glow on the ground, strength | On | |
| Chimney smoke | On | |
| Verbose logging | Off | Only for reporting a problem; it costs frame time |
| Performance report | Off | Only for reporting frame drops |

In `MelonPreferences.cfg` only:
- `BuildNearbyInteriorsOnly` (default `true`): set it to `false` to build every interior of a region while loading.
- `EarlyScreenRelease` (default `true`): opens the loading screen once the nearby buildings are ready.

---

## Performance tips

The window views cost the most. On a slower computer, try these in order:

1. Lower **Window view sharpness**.
2. Lower **Windows drawn at once** and **Rooms kept ready**.
3. Lower **Rooms seen from outside within**.
4. Turn **See through windows** off.

Keep **Interior build distance** low on a slower computer. On a strong computer you can raise it so buildings are ready before you reach them, at the cost of a longer loading screen and more memory. Short hitches can still happen while a building is being prepared.

---

## Compatibility

- The mod answers the game's indoor questions for other mods, so inside a building they see the interior as in the base game. Most mods need no changes.
- It has specific handling for some mods, including **Safehouse Customization+**, **House Lights**, **Candlelight**, **Major Miseries** and **Weather Overhaul**. A new version of one of these mods may behave differently.
- Mods that add, replace or move buildings or interiors may conflict.

---

## Uninstalling

Removing the DLL alone leaves your buildings' contents in the mod's data. To keep them:

1. Make a copy of your save.
2. With **ModSettings** installed, load the save and open **Options → Mod Settings → Seamless Interiors → Uninstall**.
3. Set **Prepare the save for uninstall** to **Yes** and confirm. Every building of the mod, in every region, is saved the way the base game keeps its interiors.
4. Quit the game, then remove `SeamlessInteriors.dll` and `SeamlessInteriorsWindowGlass.modcomponent`. The mod writes that second file into the `Mods` folder itself; it holds the window glass item.

If you install the mod again later, it reads your buildings back from the game's records.

---

## Reporting a problem

1. Turn on **Verbose logging** (F7). For frame drops, also turn on **Performance report** in the mod's settings, or set `EnablePerformanceReport = true` in `UserData/MelonPreferences.cfg`.
2. Make the problem happen again.
3. Close the game and take `MelonLoader/Latest.log` from the game folder.
4. Open an issue on this repository with the log, your game version, your list of mods, the region and building, and the steps that cause the problem.

Turn both settings off again afterwards.

---

## For mod authors

The [integration guide](Docs/SeamlessInteriors-API.md) describes what the mod answers for other mods and the public `SeamlessInteriorsApi`.

---

## Code layout

All work on the source follows this layout.

| Folder | What is in it |
|---|---|
| `Core/` | Mod-wide services; `ModServices.cs` builds the objects that hold state |
| `Core/Building/` | Loading, copying and placing the interiors |
| `Core/Save/`, `Core/Vanilla/` | Saved data, and what the base game is told |
| `Core/ParkedRoom/` | The room the player is in |
| `Core/WindowView/`, `Core/OutsideIn/` | Views out of windows and into them |
| `Core/WindowGlass/`, `Core/OpenWindows/` | Frost, snow, breaking, opening and climbing |
| `Core/<SystemName>/` | Small types that belong to the system of that name |
| `Model/` | Data types |
| `Patches/` | One Harmony patch class per file |
| `Compat/` | Support for other mods |
| `Tests/` | Checks that run without the game: `dotnet run --project Tests` |

- One type per file, and the file is named after the type.
- A class does one job. New behaviour goes into the class for that job, or into a new one, not into the largest file nearby.
- Every new file is listed in `SeamlessInteriors.csproj`.
- Logic that needs no game types is kept apart from them so that `Tests/` can run it.

## If you'd like to support me and my mods:
### https://buymeacoffee.com/karsontr13
