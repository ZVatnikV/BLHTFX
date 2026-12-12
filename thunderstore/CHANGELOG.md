# Changelog

## 1.1.3
- Security: Fusion gun-state messages now reject raw object references and UltEvent fields, accept only messages from the gun's owner, look up only whitelisted asset types, and are rate-limited.
- Only numeric SqlTypes are allowed (SqlXml/SqlBytes/SqlChars stay blocked). Namespace wildcards like `System.*` are refused in the config.
- Thread-safe type cache, clearer log when a game method can't be found, no duplicate missing-mod notices.

## 1.1.2
- Re-upload (version 1.1.1 already existed on Thunderstore).

## 1.1.1
- Clearer README: security model, what is allowed and what stays blocked.

## 1.1.0
- Fusion: syncs gun state set by pack UltEvents (fire mode, suppressor, sounds, muzzle flash) from the gun owner to everyone, including late joiners.
- Fusion: warns about players in the lobby without BLHTFX.
- New icon.

## 1.0.0
- First release (Hanchik). Fixes legacy UltEvents-driven weapons after the 11.12.2026 BONELAB update while keeping the security blacklist on.

