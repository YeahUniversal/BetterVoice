# Changelog

## 1.1.2
- Some code cleanup.

## 1.1.1
- **Critical P2P moon-landing fix**: Lethal Company calls `GameNetworkManager.LeaveLobbyAtGameStart()` -> `LeaveCurrentSteamLobby()` when the ship lands on a moon (`currentLobby` becomes `null` while the Netcode session stays active). Previously, BetterVoice treated leaving the Steam lobby as disconnecting and shut down P2P voice tunnels (`BetterVoice closing`) for the rest of the round on clients without `LobbyControl`.
- P2P lifecycle and peer discovery now track both the Steam lobby **and** active `NetworkManager` / `StartOfRound.allPlayerScripts` (`playerSteamId`), keeping direct Steam SDR P2P voice alive seamlessly across moon landings and takeoffs.

## 1.1.0
- **Audio hole fixes**:
  - Added `OpusFecPacketLossFloorPercent` (default `15%`) so Opus actually embeds in-band FEC data even when your own incoming packet loss is 0%, seamlessly reconstructing single-packet drops for listeners.
  - Added `MinJitterBufferMs` (default `80ms`) to prevent brief Wi-Fi/Steam SDR jitter from dropping 20ms packets and breaking FEC lookahead.
  - Added `VadSensitivity` and `VoiceActivationHangTimeMs` (default `350ms` vs vanilla `150ms`) to stop Voice Activation from chopping sentences or quiet speech.
- **P2P reliability fixes**:
  - Changed `P2PImmediateSend` default to `false` (`SendType.Unreliable | SendType.NoNagle` instead of `NoDelay`) so Steam SDR relay handoffs don't drop voice packets.
  - Eliminated single-packet P2P ↔ Host Relay route flip-flopping on transient send errors (which caused out-of-order late packets and jitter spikes).
  - Upgraded P2P reconnection to exponential backoff (up to 5 attempts) and added a 10-second P2P `Hello` heartbeat so bindings self-heal if Dissonance resets or reassigns IDs mid-session.
  - Added immediate voice binding on `DissonanceComms.Net_PlayerJoined` and a **Force Rebind & Reset Voices** button in LethalConfig.
- **Diagnostics**:
  - Added `5. Diagnostics` section in LethalConfig: `EnableDissonanceWarnings`, `PeriodicVoiceStatsIntervalSec`, and **Dump Voice Diagnostics Now** (shows per-player binding, route, P2P ping/quality, packet loss, jitter, and audio filter state).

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
