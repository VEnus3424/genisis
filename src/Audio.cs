using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;

namespace Clipador
{
    // Captures what the PC is playing (WASAPI loopback of the default output device) and streams it
    // to ffmpeg through a named pipe as float32 stereo 48 kHz.
    //
    // Timing: sample n written to the pipe always represents wall-clock time Origin + n/48000.
    // Gaps (nothing playing, device switch) are filled with silence and drift is trimmed, so the
    // audio track stays locked to the video track, whose timestamps use the same Origin.
    class AudioLoopback
    {
        public const int Rate = 48000;
        public const int Channels = 2;
        const int LoopbackLatencyMs = 20;

        readonly string pipeName;
        readonly Stopwatch clock; // started at the recording origin
        NamedPipeServerStream pipe;
        Thread thread;
        volatile bool stop;

        public string PipePath { get { return @"\\.\pipe\" + pipeName; } }

        readonly double originWall;            // wall time (unix s) of clock = 0
        double videoStartWall = double.NaN;    // wall time of the first video frame, reported by ffmpeg
        MemoryStream hold = new MemoryStream(); // timeline from the origin, kept until the video start is known
        bool flushed;

        // Audio sample 0 sent to ffmpeg must be the moment of the first video frame (whose pts is 0).
        // ffmpeg reports that moment on stderr; until then the audio timeline is held in memory.
        public void SetVideoStart(double wall) { videoStartWall = wall; }

        public AudioLoopback(string name, Stopwatch originClock, double originWallSeconds)
        {
            pipeName = name;
            clock = originClock;
            originWall = originWallSeconds;
            pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
        }

        public void Start()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "audio-loopback";
            thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
        }

        public void Stop()
        {
            stop = true;
            try { pipe.Dispose(); } catch { }
            if (thread != null) thread.Join(2000);
        }

        // ---------------------------------------------------------------- main loop

        void Run()
        {
            try
            {
                IAsyncResult ar = pipe.BeginWaitForConnection(null, null);
                while (!ar.AsyncWaitHandle.WaitOne(200)) if (stop) return;
                pipe.EndWaitForConnection(ar);
            }
            catch { return; }

            Capture cap = null;
            string capId = null;
            long written = 0;
            long lastDeviceCheck = 0;
            float[] pending = new float[Rate * Channels];
            int pendingFrames = 0;
            byte[] bytes = new byte[0];

            try
            {
                while (!stop)
                {
                    long nowMs = clock.ElapsedMilliseconds;
                    if (cap == null || nowMs - lastDeviceCheck > 1000)
                    {
                        lastDeviceCheck = nowMs;
                        string id = DefaultDeviceId();
                        if (cap == null || id != capId)
                        {
                            if (cap != null) cap.Dispose();
                            cap = null;
                            capId = id;
                            if (id != null)
                            {
                                try { cap = new Capture(); }
                                catch (Exception e) { Log.Write("audio: falha ao abrir dispositivo: " + e.Message); cap = null; }
                            }
                        }
                    }

                    pendingFrames = 0;
                    if (cap != null)
                    {
                        try { pendingFrames = cap.Read(ref pending); }
                        catch (Exception e)
                        {
                            Log.Write("audio: dispositivo perdido (" + e.Message + "), reabrindo");
                            cap.Dispose(); cap = null; capId = null;
                        }
                    }

                    long target = (long)(clock.Elapsed.TotalSeconds * Rate);
                    long after = written + pendingFrames;

                    int pad = 0;
                    int skip = 0;
                    if (after < target - Rate * 30 / 1000)          // more than 30 ms behind: silence gap
                        pad = (int)(target - Rate * 10 / 1000 - after);
                    else if (after > target + Rate * 100 / 1000)    // device clock running ahead: drop
                        skip = (int)Math.Min(pendingFrames, after - target);

                    int outFrames = pad + pendingFrames - skip;
                    if (outFrames > 0)
                    {
                        int nbytes = outFrames * Channels * 4;
                        if (bytes.Length < nbytes) bytes = new byte[nbytes];
                        Array.Clear(bytes, 0, pad * Channels * 4);
                        Buffer.BlockCopy(pending, skip * Channels * 4, bytes, pad * Channels * 4, (pendingFrames - skip) * Channels * 4);
                        Emit(bytes, nbytes);
                        written += outFrames;
                    }
                    Thread.Sleep(5);
                }
            }
            catch (IOException) { }            // ffmpeg closed the pipe
            catch (ObjectDisposedException) { }
            catch (Exception e) { Log.Write("audio: " + e); }
            finally
            {
                if (cap != null) cap.Dispose();
            }
        }

        void Emit(byte[] b, int n)
        {
            if (flushed) { pipe.Write(b, 0, n); return; }
            hold.Write(b, 0, n);
            double vs = videoStartWall;
            bool timeout = clock.Elapsed.TotalSeconds > 10;
            if (double.IsNaN(vs) && !timeout) return;
            // + LoopbackLatency: loopback packets arrive ~20 ms after they were played (device period + engine buffer).
            long skipFrames = (double.IsNaN(vs) ? 0 : (long)Math.Round((vs - originWall) * Rate)) + Rate * LoopbackLatencyMs / 1000;
            if (double.IsNaN(vs)) Log.Write("audio: inicio do video nao informado, sincronia aproximada");
            long skipBytes = Math.Max(0, skipFrames) * Channels * 4;
            byte[] all = hold.ToArray();
            if (skipFrames < 0) pipe.Write(new byte[-skipFrames * Channels * 4], 0, (int)(-skipFrames * Channels * 4));
            if (skipBytes < all.Length) pipe.Write(all, (int)skipBytes, all.Length - (int)skipBytes);
            Log.Write("audio: alinhado ao primeiro quadro (" + Math.Round((vs - originWall) * 1000) + " ms apos a origem)");
            hold = null;
            flushed = true;
        }

        static string DefaultDeviceId()
        {
            try
            {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                try
                {
                    IMMDevice dev;
                    if (en.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out dev) != 0 || dev == null) return null;
                    try
                    {
                        string id;
                        dev.GetId(out id);
                        return id;
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
                finally { Marshal.ReleaseComObject(en); }
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- one WASAPI loopback session

        class Capture : IDisposable
        {
            IMMDevice device;
            IAudioClient client;
            IAudioCaptureClient capture;
            int devChannels, devRate, bits;
            bool isFloat;
            int blockAlign;
            byte[] raw = new byte[0];
            float[] stereo = new float[0];
            // linear resampler state
            double rsPos;
            float prevL, prevR;

            public Capture()
            {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                try
                {
                    Check(en.GetDefaultAudioEndpoint(0, 1, out device), "GetDefaultAudioEndpoint");
                }
                finally { Marshal.ReleaseComObject(en); }

                Guid iidClient = typeof(IAudioClient).GUID;
                object o;
                Check(device.Activate(ref iidClient, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out o), "Activate");
                client = (IAudioClient)o;

                IntPtr fmt;
                Check(client.GetMixFormat(out fmt), "GetMixFormat");
                try
                {
                    ushort tag = (ushort)Marshal.ReadInt16(fmt, 0);
                    devChannels = Marshal.ReadInt16(fmt, 2);
                    devRate = Marshal.ReadInt32(fmt, 4);
                    blockAlign = Marshal.ReadInt16(fmt, 12);
                    bits = Marshal.ReadInt16(fmt, 14);
                    isFloat = tag == 3;
                    if (tag == 0xFFFE)
                    {
                        byte[] g = new byte[16];
                        Marshal.Copy(new IntPtr(fmt.ToInt64() + 24), g, 0, 16);
                        isFloat = new Guid(g) == new Guid("00000003-0000-0010-8000-00aa00389b71");
                    }
                    // 200 ms shared-mode loopback buffer
                    Check(client.Initialize(0 /*shared*/, 0x00020000 /*LOOPBACK*/, 2000000, 0, fmt, IntPtr.Zero), "Initialize");
                }
                finally { Marshal.FreeCoTaskMem(fmt); }

                Guid iidCap = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref iidCap, out o), "GetService");
                capture = (IAudioCaptureClient)o;
                Check(client.Start(), "Start");
                Log.Write("audio: capturando som do sistema (" + devRate + " Hz, " + devChannels + " canais, " + bits + " bits" + (isFloat ? " float" : "") + ")");
            }

            // Drains every available packet into dst as float stereo 48 kHz. Returns frames written.
            public int Read(ref float[] dst)
            {
                int total = 0;
                while (true)
                {
                    uint next;
                    Check(capture.GetNextPacketSize(out next), "GetNextPacketSize");
                    if (next == 0) break;
                    IntPtr data; uint frames, flags; ulong devPos, qpc;
                    Check(capture.GetBuffer(out data, out frames, out flags, out devPos, out qpc), "GetBuffer");
                    int n = (int)frames;
                    if (stereo.Length < n * 2) stereo = new float[n * 2];
                    if ((flags & 2) != 0 || n == 0) Array.Clear(stereo, 0, n * 2); // SILENT
                    else
                    {
                        int nb = n * blockAlign;
                        if (raw.Length < nb) raw = new byte[nb];
                        Marshal.Copy(data, raw, 0, nb);
                        ToStereo(raw, n, stereo);
                    }
                    capture.ReleaseBuffer(frames);
                    total = Resample(stereo, n, ref dst, total);
                }
                return total;
            }

            float Sample(byte[] b, int frame, int ch)
            {
                int off = frame * blockAlign + ch * (bits / 8);
                if (isFloat) return BitConverter.ToSingle(b, off);
                switch (bits)
                {
                    case 16: return BitConverter.ToInt16(b, off) / 32768f;
                    case 24: return ((b[off] << 8 | b[off + 1] << 16 | b[off + 2] << 24) >> 8) / 8388608f;
                    case 32: return BitConverter.ToInt32(b, off) / 2147483648f;
                }
                return 0f;
            }

            void ToStereo(byte[] b, int n, float[] o)
            {
                for (int i = 0; i < n; i++)
                {
                    float l, r;
                    if (devChannels == 1) { l = r = Sample(b, i, 0); }
                    else if (devChannels >= 6)
                    {
                        // FL FR FC LFE (BL BR) (SL SR): fold center and surrounds into L/R
                        float c = Sample(b, i, 2) * 0.707f;
                        l = Sample(b, i, 0) + c + Sample(b, i, 4) * 0.707f;
                        r = Sample(b, i, 1) + c + Sample(b, i, 5) * 0.707f;
                        if (devChannels >= 8) { l += Sample(b, i, 6) * 0.707f; r += Sample(b, i, 7) * 0.707f; }
                        l *= 0.5f; r *= 0.5f;
                    }
                    else { l = Sample(b, i, 0); r = Sample(b, i, 1); }
                    o[i * 2] = l; o[i * 2 + 1] = r;
                }
            }

            int Resample(float[] src, int n, ref float[] dst, int dstFrames)
            {
                if (devRate == Rate)
                {
                    Ensure(ref dst, (dstFrames + n) * 2);
                    Array.Copy(src, 0, dst, dstFrames * 2, n * 2);
                    return dstFrames + n;
                }
                double step = (double)devRate / Rate;
                Ensure(ref dst, (dstFrames + (int)(n / step) + 4) * 2);
                // virtual input: index 0 = previous last sample, 1..n = src
                while (rsPos < n)
                {
                    int i = (int)rsPos;
                    float f = (float)(rsPos - i);
                    float aL = i == 0 ? prevL : src[(i - 1) * 2], aR = i == 0 ? prevR : src[(i - 1) * 2 + 1];
                    float bL = src[i * 2], bR = src[i * 2 + 1];
                    dst[dstFrames * 2] = aL + (bL - aL) * f;
                    dst[dstFrames * 2 + 1] = aR + (bR - aR) * f;
                    dstFrames++;
                    rsPos += step;
                }
                rsPos -= n;
                if (n > 0) { prevL = src[(n - 1) * 2]; prevR = src[(n - 1) * 2 + 1]; }
                return dstFrames;
            }

            static void Ensure(ref float[] a, int len)
            {
                if (a.Length < len) Array.Resize(ref a, Math.Max(len, a.Length * 2));
            }

            static void Check(int hr, string what)
            {
                if (hr < 0) throw new Exception(what + " falhou (0x" + hr.ToString("X8") + ")");
            }

            public void Dispose()
            {
                try { if (client != null) client.Stop(); } catch { }
                if (capture != null) { Marshal.ReleaseComObject(capture); capture = null; }
                if (client != null) { Marshal.ReleaseComObject(client); client = null; }
                if (device != null) { Marshal.ReleaseComObject(device); device = null; }
            }
        }

        // ---------------------------------------------------------------- COM interop

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint padding);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }
    }
}
