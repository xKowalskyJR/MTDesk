using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace MTDesk;

// Som do Windows via WASAPI, sempre em PCM 48 kHz, 16 bits, estéreo. O Windows converte o que for preciso.
public static class Audio
{
    private const int Rate = 48_000;
    private const int FrameBytes = 4;
    private const long BufferTime = 2_000_000; // 200 ms em unidades de 100 ns
    private const uint Loopback = 0x00020000, Convert = 0x80000000 | 0x08000000;
    private const uint Silent = 0x2;

    // Gravação e reprodução abrem uma de cada vez.
    private static readonly object Opening = new();

    // Grava o que está tocando neste PC enquanto "wanted" for verdadeiro.
    public static void Capture(Func<bool> wanted, Action<byte[]> send, CancellationToken stop)
    {
        var client = Open(flow: 0, Loopback | Convert);
        var id = typeof(IAudioCaptureClient).GUID;
        Check(client.GetService(ref id, out var service));
        var capture = (IAudioCaptureClient)service;
        Check(client.Start());
        try
        {
            while (wanted() && !stop.WaitHandle.WaitOne(20))
            {
                Check(capture.GetNextPacketSize(out uint pending));
                while (pending > 0)
                {
                    Check(capture.GetBuffer(out var data, out uint frames, out uint flags, out _, out _));
                    byte[]? chunk = null;
                    if ((flags & Silent) == 0 && frames > 0)
                    {
                        chunk = new byte[frames * FrameBytes];
                        Marshal.Copy(data, chunk, 0, chunk.Length);
                    }
                    Check(capture.ReleaseBuffer(frames));
                    if (chunk is not null) send(chunk);
                    Check(capture.GetNextPacketSize(out pending));
                }
            }
        }
        finally
        {
            client.Stop();
            Marshal.ReleaseComObject(capture);
            Marshal.ReleaseComObject(client);
        }
    }

    // Toca os blocos da fila até ela ser fechada.
    public static void Play(BlockingCollection<byte[]> chunks)
    {
        var client = Open(flow: 0, Convert);
        var id = typeof(IAudioRenderClient).GUID;
        Check(client.GetService(ref id, out var service));
        var render = (IAudioRenderClient)service;
        Check(client.GetBufferSize(out uint size));
        Check(client.Start());
        try
        {
            foreach (var chunk in chunks.GetConsumingEnumerable())
            {
                int offset = 0;
                while (offset + FrameBytes <= chunk.Length && !chunks.IsAddingCompleted)
                {
                    Check(client.GetCurrentPadding(out uint used));
                    uint frames = Math.Min(size - used, (uint)((chunk.Length - offset) / FrameBytes));
                    if (frames == 0)
                    {
                        Thread.Sleep(5);
                        continue;
                    }
                    Check(render.GetBuffer(frames, out var target));
                    Marshal.Copy(chunk, offset, target, (int)frames * FrameBytes);
                    Check(render.ReleaseBuffer(frames, 0));
                    offset += (int)frames * FrameBytes;
                }
            }
        }
        finally
        {
            client.Stop();
            Marshal.ReleaseComObject(render);
            Marshal.ReleaseComObject(client);
        }
    }

    private static IAudioClient Open(int flow, uint flags)
    {
        lock (Opening) return Activate(flow, flags);
    }

    // O enumerador e o dispositivo podem ser o mesmo objeto para as duas threads, então ficam para o coletor de lixo.
    private static IAudioClient Activate(int flow, uint flags)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        Check(enumerator.GetDefaultAudioEndpoint(flow, 0, out var device));
        var id = typeof(IAudioClient).GUID;
        Check(device.Activate(ref id, 23, IntPtr.Zero, out var activated));
        var client = (IAudioClient)activated;

        var format = new WaveFormat
        {
            Tag = 1,
            Channels = 2,
            SamplesPerSecond = Rate,
            BytesPerSecond = Rate * FrameBytes,
            BlockAlign = FrameBytes,
            BitsPerSample = 16,
        };
        Check(client.Initialize(0, flags, BufferTime, 0, ref format, IntPtr.Zero));
        return client;
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public short Tag;
        public short Channels;
        public int SamplesPerSecond;
        public int BytesPerSecond;
        public short BlockAlign;
        public short BitsPerSample;
        public short ExtraSize;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long shared, out long exclusive);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
