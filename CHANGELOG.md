# Changelog

## 0.5.7-preview.3

- Assign extension-owned GUIDs to the three editor scripts inherited from the combined distribution.

## 0.5.7-preview.2

- Inspect UnityFS metadata in a managed background task with cancellation and a two-minute timeout.
- Remove the external interpreter, command-line patcher and codec dependencies.
- Keep one window for SDK2 and SDK3. Block SDK2 playback without CyanEmu and offer the bridge installer for compatible unpatched sources.
- Back up CyanEmu before patching and wait for assembly reload. Keep the existing SDK3 ClientSim startup fix.

## 0.5.7-preview.1

- Package World Player as an Editor extension for an existing FACS Utilities installation.
- Keep the World Player menu, script GUIDs, SDK detection and ClientSim startup fix.
- Check the host loader and block launch while FACS is loading a bundle.
- Limit the optional SDK2 patch to CyanEmu. Keep the metadata reader inside the extension.

The [previous combined distribution](https://github.com/akronman1/FACS_World_Player/tree/b4210215f90454b0c128de7cff92de91cfe44fb6) is available in Git history.
