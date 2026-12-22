#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FACS.WorldPlayer.Editor
{
    // Local world launch extension for FACS Utilities 25.5.27.
    // Distributed under the package's original Open Software License 3.0.
    [InitializeOnLoad]
    internal static class FACSWorldPlayLauncher
    {
        private const string Prefix = "[FACS World Play] ";
        private const string PathKey = "FACS.WorldPlay.PendingBundle";
        private const string SceneKey = "FACS.WorldPlay.PendingScene";
        // Editor-only handshake with CyanEmu. Remains valid after pending request is consumed.
        private const string TargetKey = "FACS.WorldPlay.TargetScene";
        private const string ReadyKey = "FACS.WorldPlay.Ready";
        private static bool queued;
        private const string SdkKey = "FACS.WorldPlay.SDK";
        private const string UnknownScene = "__FACS_PENDING_SCENE__";
        // FACS internals are editor-only. Resolve them without changing the host assembly.
        private const System.Reflection.BindingFlags HostFlags = System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        private static readonly Type Loader = FACSSdkProbe.Find("FACS01.Utilities.FACSLoadBundle");
        private static readonly Type LoaderData = FACSSdkProbe.Find("FACS01.Utilities.FACSLoadBundleData");
        private static readonly System.Reflection.FieldInfo Pending = Loader?.GetField("ProcessingBundleEntries", HostFlags);
        private static readonly System.Reflection.MethodInfo Save = LoaderData?.GetMethod("SaveData", HostFlags, null, Type.EmptyTypes, null);
        private static readonly bool LegacyPlayer = FACSSdkProbe.Find("FACS01.Utilities.FACSWorldPlayLauncher") != null;

        internal static string HostError() {
            if (LegacyPlayer)
                return "Replace the bundled World Player fork with upstream FACS Utilities before using this extension.";
            if (Loader == null || LoaderData == null)
                return "Install FACS Utilities 25.5.27 before opening World Player.";
            if (Save == null || Pending == null || !typeof(System.Collections.ICollection).IsAssignableFrom(Pending.FieldType))
                return "Incompatible FACS bundle loader. Use FACS Utilities 25.5.27.";
            return null;
        }
        internal static bool LoaderBusy() {
            return HostError() != null || !(Pending.GetValue(null) is System.Collections.ICollection entries) || entries.Count != 0;
        }
        private static AssetBundle bundle;
        private static AsyncOperation sceneOperation;
        private static string requestedScene;

        internal static bool IsQueued => queued ||
            !string.IsNullOrEmpty(SessionState.GetString(PathKey, ""));

        static FACSWorldPlayLauncher()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeAssemblyReload;
            // Covers reinitialization of the editor assembly during the transition.
            if (EditorApplication.isPlaying && IsQueued)
                EditorApplication.delayCall += StartPending;
        }

        internal static void QueueChecked(string source, string scenePath, FACSSdkResult result)
        {
            if (IsQueued || EditorApplication.isPlayingOrWillChangePlaymode || LoaderBusy()) return;
            string reason=FACSSdkProbe.BlockReason(result, true);
            if(!string.IsNullOrEmpty(reason)) { Debug.LogError(Prefix+reason); return; }
            if (!File.Exists(source)) return;
            string fullPath=Path.GetFullPath(source);
            queued=true;
            EditorApplication.delayCall += () => RequestPlay(fullPath, scenePath, result.sdk);
        }

        private static void RequestPlay(string source, string scenePath, string sdk)
        {
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode ||
                    EditorApplication.isCompiling || LoaderBusy())
                    return;

                // A normal scene reload is required so Stop returns the editor's
                // original scene setup. CyanEmu also uses a static constructor for SDK hooks.
                if (EditorSettings.enterPlayModeOptionsEnabled &&
                    (EditorSettings.enterPlayModeOptions & (EnterPlayModeOptions.DisableSceneReload |
                        EnterPlayModeOptions.DisableDomainReload)) != 0)
                {
                    EditorUtility.DisplayDialog("FACS World Play",
                        "Enable Reload Scene and Reload Domain in Project Settings > Editor > Enter Play Mode Options, then try again.", "OK");
                    return;
                }

                if (sdk == "SDK2") {
                    string reason = CyanEmuBridgeInstaller.Check(true);
                    if (!string.IsNullOrEmpty(reason)) {
                        EditorUtility.DisplayDialog("FACS World Play", reason, "OK");
                        return;
                    }
                }
                if (sdk=="SDK3") {
                    string settingsBlock = FACSClientSimProjectPreflight.BlockReason(true);
                    if (!string.IsNullOrEmpty(settingsBlock)) {
                        Debug.LogWarning(Prefix + settingsBlock);
                        EditorUtility.DisplayDialog("FACS World Play", settingsBlock + "\nOpen World Player and apply/recheck VRChat project settings before starting.", "OK");
                        return;
                    }
                    var descriptor=FACSSdkProbe.Find("VRC.SDK3.Components.VRCSceneDescriptor");
                    var udon=FACSSdkProbe.Find("VRC.Udon.UdonBehaviour");
                    if (SceneManager.sceneCount!=1 || UnityEngine.Object.FindObjectsOfType(descriptor,true).Length>0 || UnityEngine.Object.FindObjectsOfType(udon,true).Length>0) {
                        EditorUtility.DisplayDialog("FACS World Play", "SDK3 preview requires one empty bootstrap scene without a world descriptor or Udon. Open a new empty scene first.", "OK"); return;
                    }
                }
                if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    return;

                if (!File.Exists(source))
                    throw new FileNotFoundException("Bundle is no longer available", source);

                Save.Invoke(null, null);
                // The old FACS preloaded handle is released by its normal
                // ExitingEditMode handler. Preserve only paths across domain reload.
                SessionState.SetString(PathKey, source);
                SessionState.SetString(SceneKey, scenePath);
                SessionState.SetString(TargetKey, string.IsNullOrEmpty(scenePath)?UnknownScene:scenePath);
                SessionState.SetString(SdkKey,sdk);
                SessionState.SetBool(ReadyKey, false);
                Debug.Log(Prefix + "Queued " + source + " :: " + scenePath);
                EditorApplication.EnterPlaymode();
            }
            catch (Exception ex)
            {
                ClearPending();
                ClearHandshake();
                Debug.LogError(Prefix + ex);
            }
            finally { queued = false; }
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
                EditorApplication.delayCall += StartPending;
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                ClearPending();
                ClearHandshake();
                EditorApplication.delayCall -= StartPending;
                EditorApplication.update -= PollScene;
                // Don't unload a bundle while Unity is still reading its scene.
                if (sceneOperation == null || sceneOperation.isDone)
                    ReleaseBundle();
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                ClearPending();
                ClearHandshake();
                EditorApplication.delayCall -= StartPending;
                EditorApplication.update -= PollScene;
                sceneOperation = null;
                requestedScene = null;
                ReleaseBundle();
                queued = false;
            }
        }

        private static void StartPending()
        {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling)
                return;
            string source = SessionState.GetString(PathKey, "");
            string scenePath = SessionState.GetString(SceneKey, "");
            if (string.IsNullOrEmpty(source)) return;
            // Consume once even if both initialization and mode callbacks fire.
            ClearPending();
            try
            {
                Debug.Log(Prefix + "Opening local bundle in Play Mode: " + source);
                bundle = AssetBundle.LoadFromFile(source);
                if (!bundle)
                    throw new InvalidOperationException("AssetBundle.LoadFromFile returned null. Check the original FACS bundle was unloaded and the build platform matches.");
                if (!bundle.isStreamedSceneAssetBundle) throw new InvalidOperationException("Not a streamed scene bundle");
                var scenes=bundle.GetAllScenePaths();
                if (string.IsNullOrEmpty(scenePath)) {
                    if(scenes.Length!=1) throw new InvalidOperationException("Bundle must contain exactly one scene for path-only launch. Found "+scenes.Length);
                    scenePath=scenes[0];
                }
                if (Array.IndexOf(scenes, scenePath) < 0)
                    throw new InvalidOperationException("The selected scene is not in this bundle: " + scenePath);

                requestedScene = scenePath;
                SessionState.SetString(TargetKey,scenePath);
                if (SessionState.GetString(SdkKey, "") == "SDK3") FACSClientSimBridge.PrepareTarget();
                sceneOperation = SceneManager.LoadSceneAsync(scenePath, LoadSceneMode.Single);
                if (sceneOperation == null)
                    throw new InvalidOperationException("LoadSceneAsync returned null: " + scenePath);
                sceneOperation.allowSceneActivation = true;
                EditorApplication.update -= PollScene;
                EditorApplication.update += PollScene;
            }
            catch (Exception ex) { Fail(ex); }
        }

        private static void PollScene()
        {
            if (sceneOperation == null || !sceneOperation.isDone) return;
            EditorApplication.update -= PollScene;
            sceneOperation = null;
            try
            {
                Scene scene = SceneManager.GetSceneByPath(requestedScene);
                if (!scene.IsValid() || !scene.isLoaded)
                    throw new InvalidOperationException("World scene did not become loaded: " + requestedScene);
                Scene active = SceneManager.GetActiveScene();
                if (active.handle != scene.handle)
                {
                    bool changed = SceneManager.SetActiveScene(scene);
                    active = SceneManager.GetActiveScene();
                    if (!changed && active.handle != scene.handle)
                        Debug.LogWarning(Prefix + "SetActiveScene returned false; keeping the loaded world. " +
                            "world=" + scene.path + " (" + scene.handle + ") active=" +
                            active.path + " (" + active.handle + ")");
                }
                var pipelineType=FACSSdkProbe.Find("VRC.Core.PipelineManager");
                if(pipelineType!=null) foreach (GameObject root in scene.GetRootGameObjects())
                    foreach (var pipeline in root.GetComponentsInChildren(pipelineType,true))
                        UnityEngine.Object.DestroyImmediate(pipeline);

                // Signal the exact loaded world, not the bootstrap scene, to the simulator.
                if (SessionState.GetString(SdkKey, "")=="SDK3" && !SessionState.GetBool("FACS.WorldPlay.ClientSimStarted",false))
                    throw new InvalidOperationException("ClientSim adapter did not initialize before Udon. See Editor.log");
                SessionState.SetString(TargetKey, scene.path);
                SessionState.SetBool(ReadyKey, true);
                Debug.Log(Prefix + "READY: " + scene.path +
                    "; active=" + SceneManager.GetActiveScene().path +
                    "; loadedScenes=" + SceneManager.sceneCount +
                    "; rootObjects=" + scene.rootCount);
                // Keep the bundle alive until Stop. No file is modified.
            }
            catch (Exception ex) { Fail(ex); }
        }

        private static void Fail(Exception ex)
        {
            Debug.LogError(Prefix + ex);
            FACSClientSimBridge.Cleanup();
            ClearPending();
            ClearHandshake();
            EditorApplication.update -= PollScene;
            if (sceneOperation == null || sceneOperation.isDone) ReleaseBundle();
            sceneOperation = null;
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
        }

        private static void ClearPending()
        {
            SessionState.EraseString(PathKey);
            SessionState.EraseString(SceneKey);
        }

        private static void ClearHandshake()
        {
            SessionState.EraseString(TargetKey);
            SessionState.EraseBool(ReadyKey);
            SessionState.EraseString(SdkKey);
            SessionState.EraseBool("FACS.WorldPlay.ClientSimStarted");
        }

        private static void BeforeAssemblyReload()
        {
            EditorApplication.update -= PollScene;
            // Never destroy scene assets on a hot reload. The editor owns their lifetime.
            if (sceneOperation == null || sceneOperation.isDone) ReleaseBundle();
        }

        private static void ReleaseBundle()
        {
            // The scene is destroyed by Unity on Stop. Unload(false) keeps any
            // still-referenced resources alive until that normal teardown.
            if (bundle) bundle.Unload(false);
            bundle = null;
        }
    }
}
#endif
