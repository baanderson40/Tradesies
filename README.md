# Tradesies

<img src="images/icon.png" alt="Tradesies icon" width="96" align="right">

Trade items and gil between your characters.

[![Latest version](https://img.shields.io/github/v/release/baanderson40/Tradesies?style=for-the-badge&label=Latest%20version&color=005B70)](https://github.com/baanderson40/Tradesies/releases/latest)
[![Total downloads](https://img.shields.io/github/downloads/baanderson40/Tradesies/total?style=for-the-badge&label=Total%20downloads&color=005B70)](https://github.com/baanderson40/Tradesies/releases)
[![Last release](https://img.shields.io/github/release-date/baanderson40/Tradesies?style=for-the-badge&label=Last%20release&color=005B70)](https://github.com/baanderson40/Tradesies/releases/latest)

## Features

- Two game clients on one PC: a **mule** client stays on one character, an **alt** client logs through your other characters and trades with the mule.
- Plans in three modes:
  - **PAR**: keep each character at a set amount, both ways.
  - **Give**: characters hand items and gil to the mule, with an optional cap.
  - **Collect**: the mule hands items and gil out, with an optional cap.
- Gil, any tradable item (NQ or HQ), and crystal group rows (all shards, crystals or clusters at once).
- Plans run in order, can be saved and loaded as presets, and keep a number of bag slots free.
- Meeting modes: the alts travel to the mule's world, or the mule travels to the alts' worlds. Characters return home afterwards.
- Dry run that walks through everything and logs what would be traded without opening a trade.
- Last-run summary per character, with what was given and received.

## Installation

1. In game, open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, add:

   ```
   https://raw.githubusercontent.com/baanderson40/dalamud_plugins/main/repo.json
   ```

3. Save, then install **Tradesies** from `/xlplugins`.

Install it on both game clients.

## Requirements

Both game clients need:

- **AutoRetainer**: the character list.
- **Lifestream**: relogs and world travel.
- **MappingTheRealm**: walking to the meeting spot (native IPC; vnavmesh is not used).

## Usage

| Command | Description |
|---|---|
| `/tradesies` | Open the main window. |
| `/tradesies start` | Start a run in the current role. |
| `/tradesies stop` | Stop the current run. |
| `/tradesies navprobe` | Log MappingTheRealm behaviour (busy flags, stop and start, arrival, snapping) for debugging. |

1. On the mule client, set **Role** to Mule and press **Start**. It waits for the alt client.
2. On the alt client, set **Role** to Alt, create plans on the **Plans** tab, and press **Start**.

## Configuration

The alt client owns the settings and sends them to the mule when a run starts; on the mule they are shown read-only.

- **Meeting**: rendezvous city, meeting mode, meeting spot tolerance and trade distance.
- **Run options**: max passes for PAR plans, bag slots kept free, dry run, confirm before start.
- **This client**: local port shared by both clients (default works for most setups), and whether to pause AutoRetainer during a run.
- **Appearance**: Teal, Ivory or Dalamud theme.

In-game navigation checks are listed in [docs/NAV_REGRESSION.md](docs/NAV_REGRESSION.md).

## Building from source

See the [build guide](https://github.com/baanderson40/dalamud_plugins/blob/main/BUILDING.md).

```powershell
dotnet build .\Tradesies\Tradesies.csproj -c Release -p:Platform=x64
dotnet test .\Tradesies.Tests\Tradesies.Tests.csproj -c Release
```

## Support

This plugin is independent and is not affiliated with any Discord server, including [Puni.sh](https://discord.com/channels/1001823907193552978/1001831016773730314), [Combat Reborn](https://discord.com/channels/1064448004498653245/1246635621506617375), and [XIVLauncher & Dalamud](https://discord.com/channels/581875019861328007/585958820061249537).

Please don’t ask questions about this plugin or request support on Discord. Use [GitHub Issues](https://github.com/baanderson40/Tradesies/issues) instead.

## License

AGPL-3.0-or-later. See [LICENSE.md](LICENSE.md).
