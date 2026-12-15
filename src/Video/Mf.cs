using System.Runtime.InteropServices;

namespace MTDesk.Video;

// Media Foundation, o que o Windows já traz para H.264. As chamadas vão pela tabela virtual dos objetos COM,
// como na captura DXGI, para não depender de biblioteca. O número de cada método é a posição dele na interface.
internal static class Mf
{
    public static readonly Guid Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    public static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid AsyncFlag = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    public static readonly Guid AsyncUnlock = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");

    public static readonly Guid CategoryEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid TransformId = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid EventGeneratorId = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
    public static readonly Guid CodecApiId = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid DecoderClass = new("62CE7E72-4C71-4d20-B15D-452831A87D9D");

    public static readonly Guid ApiLowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid ApiForceKey = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid ApiBitrate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid ApiRateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid ApiGop = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid ApiBFrames = new("8d390aac-dc5c-4200-b57f-814d04babab2");

    public const int NeedMoreInput = unchecked((int)0xC00D6D72);
    public const int StreamChange = unchecked((int)0xC00D6D61);
    public const int NotAccepting = unchecked((int)0xC00D36B5);
    public const int NoEvents = unchecked((int)0xC00D3E80);

    private static readonly object Sync = new();
    private static bool _started;

    public static void Start()
    {
        lock (Sync)
        {
            if (_started) return;
            Check(MFStartup(0x00020070, 0));
            _started = true;
        }
    }

    public static void Check(int result)
    {
        if (result < 0) throw new COMException($"Media Foundation: 0x{result:X8}", result);
    }

    public static T Method<T>(IntPtr self, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    public static void Release(ref IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        Marshal.Release(obj);
        obj = IntPtr.Zero;
    }

    public static IntPtr Query(IntPtr obj, Guid id)
    {
        Check(Marshal.QueryInterface(obj, ref id, out var result));
        return result;
    }

    // Atributos (IMFAttributes), comuns a tipos de mídia, amostras e ao próprio transformador.
    private delegate int GetU32Call(IntPtr self, ref Guid key, out uint value);
    private delegate int SetU32Call(IntPtr self, ref Guid key, uint value);
    private delegate int SetU64Call(IntPtr self, ref Guid key, ulong value);
    private delegate int SetGuidCall(IntPtr self, ref Guid key, ref Guid value);
    private delegate int GetU64Call(IntPtr self, ref Guid key, out ulong value);

    public static bool TryGetUInt(IntPtr o, Guid key, out uint value) => Method<GetU32Call>(o, 7)(o, ref key, out value) >= 0;
    public static ulong GetULong(IntPtr o, Guid key) { Check(Method<GetU64Call>(o, 8)(o, ref key, out var v)); return v; }
    public static void Set(IntPtr o, Guid key, uint value) => Check(Method<SetU32Call>(o, 21)(o, ref key, value));
    public static void Set(IntPtr o, Guid key, ulong value) => Check(Method<SetU64Call>(o, 22)(o, ref key, value));
    public static void Set(IntPtr o, Guid key, Guid value) => Check(Method<SetGuidCall>(o, 24)(o, ref key, ref value));
    public static ulong Pair(int a, int b) => ((ulong)(uint)a << 32) | (uint)b;

    public static IntPtr CreateType(Guid subtype, int width, int height, int fps, uint? bitrate = null, uint? profile = null)
    {
        Check(MFCreateMediaType(out var type));
        Set(type, MajorType, Video);
        Set(type, Subtype, subtype);
        Set(type, FrameSize, Pair(width, height));
        Set(type, FrameRate, Pair(fps, 1));
        Set(type, PixelAspect, Pair(1, 1));
        Set(type, Interlace, 2u); // progressivo
        if (bitrate is { } b) Set(type, AvgBitrate, b);
        if (profile is { } p) Set(type, Profile, p);
        return type;
    }

    // Uma amostra com um buffer de memória do tamanho pedido.
    public static (IntPtr Sample, IntPtr Buffer) CreateSample(int size)
    {
        Check(MFCreateSample(out var sample));
        Check(MFCreateMemoryBuffer(size, out var buffer));
        Check(Method<AddBufferCall>(sample, 42)(sample, buffer));
        return (sample, buffer);
    }

    private delegate int AddBufferCall(IntPtr self, IntPtr buffer);
    private delegate int LockCall(IntPtr self, out IntPtr data, out int max, out int length);
    private delegate int UnlockCall(IntPtr self);
    private delegate int SetLengthCall(IntPtr self, int length);
    private delegate int SetTimeCall(IntPtr self, long value);
    private delegate int ContiguousCall(IntPtr self, out IntPtr buffer);

    public static void Write(IntPtr buffer, ReadOnlySpan<byte> data)
    {
        Check(Method<LockCall>(buffer, 3)(buffer, out var memory, out int max, out _));
        try
        {
            if (data.Length > max) throw new InvalidOperationException("Dados maiores que o buffer.");
            Marshal.Copy(data.ToArray(), 0, memory, data.Length);
        }
        finally { Method<UnlockCall>(buffer, 4)(buffer); }
        Check(Method<SetLengthCall>(buffer, 6)(buffer, data.Length));
    }

    public static void Stamp(IntPtr sample, long time, long duration)
    {
        Check(Method<SetTimeCall>(sample, 36)(sample, time));
        Check(Method<SetTimeCall>(sample, 38)(sample, duration));
    }

    // Como Read, mas reaproveita o vetor quando o tamanho é o mesmo: um quadro por vez não deve ir para o coletor de lixo.
    public static void ReadInto(IntPtr sample, ref byte[] target)
    {
        Check(Method<ContiguousCall>(sample, 41)(sample, out var buffer));
        try
        {
            Check(Method<LockCall>(buffer, 3)(buffer, out var memory, out _, out int length));
            try
            {
                if (target.Length != length) target = new byte[length];
                Marshal.Copy(memory, target, 0, length);
            }
            finally { Method<UnlockCall>(buffer, 4)(buffer); }
        }
        finally { Release(ref buffer); }
    }

    // Todo o conteúdo da amostra, em um só pedaço.
    public static byte[] Read(IntPtr sample)
    {
        Check(Method<ContiguousCall>(sample, 41)(sample, out var buffer));
        try
        {
            Check(Method<LockCall>(buffer, 3)(buffer, out var memory, out _, out int length));
            try
            {
                var data = new byte[length];
                Marshal.Copy(memory, data, 0, length);
                return data;
            }
            finally { Method<UnlockCall>(buffer, 4)(buffer); }
        }
        finally { Release(ref buffer); }
    }

    public static void Clear(IntPtr buffer) => Check(Method<SetLengthCall>(buffer, 6)(buffer, 0));

    // Parâmetros do codificador (ICodecAPI); valores que ele não aceitar são ignorados.
    private delegate int SetValueCall(IntPtr self, ref Guid api, IntPtr variant);

    public static void Codec(IntPtr api, Guid key, uint value)
    {
        if (api == IntPtr.Zero) return;
        var variant = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(variant, i, 0);
            Marshal.WriteInt16(variant, 0, 19); // VT_UI4
            Marshal.WriteInt32(variant, 8, (int)value);
            Method<SetValueCall>(api, 9)(api, ref key, variant);
        }
        finally { Marshal.FreeHGlobal(variant); }
    }

    public static void Codec(IntPtr api, Guid key, bool value)
    {
        if (api == IntPtr.Zero) return;
        var variant = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(variant, i, 0);
            Marshal.WriteInt16(variant, 0, 11); // VT_BOOL
            Marshal.WriteInt16(variant, 8, (short)(value ? -1 : 0));
            Method<SetValueCall>(api, 9)(api, ref key, variant);
        }
        finally { Marshal.FreeHGlobal(variant); }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputBuffer
    {
        public uint Stream;
        public IntPtr Sample;
        public uint Status;
        public IntPtr Events;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputInfo
    {
        public uint Flags, Size, Alignment;
    }

    // Os métodos de IMFTransform.
    public delegate int GetOutputInfoCall(IntPtr self, uint stream, out OutputInfo info);
    public delegate int GetAttributesCall(IntPtr self, out IntPtr attributes);
    public delegate int GetTypeCall(IntPtr self, uint stream, uint index, out IntPtr type);
    public delegate int SetTypeCall(IntPtr self, uint stream, IntPtr type, uint flags);
    public delegate int GetCurrentTypeCall(IntPtr self, uint stream, out IntPtr type);
    public delegate int MessageCall(IntPtr self, int message, UIntPtr parameter);
    public delegate int ProcessInputCall(IntPtr self, uint stream, IntPtr sample, uint flags);
    public delegate int ProcessOutputCall(IntPtr self, uint flags, uint count, ref OutputBuffer buffers, out uint status);
    public delegate int GetEventCall(IntPtr self, uint flags, out IntPtr mediaEvent);
    public delegate int EventTypeCall(IntPtr self, out uint type);
    public delegate int ActivateCall(IntPtr self, ref Guid id, out IntPtr result);

    // Codificadores H.264 deste PC: ativadores prontos para criar o objeto.
    public static List<IntPtr> Encoders(uint flags)
    {
        var input = Marshal.AllocHGlobal(32);
        var output = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.Copy(Video.ToByteArray().Concat(Nv12.ToByteArray()).ToArray(), 0, input, 32);
            Marshal.Copy(Video.ToByteArray().Concat(H264.ToByteArray()).ToArray(), 0, output, 32);
            var category = CategoryEncoder;
            Check(MFTEnumEx(ref category, flags, input, output, out var array, out uint count));
            var list = new List<IntPtr>();
            for (int i = 0; i < count; i++) list.Add(Marshal.ReadIntPtr(array, i * IntPtr.Size));
            Marshal.FreeCoTaskMem(array);
            return list;
        }
        finally
        {
            Marshal.FreeHGlobal(input);
            Marshal.FreeHGlobal(output);
        }
    }

    public static IntPtr Create(Guid classId)
    {
        var id = TransformId;
        Check(CoCreateInstance(ref classId, IntPtr.Zero, 1, ref id, out var result));
        return result;
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(int size, out IntPtr buffer);
    [DllImport("mfplat.dll")] private static extern int MFTEnumEx(ref Guid category, uint flags, IntPtr input, IntPtr output, out IntPtr activates, out uint count);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid id, out IntPtr result);
}
