#if UNITY_EDITOR
using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace FACS.WorldPlayer.Editor
{
    // No compile-time SDK dependency, no SDK source edits or persistent setting edits.
    // The test override is scoped to the empty bootstrap scene in a FACS launch only.
    [InitializeOnLoad]
    internal static class FACSClientSimBridge
    {
        private const string Prefix = "[FACS ClientSim] ";
        private const string SdkKey = "FACS.WorldPlay.SDK";
        private const string TargetKey = "FACS.WorldPlay.TargetScene";
        private const string StartedKey = "FACS.WorldPlay.ClientSimStarted";
        private const string NS = "VRC.SDK3.ClientSim.";
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static Contract api;
        private static bool overrideOwned, armed;
        private static string earlyFailure;
        private static UnityAction<Scene, LoadSceneMode> originalUdon;
        private static object manager;

        private sealed class Replay
        {
            internal Type Component, Helper;
            internal MethodInfo Init;
            internal bool OnSyncManager;
        }
        private sealed class Contract
        {
            internal Type Settings, Udon, UdonClientManager;
            internal MethodInfo Begin, End, InTest, Start, After, HasInstance, GetInstance, GetSync;
            internal PropertyInfo SettingsInstance, UdonInstance, UdonOnInit;
            internal MemberInfo DescriptorInstance, NetworkObject;
            internal PropertyInfo NetworkCollection, UdonInitialized;
            internal Type UdonBehaviour;
            internal FieldInfo Enable, SceneLoaded;
            internal Replay[] Replays;
        }
        private static Type TypeOf(string name) => FACSSdkProbe.Find(name) ?? throw new MissingMemberException(name);
        private static MethodInfo Method(Type t, string name, BindingFlags flags, Type result, params Type[] args)
        {
            var m = t.GetMethod(name, flags, null, args, null);
            if (m == null || m.ReturnType != result) throw new MissingMethodException(t.FullName, name);
            return m;
        }
        private static PropertyInfo Property(Type t, string name, Type result)
        {
            var p = t.GetProperty(name, Static);
            if (p == null || p.PropertyType != result || p.GetGetMethod(true) == null) throw new MissingMemberException(t.FullName, name);
            return p;
        }
        private static Replay ReplayOf(string component, string helper, string init, Type syncManager = null)
        {
            var c = TypeOf(component); var h = TypeOf(NS + helper);
            if (!typeof(Component).IsAssignableFrom(c) || !typeof(Component).IsAssignableFrom(h)) throw new InvalidOperationException("Invalid replay component contract: " + helper);
            return new Replay { Component = c, Helper = h, OnSyncManager = syncManager != null,
                Init = Method(syncManager ?? h, init, syncManager != null ? Instance : Static, typeof(void), c) };
        }
        private static Contract Resolve()
        {
            var l = TypeOf(NS + "ClientSimRuntimeLoader");
            // Avoid double hooks when an older source-patched adapter is still installed.
            if (l.GetMethod("FACSAdapterVersion", Static) != null) throw new InvalidOperationException("Legacy FACS source patch detected; restore original SDK files first");
            var s = TypeOf(NS + "ClientSimSettings"); var m = TypeOf(NS + "ClientSimMain");
            var u = TypeOf("VRC.Udon.UdonManager"); var d = TypeOf("VRC.SDKBase.VRC_SceneDescriptor");
            var dispatcher = TypeOf(NS + "ClientSimEventDispatcher");
            var iface = TypeOf(NS + "IClientSimEventDispatcher");
            var sync = TypeOf(NS + "ClientSimSyncedObjectManager");
            var syncIface = TypeOf(NS + "IClientSimSyncedObjectManager");
            if (m.GetMethod("FACSReplayWorldAwake", Instance) != null || u.GetField("FACSBeforeSceneUdon", Static) != null)
                throw new InvalidOperationException("Legacy or partial FACS source patch detected; restore original SDK files first");
            var a = new Contract { Settings = s, Udon = u, UdonClientManager = TypeOf(NS + "ClientSimUdonManager") };
            a.UdonOnInit = TypeOf("VRC.Udon.UdonBehaviour").GetProperty("OnInit", Static);
            if (a.UdonOnInit == null || !typeof(Delegate).IsAssignableFrom(a.UdonOnInit.PropertyType) || a.UdonOnInit.GetGetMethod(true) == null)
                throw new MissingMemberException("UdonBehaviour.OnInit delegate");
            a.Begin = Method(l,"BeginUnityTesting",Static,typeof(void),s,dispatcher);
            a.End = Method(l,"EndUnityTesting",Static,typeof(void));
            a.InTest = Method(l,"IsInUnityTest",Static,typeof(bool));
            a.Start = Method(l,"StartClientSim",Static,typeof(void),s,iface);
            a.After = Method(l,"OnAfterSceneLoad",Static,typeof(void));
            a.HasInstance = Method(m,"HasInstance",Static,typeof(bool));
            a.GetInstance = Method(m,"TryGetInstance",Static,typeof(bool),m.MakeByRefType());
            a.GetSync = Method(m,"GetSyncedObjectManager",Instance,syncIface);
            a.SettingsInstance = Property(s,"Instance",s);
            a.UdonInstance = Property(u,"Instance",u);
            a.Enable = s.GetField("enableClientSim",Instance);
            if (a.Enable == null || a.Enable.FieldType != typeof(bool) || a.Enable.IsInitOnly || s.GetConstructor(Type.EmptyTypes) == null) throw new MissingMemberException(s.FullName,"enableClientSim / constructor");
            a.DescriptorInstance = (MemberInfo)d.GetProperty("Instance",Static) ?? d.GetField("Instance",Static);
            if (a.DescriptorInstance == null) throw new MissingMemberException(d.FullName,"Instance");
            // Resolve the collection from the loaded descriptor's actual contract.
            // Its interface and element type may live in different SDK namespaces.
            ResolveNetwork(a, d);
            a.UdonBehaviour = TypeOf("VRC.Udon.UdonBehaviour");
            a.UdonInitialized = a.UdonBehaviour.GetProperty("IsInitialized",Instance);
            if (a.UdonInitialized != null && (a.UdonInitialized.PropertyType != typeof(bool) || a.UdonInitialized.GetGetMethod(true) == null)) a.UdonInitialized = null;
            Method(u,"OnSceneLoaded",Instance,typeof(void),typeof(Scene),typeof(LoadSceneMode));
            a.SceneLoaded = typeof(SceneManager).GetField("sceneLoaded",Static);
            if (a.SceneLoaded == null || a.SceneLoaded.FieldType != typeof(UnityAction<Scene, LoadSceneMode>)) throw new MissingMemberException("SceneManager.sceneLoaded backing delegate");
            a.Replays = new[] {
                ReplayOf("VRC.SDKBase.VRC_Pickup","ClientSimPickupHelper","InitializePickup"),
                ReplayOf("VRC.SDKBase.VRCStation","ClientSimStationHelper","InitializeStations"),
                ReplayOf("VRC.SDK3.Components.VRCObjectSync","ClientSimObjectSyncHelper","InitializeObjectSync",sync),
                ReplayOf("VRC.SDKBase.VRC_SpatialAudioSource","ClientSimSpatialAudioHelper","InitializeAudio")
            };
            return a;
        }
        private static bool IsReadableInstanceProperty(PropertyInfo p)
        {
            var getter = p?.GetGetMethod(true);
            return getter != null && !getter.IsStatic && p.GetIndexParameters().Length == 0;
        }
        private static void ResolveNetwork(Contract a, Type descriptor)
        {
            // Both tested ClientSim sources access this member on VRC_SceneDescriptor.
            // Prefer that exact public member, then allow an explicit interface implementation.
            var collection = descriptor.GetProperty("NetworkIDCollection", BindingFlags.Public | BindingFlags.Instance);
            if (collection == null) {
                var candidates = descriptor.GetInterfaces()
                    .SelectMany(t => t.GetProperties())
                    .Where(p => p.Name == "NetworkIDCollection" && IsReadableInstanceProperty(p))
                    .Distinct().ToArray();
                if (candidates.Length != 1)
                    throw new MissingMemberException(descriptor.FullName, "unique NetworkIDCollection getter (found " + candidates.Length + ")");
                collection = candidates[0];
            }
            if (!IsReadableInstanceProperty(collection) || !typeof(IList).IsAssignableFrom(collection.PropertyType))
                throw new MissingMemberException(descriptor.FullName, "NetworkIDCollection readable IList; actual type: " + collection.PropertyType.FullName);
            // Derive the pair type from IList<T>, not a hardcoded SDK type name.
            var elementTypes = collection.PropertyType.GetInterfaces().Concat(new[] { collection.PropertyType })
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IList<>))
                .Select(t => t.GetGenericArguments()[0]).Distinct().ToArray();
            if (elementTypes.Length != 1)
                throw new InvalidOperationException("NetworkIDCollection requires one IList<T> element type; actual type: " + collection.PropertyType.FullName);
            var pair = elementTypes[0];
            a.NetworkCollection = collection;
            a.NetworkObject = (MemberInfo)pair.GetField("gameObject", Instance) ?? pair.GetProperty("gameObject", Instance);
            if (!(a.NetworkObject is FieldInfo nf && nf.FieldType == typeof(GameObject)) &&
                !(a.NetworkObject is PropertyInfo np && np.PropertyType == typeof(GameObject) && IsReadableInstanceProperty(np)))
                throw new MissingMemberException(pair.FullName, "gameObject: UnityEngine.GameObject");
        }
        internal static string BlockReason()
        {
            try {
                var a = Resolve(); var settings = a.SettingsInstance.GetValue(null);
                if (settings == null || !(bool)a.Enable.GetValue(settings)) return "Enable ClientSim in SDK settings";
                if ((bool)a.InTest.Invoke(null,null)) return "ClientSim already in a test session";
                return "";
            } catch(Exception e) { return "ClientSim runtime contract unavailable: " + e.GetBaseException().Message; }
        }
        private static bool Requested => SessionState.GetString(SdkKey, "") == "SDK3";
        static FACSClientSimBridge()
        {
            // InitializeOnLoad handles the editor-domain reload; the explicit runtime
            // stage is a second idempotent entry before BeforeSceneLoad callbacks.
            EditorApplication.playModeStateChanged += OnMode;
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
            if (Requested && EditorApplication.isPlayingOrWillChangePlaymode) ArmBootstrap();
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void EarlyRuntime() { if (Requested) ArmBootstrap(); }
        private static void ArmBootstrap()
        {
            if (armed || earlyFailure != null || !Requested) return;
            try {
                api = Resolve();
                if ((bool)api.InTest.Invoke(null,null)) throw new InvalidOperationException("Unexpected existing ClientSim test session");
                if ((bool)api.HasInstance.Invoke(null,null)) throw new InvalidOperationException("ClientSim started before bootstrap guard");
                var disabled = Activator.CreateInstance(api.Settings);
                api.Enable.SetValue(disabled,false);
                api.Begin.Invoke(null,new object[]{disabled,null});
                overrideOwned = true;
                if (!(bool)api.InTest.Invoke(null,null)) throw new InvalidOperationException("ClientSim bootstrap override not active");
                armed = true;
                Debug.Log(Prefix + "Bootstrap guard armed (temporary settings override)");
            } catch(Exception e) { earlyFailure=e.GetBaseException().Message; RestoreOverride(); Debug.LogError(Prefix + earlyFailure); }
        }
        private static Delegate[] Subscribers() => (api.SceneLoaded.GetValue(null) as Delegate)?.GetInvocationList() ?? Array.Empty<Delegate>();
        private static bool Same(Delegate x, Delegate y) => x.Equals(y);
        internal static void PrepareTarget()
        {
            if (earlyFailure != null) throw new InvalidOperationException(earlyFailure);
            if (!armed || !overrideOwned || !(bool)api.InTest.Invoke(null,null)) throw new InvalidOperationException("Early ClientSim bootstrap guard did not run; refusing late startup");
            if ((bool)api.HasInstance.Invoke(null,null)) throw new InvalidOperationException("Unexpected ClientSim instance in bootstrap scene");
            manager = api.UdonInstance.GetValue(null);
            if (!(manager is UnityEngine.Object obj) || !obj) throw new InvalidOperationException("UdonManager unavailable");
            var callback = Method(api.Udon,"OnSceneLoaded",Instance,typeof(void),typeof(Scene),typeof(LoadSceneMode));
            var original = (UnityAction<Scene, LoadSceneMode>)Delegate.CreateDelegate(typeof(UnityAction<Scene, LoadSceneMode>),manager,callback);
            var before = Subscribers();
            if (before.Count(x=>Same(x,original)) != 1) throw new InvalidOperationException("Expected exactly one Udon sceneLoaded subscription");
            originalUdon = original;
            // Preserve callback order: substitute the one Udon delegate in-place. No
            // arbitrary code is injected into SDK methods. Roll back on any failure.
            var wrapper = new UnityAction<Scene, LoadSceneMode>(BeforeUdon);
            try {
                foreach(var entry in before) SceneManager.sceneLoaded -= (UnityAction<Scene, LoadSceneMode>)entry;
                foreach(var entry in before) SceneManager.sceneLoaded += Same(entry,originalUdon) ? wrapper : (UnityAction<Scene, LoadSceneMode>)entry;
                var expected = before.Select(x=>Same(x,originalUdon)?(Delegate)wrapper:x).ToArray();
                if (!Subscribers().SequenceEqual(expected)) throw new InvalidOperationException("Could not preserve sceneLoaded callback order");
            } catch {
                foreach(var entry in Subscribers()) SceneManager.sceneLoaded -= (UnityAction<Scene, LoadSceneMode>)entry;
                foreach(var entry in before) SceneManager.sceneLoaded += (UnityAction<Scene, LoadSceneMode>)entry;
                originalUdon = null; throw;
            }
            Debug.Log(Prefix + "Udon sceneLoaded delegate wrapped before target load");
        }
        // A built world can retain network pairs for objects stripped at build time or
        // otherwise unresolved. ClientSim already drops them from its new idMap but
        // treats their presence as a fatal InvalidObject error. Preflight only these
        // null references; leave all valid IDs and other SDK checks untouched.
        private static void PrepareNetwork(object descriptor)
        {
            Debug.Log(Prefix + "Network contract: " + api.NetworkCollection.DeclaringType.FullName + "." + api.NetworkCollection.Name +
                "; pair=" + api.NetworkObject.DeclaringType.FullName + "; member=" + api.NetworkObject.Name);
            var raw = api.NetworkCollection.GetValue(descriptor);
            if (raw == null) { Debug.Log(Prefix + "Network preflight: empty collection; SDK will initialize it"); return; }
            var list = raw as IList ?? throw new InvalidOperationException("NetworkIDCollection is not IList");
            if (list.IsReadOnly || list.IsFixedSize) throw new InvalidOperationException("NetworkIDCollection is not mutable");
            var invalid = new List<int>();
            for (int i = 0; i < list.Count; i++) {
                var pair = list[i];
                if (pair == null) { invalid.Add(i); continue; }
                object value = api.NetworkObject is FieldInfo f ? f.GetValue(pair) : ((PropertyInfo)api.NetworkObject).GetValue(pair);
                if (value != null && !(value is GameObject)) throw new InvalidOperationException("Unexpected network GameObject type");
                if (!(value is GameObject go) || !go) invalid.Add(i);
            }
            int before = list.Count;
            // Validate every entry before changing the collection. Reverse removal
            // preserves order and every surviving pair, including its original ID.
            for (int i = invalid.Count - 1; i >= 0; i--) list.RemoveAt(invalid[i]);
            string summary = Prefix + "Network preflight: before=" + before + "; unresolved removed=" + invalid.Count + "; preserved=" + list.Count;
            if (invalid.Count > 0) Debug.LogWarning(summary + "; local simulation only, original missing network bindings not recovered");
            else Debug.Log(summary);
        }
        private static void ReportUdon(Scene scene)
        {
            int total=0, active=0, initialized=0, activeInitialized=0, missing=0;
            foreach(var root in scene.GetRootGameObjects()) {
                foreach(var tr in root.GetComponentsInChildren<Transform>(true))
                    missing += tr.gameObject.GetComponents<Component>().Count(c=>!c);
                foreach(var c in root.GetComponentsInChildren(api.UdonBehaviour,true)) {
                    if (!c) continue;
                    total++;
                    if (c.gameObject.activeInHierarchy) active++;
                    if (api.UdonInitialized != null && (bool)api.UdonInitialized.GetValue(c)) {
                        initialized++;
                        if (c.gameObject.activeInHierarchy) activeInitialized++;
                    }
                }
            }
            Debug.Log(Prefix + "Scene inventory: missing component slots=" + missing + "; Udon total=" + total + "; active=" + active +
                (api.UdonInitialized == null ? "; initialized=UNKNOWN" : "; initialized=" + initialized + "; active initialized=" + activeInitialized));
        }
        // FACS World Player 0.5.7 hotfix. The empty bootstrap has already run
        // UdonManager.Initialize. Reproduce the SDK's first-scene state only
        // while ClientSim spawns the local player's persistence objects.
        // Otherwise ConfigureObject registers them before OnSceneLoaded.
        private static void StartForScene(object udon, object settings)
        {
            var loaded = api.Udon.GetProperty("HasLoaded", Instance);
            if (loaded == null) {
                // Older SDKs without the player persistence gate.
                api.Start.Invoke(null, new object[]{settings, null});
                return;
            }
            if (loaded.PropertyType != typeof(bool) || loaded.GetGetMethod(true) == null ||
                loaded.GetIndexParameters().Length != 0 || !ReferenceEquals(udon, api.UdonInstance.GetValue(null)))
                throw new InvalidOperationException("Unexpected UdonManager.HasLoaded contract");
            bool previous = (bool)loaded.GetValue(udon);
            if (!previous) {
                api.Start.Invoke(null, new object[]{settings, null});
                return;
            }
            if (loaded.GetSetMethod(true) == null)
                throw new InvalidOperationException("Cannot defer ClientSim player Udon registration on this SDK");
            try {
                loaded.SetValue(udon, false);
                api.Start.Invoke(null, new object[]{settings, null});
            } finally {
                loaded.SetValue(udon, previous);
            }
        }
        private static void BeforeUdon(Scene scene, LoadSceneMode mode)
        {
            var original = originalUdon;
            if (original == null) return;
            if (!Requested || scene.path != SessionState.GetString(TargetKey,"")) { original(scene,mode); return; }
            try {
                RestoreSubscription();
                if (!scene.isLoaded || mode != LoadSceneMode.Single) throw new InvalidOperationException("Unexpected target scene state");
                if (SceneManager.GetActiveScene().handle != scene.handle && !SceneManager.SetActiveScene(scene)) throw new InvalidOperationException("Cannot activate target scene");
                object desc = api.DescriptorInstance is PropertyInfo p ? p.GetValue(null) : ((FieldInfo)api.DescriptorInstance).GetValue(null);
                if (!(desc is Component component) || !component || component.gameObject.scene.handle != scene.handle) throw new InvalidOperationException("Target scene descriptor missing or not selected");
                RestoreOverride();
                if (overrideOwned || (bool)api.InTest.Invoke(null,null)) throw new InvalidOperationException("Could not end bootstrap override");
                var settings = api.SettingsInstance.GetValue(null);
                if (settings == null || !(bool)api.Enable.GetValue(settings)) throw new InvalidOperationException("ClientSim disabled");
                PrepareNetwork(desc);
                StartForScene(original.Target, settings);
                if (!EditorApplication.isPlayingOrWillChangePlaymode || !EditorApplication.isPlaying)
                    throw new InvalidOperationException("ClientSim requested Play Mode exit during startup; inspect preceding SDK errors");
                var args = new object[]{null};
                if (!(bool)api.GetInstance.Invoke(null,args) || !(args[0] is UnityEngine.Object inst) || !inst) throw new InvalidOperationException("ClientSim did not create an instance");
                // Reuse compiled SDK post-start method, including its own feature flags.
                api.After.Invoke(null,null);
                var onInit = api.UdonOnInit.GetValue(null) as Delegate;
                if (onInit == null || onInit.GetInvocationList().Count(x=>x.Target != null && api.UdonClientManager.IsInstanceOfType(x.Target) && x.Method.Name == "InitUdon") != 1)
                    throw new InvalidOperationException("ClientSim Udon initialization hook missing or duplicated");
                var sync = api.GetSync.Invoke(inst,null);
                if (sync == null) throw new InvalidOperationException("ClientSim sync manager not initialized");
                foreach(var replay in api.Replays) {
                    int count = 0;
                    foreach(var root in scene.GetRootGameObjects()) foreach(var candidate in root.GetComponentsInChildren(replay.Component,true)) {
                        if (!candidate || !candidate.gameObject.activeInHierarchy || candidate.GetComponent(replay.Helper)) continue;
                        replay.Init.Invoke(replay.OnSyncManager?sync:null,new object[]{candidate}); count++;
                    }
                    Debug.Log(Prefix + "Replay " + replay.Helper.Name + ": " + count);
                }
                Debug.Log(Prefix + "Hooks installed before Udon scene initialization: " + scene.path);
                original(scene,mode);
                if (!EditorApplication.isPlayingOrWillChangePlaymode || !EditorApplication.isPlaying)
                    throw new InvalidOperationException("Play Mode exit requested during Udon initialization");
                ReportUdon(scene);
                SessionState.SetBool(StartedKey,true);
                Debug.Log(Prefix + "Original Udon sceneLoaded callback completed");
            } catch(Exception e) {
                SessionState.SetBool(StartedKey,false); RestoreOverride();
                Debug.LogError(Prefix + e.GetBaseException());
                EditorApplication.ExitPlaymode();
            }
        }
        private static void RestoreSubscription()
        {
            if (originalUdon == null) return;
            var original = originalUdon;
            var wrapper = new UnityAction<Scene, LoadSceneMode>(BeforeUdon);
            var before = Subscribers();
            // Restore in the original slot, preserving any other subscribers added since preparation.
            if (before.Count(x=>Same(x,wrapper)) != 1 || before.Any(x=>Same(x,original))) throw new InvalidOperationException("Udon sceneLoaded subscription changed unexpectedly");
            foreach(var entry in before) SceneManager.sceneLoaded -= (UnityAction<Scene, LoadSceneMode>)entry;
            foreach(var entry in before) SceneManager.sceneLoaded += Same(entry,wrapper)?original:(UnityAction<Scene, LoadSceneMode>)entry;
            originalUdon = null; manager = null;
        }
        private static void RestoreOverride()
        {
            if (!overrideOwned) return;
            try { api.End.Invoke(null,null); overrideOwned=false; }
            catch(Exception e) { Debug.LogError(Prefix + "Could not end temporary override: " + e.GetBaseException().Message); }
        }
        internal static void Cleanup()
        {
            try { RestoreSubscription(); }
            catch(Exception e) {
                Debug.LogError(Prefix + e.GetBaseException().Message);
                SceneManager.sceneLoaded -= BeforeUdon;
                if(originalUdon != null && originalUdon.Target is UnityEngine.Object target && target && !Subscribers().Any(x=>Same(x,originalUdon))) SceneManager.sceneLoaded += originalUdon;
                originalUdon=null; manager=null;
            }
            RestoreOverride(); armed=false; earlyFailure=null;
        }
        private static void OnMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode) Cleanup();
        }
    }
}
#endif
