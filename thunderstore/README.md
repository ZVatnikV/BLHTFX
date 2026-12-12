# BLHTFX

Compatibility fix for **older weapon packs** after the BONELAB update of **11 December 2026**.

That update hardened UltEvents, the scripting system many weapon packs use. The hardening is a good thing, but some
legacy packs now break: guns don't fire, fire-mode and suppressor toggles do nothing, magazines misbehave.
BLHTFX makes those packs work again and **keeps the game's protection on**.

---

## Safety first

BLHTFX does **not** disable, remove or replace the game's UltEvents blacklist. Every check SLZ added still runs.
The mod only adds three narrow, data-only exceptions that legacy packs need:

| What | Why it's safe |
|---|---|
| Numeric `System.Data.SqlTypes` (`SqlInt32`, `SqlSingle`, `SqlDouble`...) | Plain number structs. Packs use them for ammo/counter math. No I/O, no code loading. Stream-like SqlTypes (`SqlXml`, `SqlBytes`, `SqlChars`) stay blocked. |
| `System.Linq.Enumerable` | In-memory list helpers. No I/O, no code loading. |
| Legacy type-name lists (`DeserializeObject` / `Type.GetType(string, bool)`) | Only turns type names into `Type` objects using the game's own safe resolver. Nothing gets invoked; any later call still goes through the game's blacklist. |

**Always blocked**, no matter what. These can't be unlocked even through the config, because the mod refuses them:

- File system (`System.IO`), processes and diagnostics (`System.Diagnostics`), network (`System.Net`, `UnityEngine.Networking`, WebSockets)
- Reflection invoke and code generation (`System.Reflection`, `System.Linq.Expressions`, `System.Dynamic`), delegates (`Delegate`, `Func`, `Action`)
- Native memory and interop (`Marshal`, `IntPtr`, `System.Runtime`), `Environment`, `AppDomain`, `Activator`
- `UnityEngine.Application`, Microphone, webcam, Steamworks, mod.io, MelonLoader, Harmony

If a pack tries anything else that's blocked, the game keeps blocking it, and BLHTFX writes it to the log so you can see it.

---

## Features

- Fixes legacy UltEvents-driven weapons: firing, fire modes, suppressors, gun sounds and muzzle flash logic.
- Optional **Fusion** support (turns on automatically when LabFusion is installed):
  - Syncs gun state changed by a pack (fire mode, suppressor, sounds, muzzle flash) from the gun's owner to the other players, including players who join later.
  - Shows a notification listing players in the lobby who don't have BLHTFX.
  - Players without the mod just ignore its messages. No desync, no kicks, and the host doesn't need it.
  - Only the gun's owner can send its state, and incoming messages are size-checked.
- Doesn't change any game or pack files.

## Installation

Install with r2modman / Thunderstore Mod Manager, or manually: put `BLHTFX.dll` into `BONELAB/Mods`.
Requires MelonLoader 0.7.x. In Fusion lobbies, every player should install it: remote shots are replayed on your game,
so the pack's effects only work on your side if you have the mod.

## Config

`UserData/MelonPreferences.cfg`, section `[BLHTFX]`:

| Option | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | Turn the whole mod on/off. |
| `LogBlocked` | `true` | Log each type the game still blocks (once per type). Useful for bug reports. |
| `ExtraAllowedTypes` | empty | Extra safe types or `Namespace.*` to allow. Dangerous namespaces are refused automatically. |
| `FusionSync` | `true` | Gun state sync and the missing-mod notice in Fusion. |

## FAQ

**Does this make me vulnerable to malicious packs again?** No. The game's blacklist stays active, and BLHTFX's own hard-deny list blocks the dangerous APIs even if someone edits the config.

**A pack is still broken.** Check `MelonLoader/Latest.log` for `still blocked (game blacklist)` lines and send them to the author.

**Will it be needed forever?** Only until pack authors update their packs to the new UltEvents. Updated packs work with or without BLHTFX.

---

### RU

Фикс совместимости для старых паков оружия после апдейта BONELAB от 11.12.2026. Защита игры (чёрный список UltEvents)
**остаётся включённой**. Мод разрешает только безопасную математику (числовые `SqlTypes`, `Linq.Enumerable`) и разбор имён типов,
а файлы, процессы, сеть, рефлексия и делегаты остаются заблокированными навсегда. В Fusion мод синхронизирует состояние
оружия и показывает, у кого из игроков его нет.

---

Made by **Hanchik** · MIT License: free to use, modify and redistribute, keep the credit.
