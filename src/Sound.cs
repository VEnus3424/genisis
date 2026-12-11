using System;
using System.IO;
using System.Media;

namespace Clipador
{
    // The "clip!" chime, played the instant the hotkey is pressed (before the clip is written).
    // Synthesized once into an in-memory WAV and preloaded, so playing it costs nothing and
    // starts within a few milliseconds: two quick rising bell notes with a soft tail.
    static class ClipSound
    {
        static SoundPlayer clip, recStart, recStop;

        public static void Preload()
        {
            if (clip != null) return;
            try
            {
                clip = Make(Build(new[] { 0.000, 0.065 }, new[] { 1318.5, 1975.5 }));            // E6 -> B6: "clip!"
                recStart = Make(Build(new[] { 0.000, 0.070, 0.140 }, new[] { 784.0, 1174.7, 1568.0 })); // G5 D6 G6: going up, "recording"
                recStop = Make(Build(new[] { 0.000, 0.080 }, new[] { 1568.0, 1046.5 }));          // G6 -> C6: going down, "saved"
            }
            catch { clip = null; }
        }

        static SoundPlayer Make(byte[] wav) { SoundPlayer p = new SoundPlayer(new MemoryStream(wav)); p.Load(); return p; }

        public static void Play() { Fire(ref clip); }
        public static void PlayRecordStart() { Fire(ref recStart); }
        public static void PlayRecordStop() { Fire(ref recStop); }

        static void Fire(ref SoundPlayer p)
        {
            Preload();
            try { if (p != null) p.Play(); } catch { }
        }

        static byte[] Build(double[] at, double[] freq)
        {
            const int rate = 48000;
            int n = (int)(rate * (at[at.Length - 1] + 0.28));
            float[] s = new float[n];
            for (int k = 0; k < at.Length; k++)
                Note(s, rate, at[k], freq[k], k == at.Length - 1 ? 0.34f : 0.30f, k == at.Length - 1 ? 0.090 : 0.050); // the last note rings longer
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            int bytes = n * 2;
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + bytes);
            w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(bytes);
            for (int i = 0; i < n; i++)
            {
                float v = s[i];
                v = v / (1f + Math.Abs(v) * 0.4f); // gentle soft clip where the notes overlap
                w.Write((short)(Math.Max(-1f, Math.Min(1f, v)) * 32000));
            }
            w.Flush();
            return ms.ToArray();
        }

        // A bell-like tone: 2 ms attack, exponential decay, a quiet octave and a faint inharmonic shimmer.
        static void Note(float[] s, int rate, double start, double f, float amp, double decay)
        {
            int i0 = (int)(start * rate);
            for (int i = i0; i < s.Length; i++)
            {
                double t = (i - i0) / (double)rate;
                double env = Math.Min(1.0, t / 0.002) * Math.Exp(-t / decay);
                if (env < 0.0005 && t > 0.01) break;
                double v = Math.Sin(2 * Math.PI * f * t) + 0.22 * Math.Sin(2 * Math.PI * f * 2 * t) * Math.Exp(-t / (decay * 0.5))
                         + 0.06 * Math.Sin(2 * Math.PI * f * 2.76 * t) * Math.Exp(-t / (decay * 0.3));
                s[i] += (float)(v * env * amp);
            }
        }
    }
}
