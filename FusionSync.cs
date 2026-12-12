// BLHTFX - Copyright (c) 2026 Hanchik. MIT License (see LICENSE).
// Fusion integration. Only touched when LabFusion is installed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppSLZ.Marrow;
using LabFusion.Entities;
using LabFusion.Marrow.Extenders;
using LabFusion.Network;
using LabFusion.Network.Serialization;
using LabFusion.Player;
using LabFusion.SDK.Modules;
using LabFusion.UI.Popups;
using LabFusion.Utilities;
using MelonLoader;
using UnityEngine;

namespace BLHTFX
{
    internal static class FusionSync
    {
        const string Key = "BLHTFX";
        internal const int MaxJson = 8192;
        internal const int MaxRefs = 16;
        internal const char RefSep = '\u001f';

        [ThreadStatic] static bool applying;

        static readonly Dictionary<(ushort, byte, byte), GunStateData> sent = new();
        static readonly Dictionary<string, UnityEngine.Object> assetCache = new();

        static readonly Regex refRx = new(@"\{\s*""instanceID""\s*:\s*(-?\d+)\s*\}");
        static readonly Regex rawRef = new(@"""instanceID""\s*:\s*-?\d");
        static readonly string[] eventFields = { "_PersistentCalls", "_PersistentArguments", "_MethodName", "_Target" };

        static readonly HashSet<string> assetTypes = new()
        {
            "UnityEngine.AudioClip", "UnityEngine.Material", "UnityEngine.Mesh",
            "UnityEngine.Texture", "UnityEngine.Texture2D", "UnityEngine.Sprite", "UnityEngine.AnimationClip",
        };

        static bool checkQueued, resendQueued;

        internal static void Init(HarmonyLib.Harmony h)
        {
            ModuleManager.RegisterModule<BLHTFXModule>();
            LocalPlayer.Metadata.Metadata.TrySetMetadata(Key, Main.Version);

            var fromJson = typeof(JsonUtility).GetMethod("FromJsonInternal", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (fromJson == null)
            {
                Main.Log.Warning("JsonUtility.FromJsonInternal is gone, gun state won't sync");
            }
            else
            {
                h.Patch(fromJson, postfix: new HarmonyMethod(typeof(FusionSync).GetMethod(nameof(OnJson), BindingFlags.NonPublic | BindingFlags.Static)));
            }

            MultiplayerHooking.OnJoinedServer += QueueCheck;
            MultiplayerHooking.OnStartedServer += QueueCheck;
            MultiplayerHooking.OnPlayerJoined += _ => { QueueCheck(); QueueResend(); };
            MultiplayerHooking.OnDisconnected += () => sent.Clear();

            Main.Log.Msg("fusion sync is on");
        }

        internal static bool LooksUnsafe(string json)
        {
            if (rawRef.IsMatch(json)) return true;
            foreach (var f in eventFields)
                if (json.Contains(f, StringComparison.Ordinal)) return true;
            return false;
        }

        static void OnJson(string __0, Il2CppSystem.Object __1)
        {
            if (applying || __1 == null || !NetworkInfo.HasServer) return;

            byte kind = 0;
            var gun = __1.TryCast<Gun>();
            if (gun == null)
            {
                var sfx = __1.TryCast<GunSFX>();
                if (sfx == null) return;

                gun = sfx.GetComponentInParent<Gun>();
                kind = 1;
            }

            if (gun == null || string.IsNullOrEmpty(__0) || __0.Length > MaxJson) return;

            var ent = GunExtender.Cache.Get(gun);
            if (ent == null || !ent.IsOwner) return;

            var idx = ent.GetExtender<GunExtender>().GetIndex(gun);
            if (idx is null or > 255) return;

            if (!Pack(__0, gun.transform.root, out var json, out var refs)) return;

            var st = new GunStateData { Id = ent.ID, Index = (byte)idx.Value, Kind = kind, Json = json, Refs = refs };
            var key = (ent.ID, st.Index, kind);

            if (sent.TryGetValue(key, out var last) && last.Json == json && last.Refs == refs) return;
            sent[key] = st;

            MessageRelay.RelayModule<GunStateMessage, GunStateData>(st, CommonMessageRoutes.ReliableToOtherClients);
        }

        static bool Pack(string json, Transform root, out string outJson, out string refs)
        {
            var list = new List<string>();
            var ok = true;

            outJson = refRx.Replace(json, m =>
            {
                var id = int.Parse(m.Groups[1].Value);
                if (id == 0) return m.Value.Replace(" ", "");

                var o = UnityEngine.Object.FindObjectFromInstanceID(id);
                if (o == null)
                {
                    ok = false;
                    return m.Value;
                }

                var typeName = o.GetIl2CppType().FullName;
                var tr = o.TryCast<GameObject>()?.transform ?? o.TryCast<Component>()?.transform;

                if (tr == null && !assetTypes.Contains(typeName))
                {
                    ok = false;
                    return m.Value;
                }

                if (tr != null && tr.root != root)
                {
                    ok = false;
                    return m.Value;
                }

                var where = tr == null ? "" : PathTo(tr, root);
                list.Add(o.GetIl2CppType().AssemblyQualifiedName + "|" + o.name + "|" + (tr != null ? "1" : "0") + "|" + where);
                return "{\"instanceID\":\"@" + (list.Count - 1) + "\"}";
            });

            refs = string.Join(RefSep, list);

            if (!ok || list.Count > MaxRefs) return false;

            var check = outJson.Replace("{\"instanceID\":0}", "");
            return !LooksUnsafe(check);
        }

        static string PathTo(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (; t != null && t != root; t = t.parent)
                parts.Add(t.name);

            parts.Reverse();
            return string.Join("/", parts);
        }

        internal static void Apply(GunStateData st, string[] refs)
        {
            var gun = NetworkEntityManager.IDManager.RegisteredEntities.GetEntity(st.Id)?
                .GetExtender<GunExtender>()?.GetComponent(st.Index);
            if (gun == null) return;

            Il2CppSystem.Object target = gun;
            if (st.Kind == 1)
            {
                var sfx = gun.gunSFX ? gun.gunSFX : gun.GetComponentInChildren<GunSFX>();
                if (sfx == null) return;
                target = sfx;
            }

            var root = gun.transform.root;
            var json = st.Json;

            for (int i = 0; i < refs.Length; i++)
            {
                var o = Resolve(refs[i], root);
                if (o == null)
                {
                    Main.Log.Warning($"gun {st.Id}: can't find '{refs[i]}' here, skipping that update");
                    return;
                }

                json = json.Replace("{\"instanceID\":\"@" + i + "\"}", "{\"instanceID\":" + o.GetInstanceID() + "}");
            }

            if (json.Contains("\"@", StringComparison.Ordinal)) return;

            applying = true;
            try
            {
                JsonUtility.FromJsonOverwrite(json, target);
            }
            finally
            {
                applying = false;
            }
        }

        static UnityEngine.Object Resolve(string r, Transform root)
        {
            var p = r.Split('|', 4);
            if (p.Length != 4) return null;

            var type = Il2CppSystem.Type.GetType(p[0], false);
            if (type == null) return null;

            if (p[2] == "1")
            {
                var tr = p[3].Length == 0 ? root : root.Find(p[3]);
                if (tr == null) return null;

                if (type.FullName == "UnityEngine.GameObject") return tr.gameObject;
                if (type.FullName == "UnityEngine.Transform") return tr;
                if (!Il2CppType.Of<Component>().IsAssignableFrom(type)) return null;

                return tr.GetComponent(type);
            }

            if (!assetTypes.Contains(type.FullName)) return null;

            var key = type.FullName + "|" + p[1];
            if (assetCache.TryGetValue(key, out var cached))
                return cached;

            UnityEngine.Object found = null;
            foreach (var o in Resources.FindObjectsOfTypeAll(type))
            {
                if (o != null && o.name == p[1])
                {
                    found = o;
                    break;
                }
            }

            assetCache[key] = found;
            return found;
        }

        static void QueueCheck()
        {
            if (checkQueued) return;
            checkQueued = true;
            MelonCoroutines.Start(CheckLater());
        }

        static void QueueResend()
        {
            if (resendQueued) return;
            resendQueued = true;
            MelonCoroutines.Start(ResendLater());
        }

        static IEnumerator Wait(float sec)
        {
            for (float t = 0; t < sec; t += Time.unscaledDeltaTime)
                yield return null;
        }

        static IEnumerator ResendLater()
        {
            yield return Wait(5);
            resendQueued = false;

            if (!NetworkInfo.HasServer) yield break;

            foreach (var key in sent.Keys.ToArray())
            {
                var e = NetworkEntityManager.IDManager.RegisteredEntities.GetEntity(key.Item1);
                if (e == null || !e.IsOwner)
                {
                    sent.Remove(key);
                    continue;
                }

                MessageRelay.RelayModule<GunStateMessage, GunStateData>(sent[key], CommonMessageRoutes.ReliableToOtherClients);
            }
        }

        static IEnumerator CheckLater()
        {
            yield return Wait(8);
            checkQueued = false;

            if (!NetworkInfo.HasServer) yield break;

            var without = new List<string>();
            foreach (var id in PlayerIDManager.PlayerIDs.ToArray())
            {
                if (id.IsMe || !id.Metadata.IsValid) continue;
                if (id.Metadata.Metadata.TryGetMetadata(Key, out _)) continue;

                var nick = id.Metadata.Nickname.GetValueOrEmpty();
                if (nick.Length == 0) nick = id.Metadata.Username.GetValueOrEmpty();
                without.Add(nick.Length == 0 ? "#" + id.SmallID : nick);
            }

            if (without.Count == 0) yield break;

            var who = string.Join(", ", without);
            Main.Log.Warning("these players don't have BLHTFX: " + who);

            Notifier.Send(new Notification
            {
                Title = "BLHTFX",
                Message = $"No BLHTFX: {who}. Modded guns may look broken for them.",
                Type = NotificationType.WARNING,
                PopupLength = 6f,
                SaveToMenu = false,
                Tag = "BLHTFX_Missing",
            });
        }
    }

    public class BLHTFXModule : LabFusion.SDK.Modules.Module
    {
        public override string Name => "BLHTFX";
        public override string Author => "Hanchik";
        public override Version Version => new(Main.Version);
        public override ConsoleColor Color => ConsoleColor.DarkYellow;

        protected override void OnModuleRegistered() => ModuleMessageManager.RegisterHandler<GunStateMessage>();
    }

    public class GunStateData : INetSerializable
    {
        public ushort Id;
        public byte Index;
        public byte Kind;
        public string Json;
        public string Refs;

        public int? GetSize() => 16 + Encoding.UTF8.GetByteCount(Json ?? "") + Encoding.UTF8.GetByteCount(Refs ?? "");

        public void Serialize(INetSerializer s)
        {
            s.SerializeValue(ref Id);
            s.SerializeValue(ref Index);
            s.SerializeValue(ref Kind);
            s.SerializeValue(ref Json);
            s.SerializeValue(ref Refs);
        }
    }

    [Net.SkipHandleWhileLoading]
    public class GunStateMessage : ModuleMessageHandler
    {
        static readonly Dictionary<byte, (float window, int count)> rate = new();

        protected override void OnHandleMessage(ReceivedMessage msg)
        {
            if (!msg.Sender.HasValue) return;
            var from = msg.Sender.Value;

            if (TooMany(from)) return;

            var st = msg.ReadData<GunStateData>();
            if (st?.Json == null || st.Kind > 1 || st.Json.Length > FusionSync.MaxJson) return;
            if ((st.Refs?.Length ?? 0) > FusionSync.MaxJson) return;

            var refs = string.IsNullOrEmpty(st.Refs) ? Array.Empty<string>() : st.Refs.Split(FusionSync.RefSep);
            if (refs.Length > FusionSync.MaxRefs) return;

            if (FusionSync.LooksUnsafe(st.Json.Replace("{\"instanceID\":0}", ""))) return;

            var ent = NetworkEntityManager.IDManager.RegisteredEntities.GetEntity(st.Id);
            if (ent == null || !ent.HasOwner || ent.OwnerID.SmallID != from) return;

            try
            {
                FusionSync.Apply(st, refs);
            }
            catch (Exception ex)
            {
                Main.Log.Warning($"couldn't apply gun state from player {from}: {ex.Message}");
            }
        }

        static bool TooMany(byte from)
        {
            var now = Time.realtimeSinceStartup;
            rate.TryGetValue(from, out var r);

            if (now - r.window > 1f) r = (now, 0);
            r.count++;
            rate[from] = r;

            return r.count > 30;
        }
    }
}
