#if UNITY_EDITOR
using System;
using System.Threading;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace FACS.WorldPlayer.Editor
{
    // One UI; classification is independent of the Unity version and never loads a bundle in Edit Mode.
    [Serializable] internal sealed class FACSSdkEvidence { public string sdk, reason, node; public int count; }
    [Serializable] internal sealed class FACSSdkResult { public string sdk, platform; public FACSSdkEvidence[] evidence; public string[] errors; }
    internal static class FACSSdkProbe
    {
        internal static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);
        internal static string ProjectSdk {
            get {
                bool two = Find("VRCSDK2.VRC_SceneDescriptor") != null;
                bool three = Find("VRC.SDK3.Components.VRCSceneDescriptor") != null && Find("VRC.Udon.UdonBehaviour") != null;
                return two && three ? "MIXED" : two ? "SDK2" : three ? "SDK3" : "NONE";
            }
        }
        internal static string Root => Path.GetFullPath(Path.Combine(Application.dataPath,".."));
        internal static string BlockReason(FACSSdkResult result, bool freshSettings = false) {
            string hostError = FACSWorldPlayLauncher.HostError();
            if (hostError != null) return hostError;
            if (result == null) return "Inspecting bundle metadata";
            if (result.sdk == "MIXED") return "Both SDK2 and SDK3 components were found. Playback is blocked.";
            if (result.sdk != "SDK2" && result.sdk != "SDK3") return "World SDK could not be determined from the serialized components. Playback is blocked.";
            if (result.platform != "WINDOWS") return "Only Windows bundles are supported";
            if (result.sdk != ProjectSdk)
                return result.sdk == "SDK2" ? "This SDK2 world requires a separate SDK2 project with CyanEmu 0.3.10. Play is blocked." :
                    "This SDK3 world requires an SDK3 Worlds project with ClientSim.";
            if (result.sdk == "SDK2") return CyanEmuBridgeInstaller.Check(freshSettings);
            string bridge = FACSClientSimBridge.BlockReason();
            return string.IsNullOrEmpty(bridge) ? FACSClientSimProjectPreflight.BlockReason(freshSettings) : bridge;
        }
    }

    // Use the SDK's own validators and setup methods. No SDK or bundle file edits.
    internal static class FACSClientSimProjectPreflight
    {
        internal sealed class State {
            internal bool Layers, Collision;
            internal string Error;
        }
        private sealed class Api {
            internal MethodInfo CheckLayers, CheckCollision, SetLayers, SetCollision;
        }
        private static Api api;
        private static State cached;
        private static double checkedAt;
        internal static void Invalidate() { cached = null; }
        private static MethodInfo Method(Type t, string name, Type returns) {
            var m = t.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, Type.EmptyTypes, null);
            if (m == null || m.ReturnType != returns || m.ContainsGenericParameters)
                throw new MissingMethodException(t.FullName, name + "() : " + returns.Name);
            return m;
        }
        private static Api Resolve() {
            if (api != null) return api;
            // ClientSim source imports VRC.SDKBase; the implementation is in the SDK editor DLL.
            // Resolve by actual API signature, not a particular SDK release or DLL hash.
            var candidates = new System.Collections.Generic.List<Api>();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) {
                string name = assembly.GetName().Name;
                if (!name.StartsWith("VRC", StringComparison.Ordinal)) continue;
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                catch (NotSupportedException) { continue; }
                foreach (var t in types) {
                    if (t == null || t.Name != "UpdateLayers") continue;
                    try {
                        candidates.Add(new Api {
                            CheckLayers = Method(t, "AreLayersSetup", typeof(bool)),
                            CheckCollision = Method(t, "IsCollisionLayerMatrixSetup", typeof(bool)),
                            SetLayers = Method(t, "SetupEditorLayers", typeof(void)),
                            SetCollision = Method(t, "SetupCollisionLayerMatrix", typeof(void))
                        });
                    } catch (MissingMethodException) { }
                }
            }
            if (candidates.Count != 1)
                throw new InvalidOperationException("Expected one compatible SDK UpdateLayers API; found " + candidates.Count + ". Use the VRChat SDK Control Panel to inspect settings.");
            return api = candidates[0];
        }
        internal static State Check(bool fresh = false) {
            if (!fresh && cached != null && EditorApplication.timeSinceStartup - checkedAt < 1.0) return cached;
            var s = new State();
            try {
                var a = Resolve();
                s.Layers = (bool)a.CheckLayers.Invoke(null, null);
                // Match ClientSim: collision validation is meaningful only after layers are configured.
                s.Collision = s.Layers && (bool)a.CheckCollision.Invoke(null, null);
            } catch (Exception e) { s.Error = "VRChat project settings check failed: " + e.GetBaseException().Message; }
            checkedAt = EditorApplication.timeSinceStartup;
            return cached = s;
        }
        internal static string BlockReason(bool fresh = false) {
            var s = Check(fresh);
            if (s.Error != null) return s.Error;
            if (!s.Layers || !s.Collision) return "VRChat layers / collision matrix not configured. Apply SDK project settings in Edit Mode.";
            return "";
        }
        internal static void Apply() {
            if (FACSSdkProbe.ProjectSdk != "SDK3" || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.isCompiling || FACSWorldPlayLauncher.IsQueued) return;
            var before = Check(true);
            if (before.Error != null || (before.Layers && before.Collision)) return;
            if (!EditorUtility.DisplayDialog("Apply VRChat project settings",
                "This invokes the installed SDK's own layer and collision setup. Custom layers may move and existing GameObject layer assignments may need correction. Project settings will be backed up first. Continue?", "Apply", "Cancel")) return;
            string backup = null;
            try {
                var a = Resolve();
                backup = Path.Combine(FACSSdkProbe.Root, "FACS_Universal_Backups", "project-settings-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff"));
                // Unity stores 3D physics settings in DynamicsManager.asset; also preserve alternate/2D settings if present.
                foreach (string file in new [] { "TagManager.asset", "DynamicsManager.asset", "PhysicsManager.asset", "Physics2DSettings.asset" }) {
                    string src = Path.Combine(FACSSdkProbe.Root, "ProjectSettings", file);
                    if (!File.Exists(src)) {
                        if (file == "TagManager.asset" || file == "DynamicsManager.asset") throw new FileNotFoundException("Required settings backup input missing", src);
                        continue;
                    }
                    string dst = Path.Combine(backup, "ProjectSettings", file);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(src, dst, false);
                }
                Debug.Log("[FACS Project Setup] Backup: " + backup);
                if (!before.Layers) a.SetLayers.Invoke(null, null);
                if (!(bool)a.CheckLayers.Invoke(null, null)) throw new InvalidOperationException("SDK layer setup did not pass validation");
                if (!(bool)a.CheckCollision.Invoke(null, null)) a.SetCollision.Invoke(null, null);
                var after = Check(true);
                if (after.Error != null || !after.Layers || !after.Collision)
                    throw new InvalidOperationException(after.Error ?? "SDK collision setup did not pass validation");
                Debug.Log("[FACS Project Setup] VRChat layers and collision matrix: PASS");
            } catch (Exception e) {
                Invalidate();
                Debug.LogError("[FACS Project Setup] " + e.GetBaseException().Message + "; backup: " + (backup ?? "not created"));
                EditorUtility.DisplayDialog("FACS Project Setup", "Setup did not complete: " + e.GetBaseException().Message + "\nInspect the SDK Control Panel. Backup: " + (backup ?? "not created"), "OK");
            }
        }
    }

    internal sealed class FACSUniversalWorldPlayer : EditorWindow
    {
        [SerializeField] private string path = "";
        [SerializeField] private FACSSdkResult result;
        [SerializeField] private long size, stamp;
        private string status = "Select a local world (.vrcw)";
        private CancellationTokenSource scan;
        private bool inspecting => scan != null;
        private Vector2 scroll;

        [MenuItem("FACS Utils/Asset Bundle/World Player", false, 1100)]
        private static void Open() => GetWindow<FACSUniversalWorldPlayer>("World Player");

        private async void Choose()
        {
            string selected = EditorUtility.OpenFilePanel("Local VRChat world", "", "vrcw");
            if (string.IsNullOrEmpty(selected)) return;
            path = selected;
            result = null;
            status = "Reading world metadata...";
            var job = scan = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            Repaint();
            try {
                var f = new FileInfo(selected);
                size = f.Length;
                stamp = f.LastWriteTimeUtc.Ticks;
                var token = job.Token;
                var found = await Task.Run(() => WorldMetadata.Inspect(selected, token), token);
                token.ThrowIfCancellationRequested();
                if (scan == job && this) result = found;
            } catch (OperationCanceledException) {
                status = "Inspection cancelled or timed out.";
            } catch (Exception e) {
                status = e.GetBaseException().Message;
            } finally {
                if (scan == job) scan = null;
                job.Dispose();
                if (this) Repaint();
            }
        }
        private void OnEnable() {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(result?.sdk)) result = null;
        }
        private void OnDisable() { scan?.Cancel(); }
        private void OnFocus() { FACSClientSimProjectPreflight.Invalidate(); CyanEmuBridgeInstaller.Invalidate(); }
        private void OnInspectorUpdate() { Repaint(); }
        private void OnGUI() {
            using (var view = new EditorGUILayout.ScrollViewScope(scroll)) {
                scroll = view.scrollPosition;
                DrawPlayer();
            }
        }
        private void DrawPlayer() {
            EditorGUILayout.LabelField("FACS World Player — 0.5.7 preview 3", EditorStyles.boldLabel);
            string hostError = FACSWorldPlayLauncher.HostError();
            if (hostError != null) {
                EditorGUILayout.HelpBox(hostError, MessageType.Warning);
                return;
            }
            bool busy = EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || FACSWorldPlayLauncher.IsQueued;
            using (new EditorGUI.DisabledScope(busy)) {
                if (inspecting) {
                    if (GUILayout.Button("Cancel inspection")) scan.Cancel();
                } else if (GUILayout.Button("Select world (.vrcw)")) Choose();
            }
            EditorGUILayout.SelectableLabel(path, GUILayout.Height(18));
            string project = FACSSdkProbe.ProjectSdk;
            string sdk = result?.sdk;
            EditorGUILayout.LabelField("World SDK", sdk ?? (inspecting ? "Inspecting..." : "—"));
            EditorGUILayout.LabelField("Project SDK", project);
            if (sdk == "SDK2" || sdk == "SDK3")
                EditorGUILayout.LabelField("Required emulator", sdk == "SDK2" ? "CyanEmu 0.3.10" : "ClientSim");
            string block = result == null ? status : FACSWorldPlayLauncher.LoaderBusy() ?
                "Wait for FACS to finish loading bundles." : FACSSdkProbe.BlockReason(result);
            bool ready = result != null && string.IsNullOrEmpty(block);
            EditorGUILayout.HelpBox(ready ? "Ready for local playback." : block,
                ready || result == null ? MessageType.Info : MessageType.Warning);
            if (sdk == "SDK2" && project == "SDK2" && block == CyanEmuBridgeInstaller.NeedsPatch) {
                using (new EditorGUI.DisabledScope(busy)) {
                    if (GUILayout.Button("Apply CyanEmu bridge")) {
                        CyanEmuBridgeInstaller.Apply();
                        GUIUtility.ExitGUI();
                    }
                }
            }
            if (sdk == "SDK3" && project == "SDK3" && result.platform == "WINDOWS") {
                var setup = FACSClientSimProjectPreflight.Check();
                EditorGUILayout.LabelField("VRChat layers", setup.Error != null ? "Unknown" : setup.Layers ? "Ready" : "Setup required");
                EditorGUILayout.LabelField("Collision matrix", setup.Error != null ? "Unknown" : !setup.Layers ? "Setup layers first" : setup.Collision ? "Ready" : "Setup required");
                if (setup.Error != null) EditorGUILayout.HelpBox(setup.Error, MessageType.Warning);
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || inspecting || FACSWorldPlayLauncher.IsQueued)) {
                    if (setup.Error == null && (!setup.Layers || !setup.Collision)) {
                        if (GUILayout.Button("Apply VRChat layers & collision settings")) { FACSClientSimProjectPreflight.Apply(); GUIUtility.ExitGUI(); }
                    }
                    if (GUILayout.Button("Recheck project settings")) FACSClientSimProjectPreflight.Check(true);
                }
            }
            if(result?.errors!=null) foreach(string e in result.errors) EditorGUILayout.LabelField(e, EditorStyles.wordWrappedLabel);
            if(result?.evidence!=null) foreach(var e in result.evidence) EditorGUILayout.LabelField(e.reason+" ×"+e.count);
            using(new EditorGUI.DisabledScope(busy || inspecting || !ready)) {
                if(GUILayout.Button("Play World",GUILayout.Height(32))) {
                    var f=new FileInfo(path);
                    if(!f.Exists || f.Length!=size || f.LastWriteTimeUtc.Ticks!=stamp) {result=null;status="File changed; select it again";return;}
                    FACSWorldPlayLauncher.QueueChecked(path,"",result);
                }
            }
        }
    }
}
#endif
