#!/usr/bin/env python3
"""Apply the CyanEmu 0.3.10 bridge to a local Unity project (Unity closed)."""
from pathlib import Path
import argparse
import datetime
import hashlib
import re
import shutil
import sys

MARK = 'FACS World Play v0.2: defer world initialization'

# Keep all SDK hooks and executor creation in Awake. Only defer descriptor lookup,
# world input cleanup and completion of network/player initialization.
AWAKE = '''#if UNITY_EDITOR
            // FACS World Play v0.2: defer world initialization
            if (string.IsNullOrEmpty(UnityEditor.SessionState.GetString("FACS.WorldPlay.TargetScene", "")))
#endif
            {
                descriptor_ = FindObjectOfType<VRC_SceneDescriptor>();
                if (descriptor_ == null)
                {
                    Debug.LogWarning("There is no VRC_SceneDescriptor in the scene.");
                }
            }'''

WAIT = '''#if UNITY_EDITOR
            string facsTarget = UnityEditor.SessionState.GetString("FACS.WorldPlay.TargetScene", "");
            if (!string.IsNullOrEmpty(facsTarget))
            {
                Debug.Log("[CyanEmu/FACS] Waiting for world: " + facsTarget);
                float deadline = Time.realtimeSinceStartup + 180f;
                while (!UnityEditor.SessionState.GetBool("FACS.WorldPlay.Ready", false))
                {
                    if (string.IsNullOrEmpty(UnityEditor.SessionState.GetString("FACS.WorldPlay.TargetScene", "")))
                        yield break;
                    if (Time.realtimeSinceStartup >= deadline)
                    {
                        Debug.LogError("[CyanEmu/FACS] Timeout waiting for world readiness.");
                        yield break;
                    }
                    yield return null;
                }
                facsTarget = UnityEditor.SessionState.GetString("FACS.WorldPlay.TargetScene", "");
                Scene world = SceneManager.GetSceneByPath(facsTarget);
                if (!world.IsValid() || !world.isLoaded)
                {
                    Debug.LogError("[CyanEmu/FACS] Target scene is not loaded: " + facsTarget);
                    yield break;
                }
                descriptor_ = null;
                int descriptorCount = 0;
                foreach (GameObject root in world.GetRootGameObjects())
                {
                    foreach (VRC_SceneDescriptor descriptor in root.GetComponentsInChildren<VRC_SceneDescriptor>(true))
                    {
                        if (!descriptor.gameObject.activeInHierarchy) continue;
                        descriptor_ = descriptor;
                        descriptorCount++;
                    }
                    // Do not disable the persistent CyanEmu EventSystem itself.
                    foreach (var eventSystem in root.GetComponentsInChildren<UnityEngine.EventSystems.EventSystem>(true))
                        eventSystem.enabled = false;
                }
                if (descriptorCount != 1)
                {
                    Debug.LogError("[CyanEmu/FACS] Expected one active world descriptor, found " + descriptorCount);
                    yield break;
                }
                if (settings_.spawnPlayer && (descriptor_.spawns == null || descriptor_.spawns.Length == 0 || descriptor_.spawns[0] == null))
                {
                    Debug.LogError("[CyanEmu/FACS] World descriptor has no valid first spawn point: " + descriptor_.name);
                    yield break;
                }
                Debug.Log("[CyanEmu/FACS] Descriptor: " + descriptor_.name + "; spawns=" +
                    (descriptor_.spawns == null ? 0 : descriptor_.spawns.Length) + "; scene=" + world.path);
            }
#endif
'''


def patch_cyanemu(source):
    if MARK in source:
        if 'FACS.WorldPlay.Ready' not in source:
            raise ValueError('CyanEmu contains an incomplete v0.2 patch')
        return source
    # The published 0.3.10 body and the user log identify the methods, but
    # require the expected source anchors instead of blindly using line numbers.
    pattern = (r'(?m)^\s*descriptor_\s*=\s*FindObjectOfType<VRC_SceneDescriptor>\(\);\s*'
               r'if\s*\(descriptor_\s*==\s*null\)\s*\{\s*'
               r'Debug\.LogWarning\("There is no VRC_SceneDescriptor in the scene\."\);\s*\}')
    # Match whitespace within the method but leave the preceding newline intact.
    pattern = pattern.replace(r'^\s*descriptor_', r'^[ \t]*descriptor_')
    source, n = re.subn(pattern, AWAKE, source)
    if n != 1:
        raise ValueError('Expected exactly one descriptor lookup in CyanEmuMain.Awake; found %d. No files changed.' % n)
    pattern = r'(?m)(^[ \t]*private\s+IEnumerator\s+OnNetworkReady\s*\(\s*\)\s*\{\s*\n)([ \t]*yield return new WaitForSeconds\(0\.5f\);)'
    source, n = re.subn(pattern, lambda m: m.group(1) + WAIT + m.group(2), source)
    if n != 1:
        raise ValueError('Expected exactly one OnNetworkReady coroutine; found %d. No files changed.' % n)
    return source


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('project', type=Path, help='Unity project root, containing Assets and Packages')
    parser.add_argument('--check', action='store_true', help='Validate only, do not change files')
    args = parser.parse_args()
    root = args.project.resolve()
    base = Path(__file__).resolve().parents[1] / 'com.facs01.utilities'
    cyan = root / 'Assets/CyanEmu/Scripts/CyanEmuMain.cs'
    facs = root / 'Packages/com.facs01.utilities/Editor'
    if not (root / 'ProjectSettings/ProjectVersion.txt').is_file():
        raise ValueError('Not a Unity project root: ' + str(root))
    if not cyan.is_file() or not (facs / 'FACSLoadBundle.cs').is_file():
        raise ValueError('CyanEmu or embedded FACS package not found at expected path. No files changed.')
    raw = cyan.read_bytes()
    bom = raw.startswith(b'\xef\xbb\xbf')
    crlf = b'\r\n' in raw
    original = raw.decode('utf-8-sig').replace('\r\n', '\n')
    patched = patch_cyanemu(original)
    payload = patched.replace('\n', '\r\n' if crlf else '\n').encode('utf-8')
    if bom:
        payload = b'\xef\xbb\xbf' + payload
    # The 0.5.7 launcher depends on the bridge and SDK probe. Never copy
    # a standalone launcher into an older installation.
    for name in ['FACSUniversalWorldPlayer.cs', 'FACSClientSimBridge.cs', 'FACSWorldPlayLauncher.cs']:
        target = facs / name
        if not target.is_file() or target.read_text(encoding='utf-8-sig') != (base / 'Editor' / name).read_text(encoding='utf-8-sig'):
            raise ValueError('Install the matching World Player package first. No files changed.')
    updates = {cyan: payload}
    updates = {p: b for p, b in updates.items() if p.read_bytes() != b}
    if not updates:
        print('Already patched. No files changed.')
        return
    print('Validated patch anchors. Files to update:')
    for p in updates:
        print('  ' + str(p.relative_to(root)))
    if args.check:
        print('Check only: no files changed.')
        return
    stamp = datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f')
    backup = root / 'FACS_WorldPlay_Backups' / stamp
    for p in updates:
        dest = backup / p.relative_to(root)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(p, dest)
    try:
        for p, data in updates.items():
            p.write_bytes(data)
    except Exception:
        for p in updates:
            shutil.copy2(backup / p.relative_to(root), p)
        raise
    print('Installed CyanEmu bridge. Backup: ' + str(backup))
    for p in updates:
        print(hashlib.sha256(p.read_bytes()).hexdigest() + '  ' + str(p.relative_to(root)))
    print('Open Unity with normal Domain Reload and Scene Reload enabled.')

if __name__ == '__main__':
    try:
        main()
    except Exception as e:
        print('ERROR: ' + str(e), file=sys.stderr)
        sys.exit(1)
