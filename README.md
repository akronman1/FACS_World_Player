# FACS World Player

## World Player 0.5.7 preview · ClientSim hotfix

Play local Windows scene bundles in Unity 2022.3. World Player inspects the bundle before entering Play Mode and checks that its SDK matches the project. This fork keeps the original FACS Utilities package version. The preview number applies to World Player only.

### Installation on Windows

1. Close Unity and back up your project. Use a separate project with either SDK3 Worlds and ClientSim or SDK2 and CyanEmu 0.3.10. Keep domain and scene reload enabled.
2. Install Python 3 with the Windows `py` launcher. Run `py -m pip install lz4 UnityPy`.
3. Copy `com.facs01.utilities` into `Packages/` as the only FACS installation. Back up any local package changes before replacing an older version.
4. Copy `FACS_ShaderDecompiler` next to `Assets` and `Packages`. This historical path contains only the metadata reader and SDK probe. If you already have a different reader there, use a separate project.
5. For SDK3, enable ClientSim. For SDK2 only, run `py tools/apply_patch.py "C:\Unity\MyProject" --check` from this repository, then repeat without `--check` to apply the CyanEmu bridge.
6. Open an empty scene and choose **FACS Utils → Asset Bundle → World Player**. Select a trusted local world. Review the SDK layer and collision settings before applying any proposed changes. Stop Play Mode to return to the bootstrap scene.

The ClientSim fix defers early registration of player objects while ClientSim starts. It restores the previous Udon manager state even if startup fails. The reported SDK3 startup problem was confirmed resolved by the reporter. Other worlds can still have missing scripts or network references. Local simulation cannot reconstruct missing bindings or reproduce live multiplayer.

### Установка на Windows

1. Закройте Unity и сделайте резервную копию. Подготовьте отдельный проект Unity 2022.3 с SDK3 Worlds и ClientSim либо SDK2 и CyanEmu 0.3.10. Оставьте включёнными Reload Domain и Reload Scene.
2. Установите Python 3 с командой `py` и выполните `py -m pip install lz4 UnityPy`.
3. Поместите `com.facs01.utilities` в `Packages`, а `FACS_ShaderDecompiler` в корень проекта рядом с `Assets`. Не устанавливайте вторую копию FACS. Сохраните локальные изменения перед заменой. Если одноимённая папка Python уже занята другой версией, используйте отдельный проект.
4. Для SDK3 включите ClientSim. Только для SDK2 примените скрипт CyanEmu из шага 5 выше, сначала с `--check`, затем без него.
5. Откройте пустую сцену и выберите **FACS Utils → Asset Bundle → World Player**. Укажите доверенный локальный файл мира для Windows. Перед изменением слоёв и матрицы столкновений проверьте настройки проекта.

### Legacy World Player v0.2 (historical)

The following notes describe [the earlier revision](https://github.com/akronman1/FACS_Utilities/tree/ec6f9b3f7fc151d9ec8daffc8a7431777cf86147). Use that revision for the original v0.2 installation procedure.

This fork adds **Play World** to FACS Load Bundle: select a local scene AssetBundle in Edit Mode, enter Play Mode automatically, and replace the bootstrap scene with the selected world. The optional CyanEmu 0.3.10 bridge defers world initialization until the scene is ready while preserving early SDK2 event hooks.

Tested in Unity 2022.3 with SDK2 and a legacy Windows world built with Unity 2017.4. The test confirmed scene replacement, original spawn selection, local player registration, respawn, interactions, stations, pickups and teleport triggers. Other worlds, SDK3 simulation and repeated play sessions have not been qualified.

- [Installation and compatibility guide (English)](docs/LEGACY_WORLD_PLAYER.md)
- [Russian guide](docs/LEGACY_WORLD_PLAYER-RU.md)
- [CyanEmu bridge installer](tools/apply_patch.py)

Use only local bundles you have permission to access. The fork contains no VRChat SDK binaries, CyanEmu distribution, credentials, or world files. No VRChat login is needed for local playtesting.

The original FACS Utilities project is by [FACS01](https://github.com/FACS01-01/FACS_Utilities), licensed under OSL-3.0. CyanEmu is a separate project by [CyanLaser and contributors](https://github.com/CyanLaser/CyanEmu), licensed under MIT.

---


[![](https://img.shields.io/github/downloads/FACS01-01/FACS_Utilities/total.svg)](https://github.com/FACS01-01/FACS_Utilities/releases)
[![](https://img.shields.io/github/v/release/FACS01-01/FACS_Utilities)](https://github.com/FACS01-01/FACS_Utilities/releases/latest)
[![](https://img.shields.io/github/downloads/FACS01-01/FACS_Utilities/latest/total.svg)](https://github.com/FACS01-01/FACS_Utilities/releases/latest)

Tools to help you edit and repair Unity/VRChat projects. This package doesn't require any VRChat SDK to be installed in the project to work.

For a list of available tools, and a couple of guides, check out the [Wiki](https://github.com/FACS01-01/FACS_Utilities/wiki)!

## Installation

Get latest or past Unity Packages from [Releases](https://github.com/FACS01-01/FACS_Utilities/releases).

There is also support for [VRChat Creator Companion's VPM](https://facs01-01.github.io/FACS-VPM-Listing/)!

## Donations

If you like my tools and want to support me, I have a [Buy Me a Coffee](https://www.buymeacoffee.com/FACS01) page!

## Discord Server

If you want help using my tools, or want to report bugs, or to get access to beta releases, come to [my brand new server](https://discord.gg/wswJUwa9SY)!
