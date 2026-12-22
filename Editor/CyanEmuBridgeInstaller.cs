using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace FACS.WorldPlayer.Editor
{
    internal static class CyanEmuBridgeInstaller
    {
        const string Asset = "Assets/CyanEmu/Scripts/CyanEmuMain.cs";
        const string Missing = "This SDK2 world cannot run without CyanEmu 0.3.10. Install it in Assets/CyanEmu and let Unity compile.";
        internal const string NeedsPatch = "CyanEmu needs the World Player bridge before this SDK2 world can run.";
        static string Source => Path.Combine(FACSSdkProbe.Root, Asset);
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static string cached;
        static long stamp, length;
        static bool checkedFile;
        static bool awaitingReload;
        internal static void Invalidate() => checkedFile = false;

        // These snippets compile inside CyanEmu's assembly. Keep the existing session
        // keys and recognize projects patched by earlier World Player versions.
        const string Awake = @"#if UNITY_EDITOR
            // FACS World Play v0.2: defer world initialization
            if (string.IsNullOrEmpty(UnityEditor.SessionState.GetString(""FACS.WorldPlay.TargetScene"", """")))
#endif
            {
                descriptor_ = FindObjectOfType<VRC_SceneDescriptor>();
                if (descriptor_ == null)
                {
                    Debug.LogWarning(""There is no VRC_SceneDescriptor in the scene."");
                }
            }";
        const string Wait = @"#if UNITY_EDITOR
            string facsTarget = UnityEditor.SessionState.GetString(""FACS.WorldPlay.TargetScene"", """");
            if (!string.IsNullOrEmpty(facsTarget))
            {
                Debug.Log(""[CyanEmu/FACS] Waiting for world: "" + facsTarget);
                float deadline = Time.realtimeSinceStartup + 180f;
                while (!UnityEditor.SessionState.GetBool(""FACS.WorldPlay.Ready"", false))
                {
                    if (string.IsNullOrEmpty(UnityEditor.SessionState.GetString(""FACS.WorldPlay.TargetScene"", """")))
                        yield break;
                    if (Time.realtimeSinceStartup >= deadline)
                    {
                        Debug.LogError(""[CyanEmu/FACS] Timeout waiting for world readiness."");
                        yield break;
                    }
                    yield return null;
                }
                facsTarget = UnityEditor.SessionState.GetString(""FACS.WorldPlay.TargetScene"", """");
                Scene world = SceneManager.GetSceneByPath(facsTarget);
                if (!world.IsValid() || !world.isLoaded)
                {
                    Debug.LogError(""[CyanEmu/FACS] Target scene is not loaded: "" + facsTarget);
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
                    Debug.LogError(""[CyanEmu/FACS] Expected one active world descriptor, found "" + descriptorCount);
                    yield break;
                }
                if (settings_.spawnPlayer && (descriptor_.spawns == null || descriptor_.spawns.Length == 0 || descriptor_.spawns[0] == null))
                {
                    Debug.LogError(""[CyanEmu/FACS] World descriptor has no valid first spawn point: "" + descriptor_.name);
                    yield break;
                }
                Debug.Log(""[CyanEmu/FACS] Descriptor: "" + descriptor_.name + ""; spawns="" +
                    (descriptor_.spawns == null ? 0 : descriptor_.spawns.Length) + ""; scene="" + world.path);
            }
#endif
";

        static Match Unique(string text, string pattern)
        {
            var match = Regex.Match(text, pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(1));
            if (!match.Success || match.NextMatch().Success)
                throw new InvalidDataException("CyanEmu source differs from 0.3.10. Cannot safely apply the bridge.");
            return match;
        }

        static string Prepare(string source)
        {
            string awake = Awake.Replace("\r\n", "\n"), wait = Wait.Replace("\r\n", "\n");
            if (source.Contains("FACS.WorldPlay.") || source.Contains("FACS World Play v0.2")) {
                if (source.Contains(awake) && source.Contains(wait)) return null;
                throw new InvalidDataException("Incomplete or modified CyanEmu bridge. Restore the original source before patching.");
            }
            var lookup = Unique(source, @"^[ \t]*descriptor_\s*=\s*FindObjectOfType<VRC_SceneDescriptor>\(\);\s*if\s*\(descriptor_\s*==\s*null\)\s*\{\s*Debug\.LogWarning\(""There is no VRC_SceneDescriptor in the scene\.""\);\s*\}");
            var start = Unique(source, @"^[ \t]*(?:(?:private|protected|public)\s+)?void\s+Awake\s*\(\s*\)\s*\{");
            if (start.Index >= lookup.Index || Regex.IsMatch(source.Substring(start.Index, lookup.Index - start.Index), @"(?m)^[ \t]*\}[ \t]*\n[ \t]*(?:private|public|protected)\s"))
                throw new InvalidDataException("Could not locate the descriptor lookup in Awake.");
            source = source.Remove(lookup.Index, lookup.Length).Insert(lookup.Index, awake);
            var ready = Unique(source, @"^[ \t]*private\s+IEnumerator\s+OnNetworkReady\s*\(\s*\)\s*\{\s*\n(?=[ \t]*yield return new WaitForSeconds\(0\.5f\);)");
            return source.Insert(ready.Index + ready.Length, wait);
        }

        static byte[] Read()
        {
            var file = new FileInfo(Source);
            if (!file.Exists || file.Length > 2 * 1024 * 1024)
                throw new InvalidDataException("Missing or oversized CyanEmu source.");
            return File.ReadAllBytes(file.FullName);
        }

        static string Decode(byte[] bytes)
        {
            string text = Utf8.GetString(bytes);
            return text.StartsWith("\uFEFF", StringComparison.Ordinal) ? text.Substring(1) : text;
        }

        internal static string Check(bool fresh = false)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return "Wait for Unity to finish importing and compiling.";
            if (FACSSdkProbe.Find("VRCPrefabs.CyanEmu.CyanEmuMain") == null) return Missing;
            if (EditorUtility.scriptCompilationFailed) return "Resolve Unity compilation errors before launching CyanEmu.";
            if (awaitingReload) return "Wait for Unity to reload the patched CyanEmu assembly.";
            try {
                var info = new FileInfo(Source);
                if (!info.Exists) return Missing;
                if (!fresh && checkedFile && stamp == info.LastWriteTimeUtc.Ticks && length == info.Length)
                    return cached;
                stamp = info.LastWriteTimeUtc.Ticks;
                length = info.Length;
                cached = Prepare(Decode(Read()).Replace("\r\n", "\n")) == null ? "" : NeedsPatch;
                checkedFile = true;
                return cached;
            } catch (Exception e) {
                Invalidate();
                return "SDK2 launch blocked. " + e.Message;
            }
        }

        internal static void Apply()
        {
            if (FACSSdkProbe.ProjectSdk != "SDK2" || EditorApplication.isPlayingOrWillChangePlaymode ||
                FACSWorldPlayLauncher.IsQueued || Check(true) != NeedsPatch) return;
            if (!EditorUtility.DisplayDialog("Install CyanEmu bridge",
                "Back up and patch " + Asset + " for local SDK2 playback? Unity will recompile the project.",
                "Back up and patch", "Cancel")) return;
            string temp = null, backup = null;
            try {
                var original = Read();
                string text = Decode(original);
                string updated = Prepare(text.Replace("\r\n", "\n"));
                if (updated == null) return;
                if (text.Contains("\r\n")) updated = updated.Replace("\n", "\r\n");
                if (original.Length >= 3 && original[0] == 239 && original[1] == 187 && original[2] == 191)
                    updated = "\uFEFF" + updated;
                string dir = Path.Combine(FACSSdkProbe.Root, "FACS_WorldPlay_Backups", DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff"));
                Directory.CreateDirectory(dir);
                backup = Path.Combine(dir, "CyanEmuMain.cs.bak");
                File.Copy(Source, backup, false);
                temp = Source + "." + Guid.NewGuid().ToString("N") + "~";
                File.WriteAllText(temp, updated, Utf8);
                if (!original.SequenceEqual(File.ReadAllBytes(backup)) || !original.SequenceEqual(Read()))
                    throw new IOException("CyanEmu source changed. Please retry.");
                File.Replace(temp, Source, null);
                awaitingReload = true;
                Invalidate();
                Debug.Log("[FACS World Player] CyanEmu backup saved to " + backup);
                AssetDatabase.ImportAsset(Asset, ImportAssetOptions.ForceUpdate);
            } catch (Exception e) {
                EditorUtility.DisplayDialog("CyanEmu bridge", e.Message +
                    (File.Exists(backup) ? "\nBackup: " + backup : ""), "OK");
            } finally {
                if (temp != null && File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
