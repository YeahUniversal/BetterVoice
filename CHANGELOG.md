# Changelog

## 1.0.0
- Initial release.
- Configurable Opus voice bitrate (16–96 kbps, default 48 kbps) and frame size (default 20 ms) with live updates.
- Configurable WebRTC noise suppression and built-in RNNoise background noise removal.
- Configurable incoming voice low-pass cutoff (default 20,000 Hz), wall occlusion intensity, and optional indoor facility reverb toggle.
- Fixes `StartOfRound.RefreshPlayerVoicePlaybackObjects()` skip bug, removes the 12-second voice binding delay, and cleans up stale player voice references on disconnect/rejoin.
- Prevents `FrameSkipDetector` from resetting microphone capture on brief FPS hitches (< 2s).
- Adds `SendType.NoNagle` flushing for unreliable `FacepunchTransport` packets.
- Adds hybrid Steam SDR P2P voice routing (`SteamNetworkingSockets` on a separate virtual port) with automatic fallback to the vanilla host relay for unmodded peers.
- Full soft-dependency **LethalConfig** integration.
