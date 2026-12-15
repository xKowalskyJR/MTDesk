using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MTDesk;

// Grava na área de trabalho os arquivos recebidos do outro computador.
// Nada é sobrescrito e nenhum nome recebido consegue sair dessa pasta.
public sealed class FileReceiver : IDisposable
{
    private const string Partial = ".mtdesk-parcial";
    private static readonly string[] Reserved =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    private readonly string _destination;
    // Nome de pasta enviado -> nome escolhido aqui, para os arquivos da mesma pasta ficarem juntos.
    private readonly Dictionary<string, string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private FileStream? _file;
    private string _final = "";
    private string _name = "";
    private long _expected;
    private string? _error;

    public FileReceiver(string? destination = null)
    {
        _destination = string.IsNullOrWhiteSpace(destination)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : destination;
        try { Directory.CreateDirectory(_destination); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    public void NewBatch() => _folders.Clear();

    public void Begin(ReadOnlySpan<byte> payload)
    {
        Cancel();
        _error = null;
        _name = "";
        if (payload.Length < 9)
        {
            _error = Loc.T("Pedido inválido.");
            return;
        }
        _expected = BinaryPrimitives.ReadInt64LittleEndian(payload);
        var relative = Encoding.UTF8.GetString(payload[8..]);
        var parts = relative.Split('/');
        _name = parts[^1];
        if (_expected < 0 || parts.Length > 32 || !parts.All(IsValid))
        {
            _error = Loc.T("Nome de arquivo inválido.");
            return;
        }

        try
        {
            var folder = _destination;
            if (parts.Length > 1)
            {
                if (!_folders.TryGetValue(parts[0], out var chosen))
                {
                    chosen = Path.GetFileName(Unused(Path.Combine(_destination, parts[0])));
                    _folders[parts[0]] = chosen;
                }
                folder = Path.Combine([_destination, chosen, .. parts[1..^1]]);
                Directory.CreateDirectory(folder);
            }
            _final = Path.Combine(folder, parts[^1]);
            if (Path.GetFullPath(_final).Length > 32000 || !Path.GetFullPath(_final).StartsWith(
                    Path.GetFullPath(_destination).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                _error = Loc.T("Nome de arquivo inválido.");
                return;
            }
            _file = new FileStream(Unused(_final + Partial), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            // Um atalho de pasta plantado no caminho levaria o arquivo para outro lugar.
            if (!IsInside(_file.SafeFileHandle, _destination))
            {
                Cancel();
                _error = Loc.T("A pasta de destino aponta para fora da área de trabalho.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Cancel();
            _error = e.Message;
        }
    }

    public void Write(byte[] chunk)
    {
        if (_file is null) return;
        try
        {
            if (_file.Length + chunk.Length > _expected) throw new IOException(Loc.T("O arquivo chegou maior do que o anunciado."));
            _file.Write(chunk);
        }
        catch (IOException e)
        {
            Cancel();
            _error = e.Message;
        }
    }

    // Devolve o nome com que o arquivo ficou salvo, ou o motivo da falha.
    public (bool Ok, string Text) End()
    {
        if (_file is null) return (false, $"{_name}: {_error ?? Loc.T("nenhum arquivo em andamento.")}");
        try
        {
            if (_file.Length != _expected) throw new IOException(Loc.T("O arquivo chegou incompleto."));
            var partial = _file.Name;
            _file.Dispose();
            _file = null;
            var saved = Unused(_final);
            File.Move(partial, saved);
            return (true, Path.GetFileName(saved));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Cancel();
            return (false, $"{_name}: {e.Message}");
        }
    }

    // Apaga o que ficou pela metade.
    public void Cancel()
    {
        if (_file is null) return;
        var path = _file.Name;
        _file.Dispose();
        _file = null;
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"arquivo incompleto não apagado: {e.Message}");
        }
    }

    public void Dispose() => Cancel();

    private static bool IsValid(string part) =>
        part.Length is > 0 and <= 240
        && part is not ("." or "..")
        && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !part.EndsWith('.') && !part.EndsWith(' ')
        && !Reserved.Contains(part.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase);

    private static string Unused(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    private static bool IsInside(SafeFileHandle file, string folder)
    {
        using var directory = CreateFile(folder, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            3 /* abrir existente */, 0x02000000 /* permite abrir pasta */, IntPtr.Zero);
        if (directory.IsInvalid) return false;
        var root = FinalPath(directory);
        var target = FinalPath(file);
        return root.Length > 0 && target.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[32768];
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        return length == 0 || length >= buffer.Length ? "" : new string(buffer, 0, (int)length);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, char[] path, uint length, uint flags);
}
