# Upstream attribution and modifications

This project incorporates adapted Windows telephony and audio components from **Diburit 1.18.0.0**, created by **@YAHBDK**.

Upstream source archive supplied by the repository owner:
- https://gitlab.com/YAHBDK/diburit
- Original license: Apache License 2.0
- Original NOTICE attribution is retained in this directory.

## Included derived files
- src/WindowsPhoneBridge/Upstream/HfpBridge.cs — HFP call-management bridge.
- src/WindowsPhoneBridge/Upstream/Obex.cs — PBAP/OBEX helper.
- src/WindowsPhoneBridge/Upstream/SoundMeter.cs — Windows audio-level diagnostics.
- src/WindowsPhoneBridge/Upstream/Recorder.cs — WASAPI call recorder.
- src/WindowsPhoneBridge/Upstream/Voice.cs — recorder, Windows speech and audio conversion entry point.
- Info.cs and InfoVoice.cs preserve original assembly attribution/version metadata.

## Changes in this repository
- The HFP bridge package identity, publisher and app execution alias were changed for IS-IVR.
- The bridge is built into its own Package folder and registered per user.
- A WPF frontend communicates with the bridge through its line-oriented stdin/JSON stdout protocol.
- The upstream call recorder is exposed as a WAV recording feature.
- New installation scripts, project structure, documentation and tests were added.

The Windows phone-call transport is not independently reimplemented here. It is based on the upstream Windows PhoneLine APIs used by YAHBDK's bridge. The recording helper captures Windows communications playback and the local microphone into a mixed WAV file; it is not a raw SCO stream or an acoustic-modem data path.
