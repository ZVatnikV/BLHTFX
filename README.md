<div align="center">

<img src=".github/assets/banner.png" alt="BLHTFX — Legacy weapon fix for BONELAB" width="100%">

<br>

[![Release](https://img.shields.io/github/v/release/ZVatnikV/BLHTFX?style=for-the-badge&color=ff6a2b&label=release)](https://github.com/ZVatnikV/BLHTFX/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/ZVatnikV/BLHTFX/total?style=for-the-badge&color=ff8a3d)](https://github.com/ZVatnikV/BLHTFX/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-ffb36b?style=for-the-badge)](LICENSE)
[![Stars](https://img.shields.io/github/stars/ZVatnikV/BLHTFX?style=for-the-badge&color=ffd39b)](https://github.com/ZVatnikV/BLHTFX/stargazers)

![BONELAB](https://img.shields.io/badge/BONELAB-Dec%2011%202026%20update-1b1d26?style=flat-square)
![MelonLoader](https://img.shields.io/badge/MelonLoader-0.7.3-1b1d26?style=flat-square)
![LabFusion](https://img.shields.io/badge/LabFusion-supported-1b1d26?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-6.0-512bd4?style=flat-square&logo=dotnet&logoColor=white)
![Security](https://img.shields.io/badge/UltEvents%20blacklist-stays%20ON-2ea44f?style=flat-square)

<br>

<a href="https://github.com/ZVatnikV/BLHTFX/releases/latest"><img src="https://img.shields.io/badge/⬇%20Download%20DLL-ff6a2b?style=for-the-badge" alt="Download"></a>
&nbsp;
<a href="https://thunderstore.io/c/bonelab/p/HanchikT/BLHTFX/"><img src="https://img.shields.io/badge/Thunderstore-HanchikT%2FBLHTFX-23ffb0?style=for-the-badge" alt="Thunderstore"></a>
&nbsp;
<a href="https://github.com/ZVatnikV/BLHTFX/issues/new/choose"><img src="https://img.shields.io/badge/Report%20a%20broken%20pack-1b1d26?style=for-the-badge" alt="Report"></a>

<br><br>

**Older weapon packs broke after the 11 Dec 2026 BONELAB update. BLHTFX fixes them and keeps the game's protection on.**

[English](#-what-is-this) · [Русский](#-русский)

</div>

---

## 🔥 What is this

The 11 Dec 2026 BONELAB update hardened **UltEvents**, the scripting system many weapon packs are built on.
It now has a type blacklist that stops malicious mods. That's good, but it also blocked a few harmless helpers older
packs rely on. The result:

- 🔫 guns don't fire
- 🔁 fire-mode and suppressor toggles do nothing
- 🧲 magazines and ammo counters misbehave

**BLHTFX** brings those packs back to life without opening the door the update closed.

## 🛡️ Security model

BLHTFX **doesn't disable, remove or replace** the game's blacklist. Every check SLZ added still runs.
It adds three narrow, data-only exceptions:

| Allowed again | Why it's safe |
|---|---|
| Numeric `System.Data.SqlTypes` (`SqlInt32`, `SqlSingle`, `SqlDouble`...) | Plain number structs used for ammo and counter math. No I/O, no code loading. `SqlXml`, `SqlBytes`, `SqlChars` stay blocked. |
| `System.Linq.Enumerable` | In-memory list helpers. No I/O, no code loading. |
| Legacy type-name lists (`DeserializeObject`, `Type.GetType(string, bool)`) | Only turns type names into `Type` objects through the game's own safe resolver. Nothing gets invoked. |

**Hard-denied forever.** These can't be unlocked, not even through the config:

`System.IO` · `System.Diagnostics` · `System.Net` · `System.Reflection` · `System.Linq.Expressions` · `System.Runtime` ·
delegates (`Func`, `Action`, `Delegate`) · `Marshal` / `IntPtr` · `Environment` · `AppDomain` · `Activator` ·
`UnityEngine.Application` · `UnityEngine.Networking` · Steamworks · mod.io · MelonLoader · Harmony

> The DLL contains these names as strings only because it uses them as its **deny list**.
> The mod does no file, network or process access of its own. See [`Policy.cs`](Policy.cs).

## ✨ Features

| | |
|---|---|
| 🔧 **Legacy pack fix** | Firing, fire modes, suppressors, gun sounds and muzzle flash logic work again. |
| 🌐 **Fusion gun-state sync** | Gun changes made by a pack (fire mode, suppressor, sounds, flash) are mirrored from the owner to everyone, late joiners included. |
| 👀 **Missing-mod notice** | In a Fusion lobby you get a notification listing players without BLHTFX. |
| 🤝 **Safe for others** | Players without the mod just ignore its messages. No desync, no kicks, and the host doesn't need it. |
| 🧾 **Transparent** | Every type the game still blocks is logged once, so broken packs are easy to report. |

## 📦 Installation

**Thunderstore / r2modman (recommended):** install **BLHTFX** by HanchikT. MelonLoader is pulled in automatically.

**Manual:**
1. Install [MelonLoader 0.7.x](https://github.com/LavaGang/MelonLoader).
2. Download `BLHTFX.dll` from [Releases](https://github.com/ZVatnikV/BLHTFX/releases/latest).
3. Put it into `BONELAB/Mods`.

> 🎮 **Fusion:** every player should install it. Remote shots are replayed on your game, so a pack's effects only work on your side if you have the mod.

## ⚙️ Config

`UserData/MelonPreferences.cfg` → `[BLHTFX]`

| Option | Default | Description |
|---|---|---|
| `Enabled` | `true` | Turn the mod on/off. |
| `LogBlocked` | `true` | Log each type the game still blocks (once per type). |
| `ExtraAllowedTypes` | *(empty)* | Extra safe types or `Namespace.*` to allow. Dangerous namespaces are refused automatically. |
| `FusionSync` | `true` | Gun-state sync and missing-mod notice in Fusion. |

## 🧠 How it works

```
UltEvent call ──► game: PersistentCall / Reflectors ──► UltEvents.Blacklist.IsAllowed(type)
                                                                   │
                                     blocked? ─── BLHTFX postfix ──┤
                                                                   ▼
                          numeric SqlType / Linq.Enumerable?  ──► allow
                          anything else (IO, Net, Reflection…) ──► stays blocked
```

- [`Main.cs`](Main.cs): Harmony patches on `Blacklist.IsAllowed`, `PersistentCall.EnsureSafe` and `Reflectors.LegacyDeserializeObject`.
- [`Policy.cs`](Policy.cs): allow list and hard-deny list.
- [`FusionSync.cs`](FusionSync.cs): optional LabFusion module (gun-state messages and presence metadata).

## 🛠️ Building

Requires the .NET 8+ SDK and a BONELAB install with MelonLoader (the project references the game's generated assemblies).

```powershell
dotnet build -c Release -p:GameDir="C:\Path\To\BONELAB"
```

Output: `bin/Release/net6.0/BLHTFX.dll`.

## 🐞 Reporting a broken pack

Open an [issue](https://github.com/ZVatnikV/BLHTFX/issues/new/choose) with:
- the pack name and link,
- the lines containing `still blocked (game blacklist)` from `MelonLoader/Latest.log`.

Security concerns: see [SECURITY.md](.github/SECURITY.md).

---

## 🇷🇺 Русский

**BLHTFX** чинит старые паки оружия, сломанные апдейтом BONELAB от **11.12.2026**: пушки не стреляли, режимы огня и
глушители не переключались, глючили магазины.

- 🛡️ Защита игры (чёрный список UltEvents) **остаётся включённой**. Мод разрешает только безопасную математику (числовые `SqlTypes`, `Linq.Enumerable`) и разбор имён типов.
- 🚫 Файлы, процессы, сеть, рефлексия и делегаты заблокированы навсегда, их нельзя открыть даже через конфиг.
- 🌐 В Fusion мод синхронизирует состояние оружия и показывает, у кого из игроков его нет. Ставить мод нужно **всем игрокам**.

**Установка:** через r2modman (Thunderstore → HanchikT/BLHTFX) или вручную положи `BLHTFX.dll` в `BONELAB/Mods`.

---

<div align="center">

Made with 🧡 by **Hanchik** · [MIT License](LICENSE): use it anywhere, just keep the credit.

<sub>Not affiliated with Stress Level Zero. BONELAB is a trademark of its respective owner.</sub>

</div>
