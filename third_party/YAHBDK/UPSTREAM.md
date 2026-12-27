# Upstream attribution and modifications

This project incorporates a Windows HFP bridge derived from **Diburit 1.18.0.0**, created by **@YAHBDK**.

Upstream source archive supplied for this project:
- https://gitlab.com/YAHBDK/diburit
- Original license: Apache License 2.0
- Original NOTICE attribution is retained in this directory.

## Included derived files
- `src/WindowsPhoneBridge/Upstream/HfpBridge.cs`: adapted HFP call-management bridge.
- `src/WindowsPhoneBridge/Upstream/Obex.cs`: adapted PBAP/OBEX helper.
- `src/WindowsPhoneBridge/Upstream/SoundMeter.cs`: adapted Windows audio-level diagnostics.
- `src/WindowsPhoneBridge/Upstream/Info.cs`: upstream assembly attribution/version metadata.

## Changes in this repository
- The bridge package identity, publisher and application execution alias were changed for the IS-IVR project.
- The bridge is built into a separate package folder and registered per user.
- The WPF frontend communicates with the bridge through its existing line-oriented stdin/JSON stdout protocol.
- Documentation and integration files were added.

The original HFP implementation is retained as the technical basis. The new project does not claim to have independently implemented or reverse-engineered the Windows phone-call transport.

