using System.IO;
using System.Media;

namespace NeonPlay.Services;

/// <summary>
/// In-memory PCM synthesizer producing crisp, subtle Cyber/SteamOS chimes
/// without requiring external .wav files.
/// </summary>
public static class SoundFxService
{
    public static void PlayGuestJoined() =>
        PlayToneSequence([(587.33, 75), (880.00, 130)], volume: 0.22);

    public static void PlayGuestLeft() =>
        PlayToneSequence([(659.25, 80), (440.00, 140)], volume: 0.18);

    public static void PlayLinkCopied() =>
        PlayToneSequence([(783.99, 55), (1174.66, 95)], volume: 0.16);

    public static void PlayHotkeyToggle(bool enabled) =>
        PlayToneSequence(enabled ? [(523.25, 50), (783.99, 70)] : [(523.25, 50), (392.00, 75)], volume: 0.16);

    private static void PlayToneSequence((double FreqHz, int DurationMs)[] notes, double volume)
    {
        Task.Run(() =>
        {
            try
            {
                const int sampleRate = 44100;
                int totalSamples = notes.Sum(n => sampleRate * n.DurationMs / 1000);
                using var ms = new MemoryStream(44 + totalSamples * 2);
                using var bw = new BinaryWriter(ms);

                // Standard 16-bit mono PCM WAV header
                int dataSize = totalSamples * 2;
                bw.Write("RIFF"u8);
                bw.Write(36 + dataSize);
                bw.Write("WAVE"u8);
                bw.Write("fmt "u8);
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write("data"u8);
                bw.Write(dataSize);

                foreach (var (freq, durMs) in notes)
                {
                    int nSamples = sampleRate * durMs / 1000;
                    for (int i = 0; i < nSamples; i++)
                    {
                        double t = (double)i / sampleRate;
                        // Smooth attack + exponential decay envelope for warm futuristic pluck
                        double attack = Math.Min(1.0, i / (sampleRate * 0.006));
                        double decay = Math.Exp(-3.5 * i / nSamples);
                        double env = attack * decay;

                        double wave = Math.Sin(2 * Math.PI * freq * t) + 0.25 * Math.Sin(2 * Math.PI * freq * 2.0 * t);
                        short pcm = (short)Math.Clamp(wave * env * volume * short.MaxValue, short.MinValue, short.MaxValue);
                        bw.Write(pcm);
                    }
                }

                ms.Position = 0;
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch { }
        });
    }
}
