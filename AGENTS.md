# Tradesies

## Build and tests

- Requires the .NET 10 SDK and Dalamud API 15 development files. `Dalamud.NET.Sdk/15.0.0`, `net10.0-windows`, x64.
- Plugin build: `dotnet build Tradesies/Tradesies.csproj -c Debug -p:Platform=x64` (and `-c Release`). Full solution: `dotnet build Tradesies.sln -c Release -p:Platform=x64`.
- From WSL, there is no dotnet: run builds through `powershell.exe -NoProfile -Command "cd 'D:\Coding\C#\Tradesies'; dotnet build ..."`.
- Tests: `dotnet test Tradesies.Tests/Tradesies.Tests.csproj -c Release` (xunit). The test project compiles only `Tradesies/Logic/**` and `Tradesies/Net/**`, so those folders must not reference Dalamud or game types.
- Build with 0 warnings, and run the tests after changes to `Logic/` or `Net/`. Preserve `Tradesies/packages.lock.json`; CI restores with `--locked-mode`.
- CI: `.github/workflows/build.yml` (build and tests) and `release.yml`. No lint or formatter command beyond `.editorconfig`.

## Architecture

- `Tradesies/Plugin.cs`: composition, `/tradesies` command (`start`, `stop`, `navprobe`), window and IPC lifecycle.
- `Session/`: `SessionManager` starts and stops runs; `AltSession` and `MuleSession` are the two client flows; `RoundRunner` runs trade rounds; `RunProgress` is read by the UI.
- `Net/`: the local TCP link between the two clients (`Peer`, message types). The alt sends settings and plans in `Hello` and `Queue`; the mule echoes them in `Setup` and waits for them before moving.
- `Logic/`: game-free planning, stats and summaries (`SessionStats`), and `Logic/Nav/` (`WalkController`, `NavReadyWait`, `LoginLockWait`) behind `INavigator`.
- `Game/`: the game and plugin boundary: inventory, trade window, travel and teleport, item icons, and `Game/Mtr/` (MappingTheRealm IPC).
- `Windows/`: ImGui UI (`MainWindow`) and themes (`WindowTheme`).
- `Configuration.cs`: persisted settings; save after every change.

Rules:

- Game-state reads go through `Fw.Run` (framework thread).
- The alt client controls the run. Settings belong in `Hello`/`Queue`, never read from the mule's own config during a run.
- Walking uses MappingTheRealm only (no vnavmesh); Lifestream handles relogs and world hops.
- Lots of debug logging; don't prefix messages with `[Tradesies]` (Dalamud adds it).
- UI: every control has a tooltip; controls that don't apply are greyed out, not hidden.
- Navigation, trading and IPC need in-game validation; see `docs/NAV_REGRESSION.md`.
- Don't commit or push unless asked.

## Release

- Releases are published through the central repo `baanderson40/dalamud_plugins`; see its `STANDARDS.md`.
- `<Version>` in `Tradesies/Tradesies.csproj` is the only version source. Four parts: `major.minor.patch.build`.
- To release: bump `<Version>` in a commit on the default branch, push, then from the central repo run
  `scripts/release.sh <this-repo-dir> <version>`. It pushes tag `v<version>`.
- `.github/workflows/release.yml` builds, checks `latest.zip`, publishes the GitHub release, and notifies
  the central repo, which regenerates `repo.json`.
- Do not create tags, releases, or edit `repo.json` by hand.
- Manifest metadata lives in `Tradesies/Tradesies.json`; DalamudPackager adds AssemblyVersion and DalamudApiLevel.
