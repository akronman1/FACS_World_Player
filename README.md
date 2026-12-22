# FACS World Player

A Unity Editor extension for [FACS Utilities](https://github.com/FACS01-01/FACS_Utilities). Open a local Windows VRChat world in Play Mode from **FACS Utils → Asset Bundle → World Player**.

Install FACS Utilities separately. The extension adds its own window and leaves the original Load Bundle window and FACS source files unchanged.

## Before installing

- Use a separate Windows project with Unity 2022.3 and FACS Utilities 25.5.27. The extension checks the FACS bundle loader at runtime. Other versions may have different internals.
- Choose one SDK per project. For SDK3 Worlds, enable ClientSim. For SDK2, use CyanEmu 0.3.10 and the bridge below.
- Install Python 3 with the Windows `py` launcher and run `py -m pip install lz4 UnityPy`. The included reader checks world metadata before Play Mode.
- Keep Reload Domain and Reload Scene enabled. Use only trusted local bundles you have permission to run.

### Moving from the bundled version

Back up your project and close Unity. If you have the [previous combined package](https://github.com/akronman1/FACS_World_Player/tree/b4210215f90454b0c128de7cff92de91cfe44fb6), replace it with a clean upstream installation of FACS Utilities. Keep your backup outside the project. If you added the old World Player scripts manually, restore the original FACS package first. Never install both players together. They share the same menu path and script GUIDs.

## Install the extension

1. Install [FACS Utilities](https://github.com/FACS01-01/FACS_Utilities/releases) if needed. Skip this step if the original package is already installed.
2. In Unity, open **Window → Package Manager → + → Add package from git URL** and enter `https://github.com/akronman1/FACS_World_Player.git`. Alternatively, download the source ZIP and extract the directory containing `package.json` into `Packages/com.akronman1.facs-world-player`. Choose one method.
3. For SDK3, proceed directly to the player. For SDK2, follow the next section first.

### SDK2 only

Close Unity. From a downloaded copy of this repository, run the following commands with your own project path. The first command checks the CyanEmu source. The second backs it up under `FACS_WorldPlay_Backups` and patches only `Assets/CyanEmu/Scripts/CyanEmuMain.cs`.

```powershell
py Tools~/apply_patch.py "C:\Unity\MyProject" --check
py Tools~/apply_patch.py "C:\Unity\MyProject"
```

## Play a world

1. Open an empty scene and wait for any active FACS bundle operations to finish.
2. Choose **FACS Utils → Asset Bundle → World Player** and select a local `.vrcw` file.
3. Check that the world and project SDKs match. Review any proposed layer or collision changes before applying them. The optional setup action backs up the affected settings under `FACS_Universal_Backups`.
4. Click **Play World**. Stop Play Mode to return to the original scene.

The SDK3 bridge defers early player Udon registration during ClientSim startup. Local simulation cannot recover missing scripts or network references. The extension package is a preview and has not been play-tested after extraction from the combined version.

## Uninstall

Remove the Git package through Package Manager or move the embedded extension folder outside the project with Unity closed. Keep FACS Utilities installed. If you applied the SDK2 bridge, restore your original CyanEmu file from its backup. Review any later edits before restoring files or project settings.

## Credits

Based on [FACS Utilities by FACS01](https://github.com/FACS01-01/FACS_Utilities). This distribution retains the [Open Software License 3.0](LICENSE.md). [CyanEmu](https://github.com/CyanLaser/CyanEmu), the VRChat SDK, FACS Utilities and world assets are separate downloads.
