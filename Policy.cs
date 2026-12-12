// BLHTFX — Copyright (c) 2026 Hanchik. MIT License (see LICENSE).
using System;
using System.Collections.Generic;

namespace BLHTFX
{
    /// <summary>
    /// Decides which types blocked by the game's new UltEvents.Blacklist may be re-allowed.
    /// Rule: only pure-data / math helpers are re-opened. Anything that can touch files,
    /// processes, network, native memory, reflection-invoke or the OS stays blocked forever,
    /// and the user config cannot override that.
    /// </summary>
    internal static class Policy
    {
        // Re-allowed (harmless: value math / LINQ-to-objects helpers used by legacy weapon packs).
        private static readonly string[] BuiltInAllowPrefixes = Array.Empty<string>();

        // Explicit list on purpose: SqlTypes also contains SqlXml / SqlBytes / SqlChars (stream wrappers).
        private static readonly HashSet<string> BuiltInAllowExact = new(StringComparer.Ordinal)
        {
            "System.Linq.Enumerable",       // LINQ over in-memory collections, no code execution
            "System.Data.SqlTypes.SqlBoolean",
            "System.Data.SqlTypes.SqlByte",
            "System.Data.SqlTypes.SqlInt16",
            "System.Data.SqlTypes.SqlInt32",
            "System.Data.SqlTypes.SqlInt64",
            "System.Data.SqlTypes.SqlSingle",
            "System.Data.SqlTypes.SqlDouble",
            "System.Data.SqlTypes.SqlDecimal",
            "System.Data.SqlTypes.SqlMoney",
        };

        // Hard deny: can NEVER be re-opened, not even through the config file.
        private static readonly string[] HardDenyPrefixes =
        {
            "System.IO", "System.Diagnostics", "System.Net", "System.Reflection", "System.Runtime",
            "System.Security", "System.Threading", "System.Management", "System.Resources",
            "System.Linq.Expressions", "System.Dynamic", "System.Xml", "System.ComponentModel",
            "System.CodeDom", "System.Configuration", "System.Web", "System.Windows",
            "Microsoft.", "Mono.", "Interop", "Internal.", "MS.Internal",
            "Newtonsoft.Json", "WebSocketSharp", "Steamworks", "SLZ.ModIO", "Grpc", "Google.Protobuf",
            "ZLogger", "Oculus", "OVRPlugin", "Unity.Curl", "Unity.Jobs", "Unity.Burst",
            "Unity.Collections.LowLevel", "Unity.Services", "Unity.VisualScripting",
            "UnityEngine.Networking", "UnityEngine.Windows", "UnityEngine.LowLevel", "UnityEngine.Events",
            "UnityEngineInternal", "UnityEngine.Android", "UnityEngine.Application", "UnityEngine.Device",
            "UnityEngine.Microphone", "UnityEngine.WebCamTexture", "UnityEngine.WWW",
            "MelonLoader", "HarmonyLib", "Il2CppInterop", "UltEvents.",
        };

        private static readonly HashSet<string> HardDenyExact = new(StringComparer.Ordinal)
        {
            "System.Type", "System.RuntimeType", "System.Activator", "System.AppDomain", "System.Environment",
            "System.Delegate", "System.MulticastDelegate", "System.IntPtr", "System.UIntPtr",
            "System.RuntimeMethodHandle", "System.RuntimeFieldHandle", "System.RuntimeTypeHandle",
            "System.TypedReference", "System.SecurityUtils", "System.GC", "System.Console",
            "System.Buffer", "System.Marshal", "System.LazyHelper",
            "SLZ.Marrow.DelegateExtensions", "SLZ.Marrow.Utilities.SerializableType",
        };

        private static readonly HashSet<string> UserAllow = new(StringComparer.Ordinal);
        private static readonly List<string> UserAllowPrefixes = new();

        public static bool IsHardDenied(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return true;
            if (HardDenyExact.Contains(fullName)) return true;
            // System.Func`1 / System.Action etc. are delegates -> Invoke would allow arbitrary calls
            if (fullName.StartsWith("System.Func`", StringComparison.Ordinal) ||
                fullName.StartsWith("System.Action", StringComparison.Ordinal) ||
                fullName.StartsWith("System.Predicate`", StringComparison.Ordinal) ||
                fullName.StartsWith("System.Comparison`", StringComparison.Ordinal) ||
                fullName.StartsWith("System.Converter`", StringComparison.Ordinal))
                return true;
            foreach (var p in HardDenyPrefixes)
                if (fullName.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>True if a type the game blocked may be re-allowed for legacy content.</summary>
        public static bool CanReallow(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return false;
            // strip generic args / array / nested markers for matching
            string bare = fullName;
            int cut = bare.IndexOfAny(new[] { '[', '&', '*' });
            if (cut > 0) bare = bare.Substring(0, cut);
            bare = bare.Replace('+', '.');

            if (IsHardDenied(bare)) return false;

            foreach (var p in BuiltInAllowPrefixes)
                if (bare.StartsWith(p, StringComparison.Ordinal)) return true;
            if (BuiltInAllowExact.Contains(bare)) return true;
            if (UserAllow.Contains(bare)) return true;
            foreach (var p in UserAllowPrefixes)
                if (bare.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Entries like "Some.Namespace.Type" or "Some.Namespace.*". Hard-denied entries are refused.</summary>
        public static void LoadUserList(string csv, Action<string> log)
        {
            UserAllow.Clear();
            UserAllowPrefixes.Clear();
            if (string.IsNullOrWhiteSpace(csv)) return;
            foreach (var raw in csv.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var e = raw.Trim();
                if (e.Length == 0) continue;
                bool prefix = e.EndsWith(".*", StringComparison.Ordinal);
                var name = prefix ? e.Substring(0, e.Length - 1) : e; // keep trailing '.'
                if (IsHardDenied(prefix ? name.TrimEnd('.') : name) || IsHardDenied(name) || (prefix && name.Split('.').Length < 3))
                {
                    log($"[security] refused config entry '{e}' (dangerous namespace, stays blocked)");
                    continue;
                }
                if (prefix) UserAllowPrefixes.Add(name); else UserAllow.Add(name);
            }
        }
    }
}
