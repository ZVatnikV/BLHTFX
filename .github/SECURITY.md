# Security Policy

BLHTFX exists to keep old weapon packs working **without** weakening BONELAB's UltEvents protection.

## Scope

A security issue is anything that lets content loaded through BLHTFX:
- reach file system, process, network, reflection-invoke, delegate or native-memory APIs,
- get around the hard-deny list in [`Policy.cs`](../Policy.cs),
- abuse the optional Fusion messages to affect another player's game beyond the documented gun-state sync.

## Reporting

Please **don't** open a public issue for a security problem. Use GitHub's
**Security → Report a vulnerability** (private advisory) on this repository instead.

You'll get a reply as soon as possible. Valid reports are fixed and credited in the changelog.

## Supported versions

Only the latest release is supported.
