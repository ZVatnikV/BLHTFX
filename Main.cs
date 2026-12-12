// BLHTFX - Copyright (c) 2026 Hanchik
// Licensed under the MIT License (see LICENSE). Free to use, modify and redistribute
// anywhere, as long as this copyright notice crediting Hanchik is kept.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;

[assembly: MelonInfo(typeof(BLHTFX.Main), "BLHTFX", BLHTFX.Main.Version, "Hanchik")]
[assembly: MelonGame("Stress Level Zero", "BONELAB")]
[assembly: MelonOptionalDependencies("LabFusion")]

namespace BLHTFX
{
    /// <summary>
    /// BONELAB Hotfix (11.12.2026 update): the game's UltEvents got a type blacklist that also
    /// broke legacy "code" weapons/magazines in mod packs. This mod re-allows only the harmless
    /// pieces those packs need and keeps every dangerous API blocked.
    /// </summary>
    public class Main : MelonMod
    {
        public const string Version = "1.1.3";
        internal static MelonLogger.Instance Log;
        private static MelonPreferences_Entry<bool> _fusionSync;
        private static MelonPreferences_Entry<bool> _enabled;
        private static MelonPreferences_Entry<bool> _logBlocked;
        private static MelonPreferences_Entry<string> _extra;

        private static readonly ConcurrentDictionary<IntPtr, bool> _verdictCache = new();
        private static readonly ConcurrentDictionary<string, byte> _loggedBlocked = new();
        private static Il2CppSystem.Reflection.MethodInfo _reflectorsGetType2;
        private static int _reallowed, _deserialized, _getTypeRedirects;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            var cat = MelonPreferences.CreateCategory("BLHTFX", "BLHTFX");
            _enabled = cat.CreateEntry("Enabled", true, "Enabled");
            _logBlocked = cat.CreateEntry("LogBlocked", true, "Log every type the game still blocks (once per type)");
            _extra = cat.CreateEntry("ExtraAllowedTypes", "",
                "Comma separated extra types or Namespace.* to re-allow. Dangerous namespaces (IO, Process, Net, Reflection...) are always refused.");
            _fusionSync = cat.CreateEntry("FusionSync", true, "Sync gun state changed by pack UltEvents (fire mode, suppressor, sounds) in Fusion and warn about players without BLHTFX");
            Policy.LoadUserList(_extra.Value, s => Log.Warning(s));

            if (!_enabled.Value) { Log.Msg("Disabled in MelonPreferences."); return; }

            try { Apply(); }
            catch (Exception e) { Log.Error("Failed to apply patches: " + e); }
        }

        public override void OnLateInitializeMelon()
        {
            if (!_enabled.Value || !_fusionSync.Value) return;
            if (!RegisteredMelons.Any(m => m.Info.Name == "LabFusion")) return;
            try { StartFusion(); }
            catch (Exception e) { Log.Warning("Fusion sync not started: " + e.Message); }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void StartFusion() => FusionSync.Init(HarmonyInstance);

        private void Apply()
        {
            Assembly ult;
            try { ult = Assembly.Load("Il2CppUltEvents"); }
            catch (Exception e) { Log.Error("Il2CppUltEvents not found: " + e.Message); return; }

            var blacklist = ult.GetType("Il2CppUltEvents.Blacklist");
            var reflectors = ult.GetType("Il2CppUltEvents.Reflectors");
            var persistentCall = ult.GetType("Il2CppUltEvents.PersistentCall");

            if (blacklist == null)
            {
                Log.Msg("UltEvents.Blacklist not present: this game build has no blacklist, nothing to fix.");
                return;
            }

            int ok = 0;
            var post = new HarmonyMethod(typeof(Main).GetMethod(nameof(IsAllowedPostfix), BindingFlags.NonPublic | BindingFlags.Static));
            foreach (var m in blacklist.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                         .Where(m => (m.Name == "IsAllowed" || m.Name == "TypeAllowed") && m.ReturnType == typeof(bool)
                                     && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(Il2CppSystem.Type)))
            {
                HarmonyInstance.Patch(m, postfix: post);
                ok++;
            }

            if (reflectors != null)
            {
                var deser = reflectors.GetMethod("LegacyDeserializeObject", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (deser != null)
                {
                    HarmonyInstance.Patch(deser, prefix: new HarmonyMethod(typeof(Main).GetMethod(nameof(DeserializePrefix), BindingFlags.NonPublic | BindingFlags.Static)));
                    ok++;
                }

                try
                {
                    var il2Reflectors = Il2CppType.From(reflectors);
                    var args = new Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppType.Of<string>(), Il2CppType.Of<bool>() });
                    _reflectorsGetType2 = il2Reflectors.GetMethod("GetType", args);
                }
                catch (Exception e) { Log.Warning("Reflectors.GetType(string,bool) lookup failed: " + e.Message); }
                if (_reflectorsGetType2 == null) Log.Warning("Reflectors.GetType(string,bool) not found: legacy Type.GetType(string,bool) redirect disabled");
            }
            else
            {
                Log.Warning("UltEvents.Reflectors not found: legacy type-list handling disabled");
            }

            if (persistentCall != null && _reflectorsGetType2 != null)
            {
                var ensure = persistentCall.GetMethod("EnsureSafe", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
                if (ensure != null)
                {
                    HarmonyInstance.Patch(ensure, postfix: new HarmonyMethod(typeof(Main).GetMethod(nameof(EnsureSafePostfix), BindingFlags.NonPublic | BindingFlags.Static)));
                    ok++;
                }
            }

            Log.Msg($"Applied {ok} patches. Legacy code weapons re-enabled, dangerous APIs stay blocked. by Hanchik");
        }

        // ---- 1. Blacklist: re-allow only harmless types (SqlTypes math etc.) ----
        private static void IsAllowedPostfix(Il2CppSystem.Type __0, ref bool __result)
        {
            if (__result || __0 == null) return;
            try
            {
                var ptr = __0.Pointer;
                if (!_verdictCache.TryGetValue(ptr, out bool allow))
                {
                    string name = __0.FullName ?? __0.Name;
                    allow = Policy.CanReallow(name);
                    _verdictCache[ptr] = allow;
                    if (allow) { _reallowed++; Log.Msg($"re-allowed legacy type: {name}"); }
                    else if (_logBlocked.Value && _loggedBlocked.TryAdd(name, 0))
                        Log.Warning($"still blocked (game blacklist): {name}");
                }
                if (allow) __result = true;
            }
            catch { /* never break the game's check */ }
        }

        // ---- 2. Type.GetType(string,bool) had no safe detour: route it to Reflectors.GetType(string,bool) ----
        private static void EnsureSafePostfix(ref Il2CppSystem.Reflection.MethodBase __result)
        {
            try
            {
                var m = __result;
                if (m == null || _reflectorsGetType2 == null) return;
                if (m.Name != "GetType") return;
                var dt = m.DeclaringType;
                if (dt == null || dt.FullName != "System.Type") return;
                var ps = m.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType.FullName != "System.String" || ps[1].ParameterType.FullName != "System.Boolean") return;
                __result = _reflectorsGetType2;
                if (_getTypeRedirects++ == 0) Log.Msg("redirected legacy Type.GetType(string,bool) to safe Reflectors.GetType");
            }
            catch { }
        }

        // ---- 3. Legacy JsonConvert.DeserializeObject("[\"Type, asm\", ...]", typeof(Type[])) ----
        // SLZ's replacement only knows a few hard-coded strings and throws on the rest.
        // We parse type-name lists ourselves. Only Type objects are produced (no code runs);
        // invoking anything later still goes through the game's blacklist.
        private static bool DeserializePrefix(string __0, Il2CppSystem.Type __1, ref Il2CppSystem.Object __result)
        {
            try
            {
                if (__0 == null || __1 == null) return true;
                string target = __1.FullName;
                string s = __0.Trim();

                if (target == "System.Type" && s.Length > 0 && s[0] != '[')
                {
                    var single = ResolveTypeName(s.Trim('"'));
                    if (single == null) return true;
                    __result = single;
                    return false;
                }

                if (!__1.IsArray || s.Length < 2 || s[0] != '[') return true;
                var elem = __1.GetElementType();
                string elemName = elem?.FullName;
                if (elemName != "System.Type" && elemName != "System.Object") return true;

                string[] names = System.Text.Json.JsonSerializer.Deserialize<string[]>(s);
                if (names == null) return true;

                var arr = Il2CppSystem.Array.CreateInstance(elem, names.Length);
                for (int i = 0; i < names.Length; i++)
                {
                    var t = ResolveTypeName(names[i]);
                    if (t == null) return true; // let the game's code decide
                    arr.SetValue(t, i);
                }
                __result = arr;
                if (_deserialized++ == 0) Log.Msg("handled legacy DeserializeObject type list");
                return false;
            }
            catch (Exception e)
            {
                if (_logBlocked.Value) Log.Warning("DeserializeObject fallback failed: " + e.Message);
                return true;
            }
        }

        private static Il2CppSystem.Type ResolveTypeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var t = Il2CppSystem.Type.GetType(name.Trim(), false);
            if (t != null) return t;
            // tolerate "Type, Assembly, Version=..." mismatches: retry with short assembly name
            var parts = name.Split(',');
            if (parts.Length >= 2) t = Il2CppSystem.Type.GetType(parts[0].Trim() + ", " + parts[1].Trim(), false);
            return t;
        }
    }
}


