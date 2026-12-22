# Changelog

## World Player 0.5.7 preview — ClientSim hotfix

- Add Windows world metadata checks and separate SDK2 and SDK3 launch paths.
- Check ClientSim project settings and back them up before user-approved changes.
- Defer player Udon registration during ClientSim startup to avoid duplicate initialization after the empty scene loads.

## Legacy World Player v0.2 — 2026-12-09

- Add Play World for local scene AssetBundles selected in Edit Mode.
- Enter Play Mode automatically and load the selected scene in Single mode.
- Coordinate scene readiness with CyanEmu 0.3.10; defer descriptor discovery and local player creation until the world is loaded.
- Retain the original additive loading path during Play Mode.
- Add a guarded installer with backup and dry-run support, and English/Russian installation guides.
- Validated on one legacy Windows SDK2 world in Unity 2022.3. Known limitations include missing scripts, spatializer errors and unqualified SDK3 simulation.

