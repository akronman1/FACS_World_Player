# FACS World Player

A Unity Editor extension for [FACS Utilities](https://github.com/FACS01-01/FACS_Utilities). Open a local Windows VRChat world in Play Mode from **FACS Utils → Asset Bundle → World Player**.

Install FACS Utilities separately. The extension adds its own window and leaves the original Load Bundle window and FACS source files unchanged.

## Before installing

- Use a separate Windows project with Unity 2022.3 and FACS Utilities 25.5.27. The extension checks the FACS bundle loader at runtime. Other versions may have different internals.
- Choose one SDK per project. For SDK3 Worlds, enable ClientSim. For SDK2, install [CyanEmu 0.3.10](https://github.com/CyanLaser/CyanEmu/releases) in `Assets/CyanEmu`.
- Metadata inspection and setup run in C# inside Unity. No external interpreter, command-line tools or codec packages are required.
- Keep Reload Domain and Reload Scene enabled. Use only trusted local bundles you have permission to run.

### Moving from the bundled version

Back up your project and close Unity. If you have the [previous combined package](https://github.com/akronman1/FACS_World_Player/tree/b4210215f90454b0c128de7cff92de91cfe44fb6), replace it with a clean upstream installation of FACS Utilities. Keep your backup outside the project. If you added the old World Player scripts manually, restore the original FACS package first. Never install both players together. They register the same menu item. If the Unity Console lists World Player scripts inside the FACS Utilities package, replace that package with the clean upstream FACS Utilities release before launching worlds.

## Install the extension

1. Install [FACS Utilities](https://github.com/FACS01-01/FACS_Utilities/releases) if needed. Skip this step if the original package is already installed.
2. In Unity, open **Window → Package Manager → + → Add package from git URL** and enter `https://github.com/akronman1/FACS_World_Player.git`. Alternatively, download the source ZIP and extract the directory containing `package.json` into `Packages/com.akronman1.facs-world-player`. Choose one method.

## Play a world

1. Open an empty scene and wait for any active FACS bundle operations to finish.
2. Choose **FACS Utils → Asset Bundle → World Player** and select a local `.vrcw` file.
3. The same window detects SDK2 or SDK3 from serialized components. It blocks playback if the SDK is unknown, mixed, incompatible with the project or the bundle targets another platform.
   - **SDK2** requires CyanEmu 0.3.10. With CyanEmu missing, Play World stays disabled. If the bridge is missing, choose **Apply CyanEmu bridge** and confirm. The installer backs up `Assets/CyanEmu/Scripts/CyanEmuMain.cs` under `FACS_WorldPlay_Backups` before replacing it. Wait for Unity to recompile. Compatible bridges from previous releases are recognized. If the source differs from the expected layout, restore an original copy before retrying.
   - **SDK3** uses ClientSim. Review any proposed layer or collision changes before applying them. The optional setup action backs up the affected settings under `FACS_Universal_Backups`.
4. Click **Play World**. Stop Play Mode to return to the original scene.

The reader supports UnityFS versions 6–8 with uncompressed, LZ4, LZ4HC or LZMA blocks and serialized formats 17–22. The inspection limits are 2 GiB for packed and expanded data, 128 MiB per serialized metadata section and 256 MiB for all metadata sections together. The reader needs type information and never guesses the SDK from the engine version.

The SDK3 bridge defers early player Udon registration during ClientSim startup. Local simulation cannot recover missing scripts or network references. The extension package is a preview and has not been play-tested after extraction from the combined version.

## Uninstall

Remove the Git package through Package Manager or move the embedded extension folder outside the project with Unity closed. Keep FACS Utilities installed. If you applied the SDK2 bridge, restore the saved `CyanEmuMain.cs.bak` as `Assets/CyanEmu/Scripts/CyanEmuMain.cs`. Review any later edits before restoring files or project settings.

## Credits

Based on [FACS Utilities by FACS01](https://github.com/FACS01-01/FACS_Utilities). This distribution retains the [Open Software License 3.0](LICENSE.md). [CyanEmu](https://github.com/CyanLaser/CyanEmu), the VRChat SDK, FACS Utilities and world assets are separate downloads.
