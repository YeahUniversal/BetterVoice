using System;
using System.Text;
using BetterVoice.Networking;
using BetterVoice.Patches;
using Dissonance;
using Dissonance.Audio.Playback;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace BetterVoice.Diagnostics;

internal static class VoiceDiagnostics
{
    private static readonly AccessTools.FieldRef<SoundManager, string[]> PitchFilterNamesRef =
        AccessTools.FieldRefAccess<SoundManager, string[]>("pitchFilterNames");

    private static float _nextPeriodicDumpTime;

    internal static void ApplyDissonanceLogLevels()
    {
        try
        {
            Dissonance.LogLevel level = Plugin.EnableDissonanceWarnings.Value
                ? Dissonance.LogLevel.Warn
                : Dissonance.LogLevel.Error;

            Logs.SetLogLevel(LogCategory.Core, level);
            Logs.SetLogLevel(LogCategory.Recording, level);
            Logs.SetLogLevel(LogCategory.Playback, level);
            Logs.SetLogLevel(LogCategory.Network, level);
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning($"Failed to configure Dissonance log levels: {ex.Message}");
        }
    }

    internal static void Tick()
    {
        int interval = Plugin.PeriodicVoiceStatsIntervalSec.Value;
        if (interval <= 0 || StartOfRound.Instance == null)
        {
            return;
        }

        if (Time.unscaledTime < _nextPeriodicDumpTime)
        {
            return;
        }

        _nextPeriodicDumpTime = Time.unscaledTime + interval;
        DumpSnapshot("Periodic");
    }

    internal static void DumpSnapshot(string reason)
    {
        try
        {
            var sb = new StringBuilder(512);
            var p2p = SteamP2PVoiceManager.Instance;
            var comms = UnityEngine.Object.FindObjectOfType<DissonanceComms>();

            sb.AppendLine($"=== BetterVoice Diagnostics ({reason}) ===");
            sb.Append($"Config: Bitrate={Plugin.OpusBitrateKbps.Value}kbps, Frame={Plugin.FrameSize.Value}, ");
            sb.Append($"FEC={Plugin.ForwardErrorCorrection.Value} (floor={Plugin.OpusFecPacketLossFloorPercent.Value}%), ");
            sb.Append($"MinJitterBuf={Plugin.MinJitterBufferMs.Value}ms, VAD={Plugin.VadSensitivity.Value}, ");
            sb.AppendLine($"HangTime={Plugin.VoiceActivationHangTimeMs.Value}ms, Encoders={AudioQualityPatches.GetActiveEncoderCount()}");

            if (comms != null)
            {
                var mic = comms.MicrophoneCapture;
                sb.Append($"Local Dissonance: NetInit={comms.IsNetworkInitialized}, Muted={comms.IsMuted}, Deafened={comms.IsDeafened}, ");
                sb.Append($"Players={comms.Players.Count}, MicRec={mic?.IsRecording}, MicDev='{mic?.Device ?? comms.MicrophoneName ?? "null"}', ");
                sb.AppendLine($"MicLatency={(mic != null ? mic.Latency.TotalMilliseconds.ToString("0.0") : "n/a")}ms");
            }
            else
            {
                sb.AppendLine("Local Dissonance: <none in scene>");
            }

            if (p2p != null)
            {
                sb.Append($"Steam P2P: Enabled={Plugin.EnableSteamP2PVoice.Value}, Port={p2p.ActivePort}, ");
                sb.Append($"Session={(p2p.HasDissonanceSession ? p2p.CurrentSessionId.ToString() : "none")}, LocalId={p2p.CurrentLocalId}, ");
                sb.AppendLine($"BoundPeers={p2p.BoundPeerCount}, RelayFallbackPkts={p2p.TotalRelayFallbackPackets}");

                var allPeers = p2p.GetAllConnectedPeerDiagnostics();
                for (int i = 0; i < allPeers.Count; i++)
                {
                    var d = allPeers[i];
                    sb.AppendLine(
                        $"  [P2P Conn] SteamId={d.SteamId} ConnId={d.ConnId} Bound={d.IsBound} " +
                        $"Ping={d.PingMs}ms Qual(L/R)={FormatPct(d.QualityLocal)}/{FormatPct(d.QualityRemote)} " +
                        $"PPS(out/in)={d.OutPacketsPerSec:0.0}/{d.InPacketsPerSec:0.0} " +
                        $"Pkts(sent/err/recv)={d.SentPackets}/{d.SendErrors}/{d.ReceivedPackets} PendUnrel={d.PendingUnreliableBytes}B");
                }
            }

            var sor = StartOfRound.Instance;
            var localPlayer = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
            if (sor != null && sor.allPlayerScripts != null)
            {
                for (int i = 0; i < sor.allPlayerScripts.Length; i++)
                {
                    PlayerControllerB p = sor.allPlayerScripts[i];
                    if (p == null || p == localPlayer || (!p.isPlayerControlled && !p.isPlayerDead))
                    {
                        continue;
                    }

                    var idComp = p.gameObject.GetComponentInChildren<IDissonancePlayer>();
                    var vps = p.voicePlayerState;
                    var src = p.currentVoiceChatAudioSource;
                    var lp = src != null ? src.GetComponent<AudioLowPassFilter>() : null;
                    var pb = vps?.Playback as VoicePlayback;

                    bool bound = vps != null && src != null && p.currentVoiceChatIngameSettings != null && p.currentVoiceChatIngameSettings._playerState != null;
                    string route = "HostRelay";
                    if (p2p != null && p.playerSteamId != 0 && p2p.TryGetPeerDiagnosticsBySteamId(p.playerSteamId, out var pd) && pd.IsBound)
                    {
                        route = $"P2P({pd.PingMs}ms, Q={FormatPct(pd.QualityLocal)}/{FormatPct(pd.QualityRemote)})";
                    }

                    string lossStr = vps?.PacketLoss.HasValue == true ? $"{vps.PacketLoss.Value * 100f:0.0}%" : "n/a";
                    string jitterStr = pb != null ? $"{((IVoicePlayback)pb).Jitter * 1000f:0.0}ms" : "n/a";
                    string lpStr = lp != null && lp.enabled ? $"{lp.cutoffFrequency:0}Hz" : "off";
                    string mixerStr = src?.outputAudioMixerGroup != null ? src.outputAudioMixerGroup.name : "<none>";

                    string pitchStr = "n/a";
                    var sm = SoundManager.Instance;
                    int slot = (int)p.playerClientId;
                    if (sm != null &&
                        sm.playerVoicePitches != null &&
                        sm.playerVoicePitchTargets != null &&
                        slot >= 0 &&
                        slot < sm.playerVoicePitches.Length &&
                        slot < sm.playerVoicePitchTargets.Length)
                    {
                        string mixerPitchStr = "n/a";
                        var names = PitchFilterNamesRef(sm);
                        if (sm.diageticMixer != null && names != null && slot < names.Length &&
                            sm.diageticMixer.GetFloat(names[slot], out float mp))
                        {
                            mixerPitchStr = mp.ToString("0.00");
                        }

                        pitchStr = $"{sm.playerVoicePitches[slot]:0.00}->{sm.playerVoicePitchTargets[slot]:0.00}(mix={mixerPitchStr})";
                    }

                    sb.AppendLine(
                        $"  [Player #{i} '{p.playerUsername}'] State={(p.isPlayerDead ? "Dead" : "Alive")} Bound={bound} Route={route} " +
                        $"Speaking={vps?.IsSpeaking ?? false} Vol={(vps != null ? vps.Volume.ToString("0.00") : "n/a")} " +
                        $"Loss={lossStr} Jitter={jitterStr} " +
                        $"AudioPlay={src?.isPlaying ?? false} Virtual={src?.isVirtual ?? false} Spatial={(src != null ? src.spatialBlend.ToString("0.0") : "n/a")} LowPass={lpStr} " +
                        $"Mixer={mixerStr} Drunk={p.drunkness:0.00} Pitch={pitchStr} Bypass={(src != null ? $"{src.bypassEffects}/{src.bypassListenerEffects}" : "n/a")} " +
                        $"NfgoId={(string.IsNullOrEmpty(idComp?.PlayerId) ? "<empty>" : idComp.PlayerId.Substring(0, Math.Min(8, idComp.PlayerId.Length)))}");
                }
            }

            Plugin.Logger.LogInfo(sb.ToString().TrimEnd());
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning($"Error dumping voice diagnostics: {ex.Message}");
        }
    }

    private static string FormatPct(float value)
    {
        return value < 0f ? "n/a" : $"{value * 100f:0}%";
    }
}
