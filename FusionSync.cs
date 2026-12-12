// BLHTFX — Copyright (c) 2026 Hanchik. MIT License (see LICENSE).
// Fusion integration. Only touched when LabFusion is installed.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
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
        internal const string MetadataKey = "BLHTFX";
        internal const int MaxJsonLength = 8192;

        [ThreadStatic] internal static bool Applying;

        // last state sent per (entity id, gun index, kind): resent to players that join later
        internal static readonly Dictionary<(ushort, byte, byte), GunStateData> LastSent = new();

        private static readonly Regex InstanceIdRx = new("\\{\"instanceID\":(-?\\d+)\\}", RegexOptions.Compiled);
        private static readonly Dictionary<string, UnityEngine.Object> AssetCache = new();

        internal static void Init(HarmonyLib.Harmony harmony)
        {
            ModuleManager.RegisterModule<BLHTFXModule>();

            // advertise that we have the mod (synced to everyone by Fusion, works even if the host lacks BLHTFX)
            LocalPlayer.Metadata.Metadata.TrySetMetadata(MetadataKey, Main.Version);

            var target = typeof(JsonUtility).GetMethod("FromJsonInternal", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (target != null)
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(FusionSync).GetMethod(nameof(FromJsonPostfix), BindingFlags.NonPublic | BindingFlags.Static)));
            else
                Main.Log.Warning("JsonUtility.FromJsonInternal not found, gun state sync disabled");

            MultiplayerHooking.OnJoinedServer += OnServerSession;
            MultiplayerHooking.OnStartedServer += OnServerSession;
            MultiplayerHooking.OnPlayerJoined += OnPlayerJoined;
            MultiplayerHooking.OnDisconnected += () => LastSent.Clear();

            Main.Log.Msg("Fusion sync enabled (gun state + BLHTFX presence check)");
        }

        // ---------------- sending ----------------
        private static void FromJsonPostfix(string __0, Il2CppSystem.Object __1)
        {
            if (Applying || __1 == null || string.IsNullOrEmpty(__0) || __0.Length > MaxJsonLength) return;
            try
            {
                if (!NetworkInfo.HasServer) return;

                Gun gun = null;
                byte kind;
                var asGun = __1.TryCast<Gun>();
                if (asGun != null) { gun = asGun; kind = 0; }
                else
                {
                    var sfx = __1.TryCast<GunSFX>();
                    if (sfx == null) return;
                    gun = sfx.GetComponentInParent<Gun>() ?? sfx.GetComponent<Gun>();
                    kind = 1;
                }
                if (gun == null) return;

                var entity = GunExtender.Cache.Get(gun);
                if (entity == null || !entity.IsOwner) return;
                var ext = entity.GetExtender<GunExtender>();
                var idx = ext?.GetIndex(gun);
                if (!idx.HasValue || idx.Value > byte.MaxValue) return;

                if (!EncodeRefs(__0, gun.transform.root, out string json, out string[] refs)) return;

                var data = new GunStateData { EntityId = entity.ID, GunIndex = (byte)idx.Value, Kind = kind, Json = json, Refs = refs };
                var key = (entity.ID, data.GunIndex, kind);
                if (LastSent.TryGetValue(key, out var prev) && prev.Json == json && prev.Refs.SequenceEqual(refs)) return;
                LastSent[key] = data;

                MessageRelay.RelayModule<GunStateMessage, GunStateData>(data, CommonMessageRoutes.ReliableToOtherClients);
            }
            catch (Exception e) { Main.Log.Warning("gun state send failed: " + e.Message); }
        }

        /// JsonUtility writes object references as {"instanceID":N}; ids differ per game, so send what they point at.
        private static bool EncodeRefs(string json, Transform root, out string outJson, out string[] refs)
        {
            var list = new List<string>();
            bool ok = true;
            outJson = InstanceIdRx.Replace(json, m =>
            {
                int id = int.Parse(m.Groups[1].Value);
                if (id == 0) return m.Value;
                var obj = UnityEngine.Object.FindObjectFromInstanceID(id);
                if (obj == null) { ok = false; return m.Value; }
                string typeName = obj.GetIl2CppType().AssemblyQualifiedName;
                string path = "";
                var go = obj.TryCast<GameObject>();
                var comp = go == null ? obj.TryCast<Component>() : null;
                var tr = go != null ? go.transform : comp?.transform;
                if (tr != null)
                {
                    if (tr.root != root) { ok = false; return m.Value; } // outside the gun: can't map
                    path = PathOf(tr, root);
                }
                list.Add(typeName + "|" + obj.name + "|" + (tr != null ? "1" : "0") + "|" + path);
                return "{\"instanceID\":\"@" + (list.Count - 1) + "\"}";
            });
            refs = list.ToArray();
            return ok;
        }

        private static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            while (t != null && t != root) { parts.Add(t.name); t = t.parent; }
            parts.Reverse();
            return string.Join("/", parts);
        }

        // ---------------- receiving ----------------
        internal static void Apply(GunStateData data)
        {
            var entity = NetworkEntityManager.IDManager.RegisteredEntities.GetEntity(data.EntityId);
            var ext = entity?.GetExtender<GunExtender>();
            var gun = ext?.GetComponent(data.GunIndex);
            if (gun == null) return;

            Il2CppSystem.Object target = data.Kind == 0 ? gun : (Il2CppSystem.Object)(gun.gunSFX ?? gun.GetComponentInChildren<GunSFX>());
            if (target == null) return;

            var root = gun.transform.root;
            var json = data.Json;
            for (int i = 0; i < data.Refs.Length; i++)
            {
                var obj = ResolveRef(data.Refs[i], root);
                if (obj == null) { Main.Log.Warning("gun state: couldn't resolve " + data.Refs[i]); return; }
                json = json.Replace("{\"instanceID\":\"@" + i + "\"}", "{\"instanceID\":" + obj.GetInstanceID() + "}");
            }

            Applying = true;
            try { JsonUtility.FromJsonOverwrite(json, target); }
            finally { Applying = false; }
        }

        private static UnityEngine.Object ResolveRef(string r, Transform root)
        {
            var p = r.Split('|');
            if (p.Length < 4) return null;
            var type = Il2CppSystem.Type.GetType(p[0], false);
            if (type == null) return null;
            if (p[2] == "1")
            {
                var tr = string.IsNullOrEmpty(p[3]) ? root : root.Find(p[3]);
                if (tr == null) return null;
                if (type.FullName == "UnityEngine.GameObject") return tr.gameObject;
                if (type.FullName == "UnityEngine.Transform") return tr;
                return tr.GetComponent(type);
            }
            string key = p[0] + "|" + p[1];
            if (AssetCache.TryGetValue(key, out var cached) && cached != null) return cached;
            foreach (var o in Resources.FindObjectsOfTypeAll(type))
                if (o != null && o.name == p[1]) { AssetCache[key] = o; return o; }
            return null;
        }

        // ---------------- presence check ----------------
        private static void OnServerSession() => MelonCoroutines.Start(CheckPresenceLater(8f));

        private static void OnPlayerJoined(PlayerID id)
        {
            MelonCoroutines.Start(CheckPresenceLater(8f));
            // resend states of guns we own so the newcomer sees the same fire mode / suppressor
            MelonCoroutines.Start(ResendLater(5f));
        }

        private static System.Collections.IEnumerator ResendLater(float delay)
        {
            float t = 0; while (t < delay) { t += Time.unscaledDeltaTime; yield return null; }
            if (!NetworkInfo.HasServer) yield break;
            foreach (var kv in LastSent.ToArray())
            {
                var e = NetworkEntityManager.IDManager.RegisteredEntities.GetEntity(kv.Key.Item1);
                if (e == null || !e.IsOwner) { LastSent.Remove(kv.Key); continue; }
                try { MessageRelay.RelayModule<GunStateMessage, GunStateData>(kv.Value, CommonMessageRoutes.ReliableToOtherClients); } catch { }
            }
        }

        private static System.Collections.IEnumerator CheckPresenceLater(float delay)
        {
            float t = 0; while (t < delay) { t += Time.unscaledDeltaTime; yield return null; }
            if (!NetworkInfo.HasServer) yield break;
            var missing = new List<string>();
            foreach (var id in PlayerIDManager.PlayerIDs.ToArray())
            {
                if (id == null || id.IsMe || !id.Metadata.IsValid) continue;
                if (!id.Metadata.Metadata.TryGetMetadata(MetadataKey, out _))
                {
                    string n = id.Metadata.Nickname.GetValueOrEmpty();
                    if (string.IsNullOrEmpty(n)) n = id.Metadata.Username.GetValueOrEmpty();
                    missing.Add(string.IsNullOrEmpty(n) ? "#" + id.SmallID : n);
                }
            }
            if (missing.Count == 0) yield break;
            string list = string.Join(", ", missing);
            Main.Log.Warning("players without BLHTFX: " + list);
            try
            {
                Notifier.Send(new Notification
                {
                    Title = "BLHTFX",
                    Message = $"No BLHTFX: {list}. Modded guns may look broken for them.",
                    Type = NotificationType.WARNING,
                    PopupLength = 6f,
                    SaveToMenu = false,
                    ShowPopup = true,
                    Tag = "BLHTFX_Missing",
                });
            }
            catch { }
        }
    }

    public class BLHTFXModule : LabFusion.SDK.Modules.Module
    {
        public override string Name => "BLHTFX";
        public override string Author => "Hanchik";
        public override Version Version => new(Main.Version);
        public override ConsoleColor Color => ConsoleColor.DarkYellow;

        protected override void OnModuleRegistered()
        {
            ModuleMessageManager.RegisterHandler<GunStateMessage>();
        }
    }

    public class GunStateData : INetSerializable
    {
        public ushort EntityId;
        public byte GunIndex;
        public byte Kind; // 0 = Gun, 1 = GunSFX
        public string Json;
        public string[] Refs;

        public int? GetSize() => sizeof(ushort) + 2 + Encoding.UTF8.GetByteCount(Json ?? "") + 8 + (Refs?.Sum(r => Encoding.UTF8.GetByteCount(r) + 4) ?? 0) + 8;

        public void Serialize(INetSerializer s)
        {
            s.SerializeValue(ref EntityId);
            s.SerializeValue(ref GunIndex);
            s.SerializeValue(ref Kind);
            s.SerializeValue(ref Json);
            s.SerializeValue(ref Refs);
        }
    }

    [Net.SkipHandleWhileLoading]
    public class GunStateMessage : ModuleMessageHandler
    {
        protected override void OnHandleMessage(ReceivedMessage received)
        {
            var data = received.ReadData<GunStateData>();
            if (data == null || data.Kind > 1 || data.Json == null || data.Json.Length > FusionSync.MaxJsonLength) return;
            data.Refs ??= Array.Empty<string>();
            if (data.Refs.Length > 64) return;

            // only accept state for a gun owned by the sender
            var entity = NetworkEntityManager.IDManager.RegisteredEntities.GetEntity(data.EntityId);
            if (entity == null) return;
            if (received.Sender.HasValue && entity.HasOwner && entity.OwnerID.SmallID != received.Sender.Value) return;

            try { FusionSync.Apply(data); }
            catch (Exception e) { Main.Log.Warning("gun state apply failed: " + e.Message); }
        }
    }
}
