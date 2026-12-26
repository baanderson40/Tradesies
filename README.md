# Tradesies

Dalamud plugin (`/tradesies`) for trading items and gil between a mule character and alt characters. See the plan in `~/.opencode/plan/trade-plugin.md`.

## Requirements

Both game clients need these plugins:

- **MappingTheRealm** (walking and navmesh snapping, native IPC; vnavmesh is not used)
- **Lifestream** (relog and world hops)
- **AutoRetainer** (character list)
- **Telepo** is the game's own teleport, no plugin needed.

`/tradesies navprobe` logs MappingTheRealm behavior (busy flags, stop then start, area arrival, snapping) for debugging.

In-game regression checks for the navigation: `docs/NAV_REGRESSION.md`.
