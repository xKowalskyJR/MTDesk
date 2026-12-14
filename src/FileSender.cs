using System.Buffers.Binary;
using System.Text;

namespace MTDesk;

// O lado da conexão por onde os arquivos saem.
public interface IFileChannel
{
    event Action<bool, string>? FileResultReceived;
    CancellationToken Disconnected { get; }
    void Send(Msg type, byte[]? payload = null);
    void SendChunk(byte[] chunk, CancellationToken cancel);
}

public sealed record SendItem(string Source, string Name, long Size);

// Envia arquivos e pastas para a área de trabalho do outro computador, um de cada vez.
public sealed class FileSender
{
    private readonly IFileChannel _connection;
    private volatile TaskCompletionSource<(bool Ok, string Text)>? _reply;

    public FileSender(IFileChannel connection)
    {
        _connection = connection;
        connection.FileResultReceived += (ok, text) => _reply?.TrySetResult((ok, text));
    }

    // Pastas entram com todo o conteúdo. Atalhos de pasta são ignorados para não dar voltas.
    public static List<SendItem> Collect(IEnumerable<string> paths)
    {
        var items = new List<SendItem>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var path in paths)
        {
            if (File.Exists(path))
                items.Add(new SendItem(path, Path.GetFileName(path), new FileInfo(path).Length));
            else if (Directory.Exists(path))
            {
                var root = new DirectoryInfo(path);
                var name = root.Parent is null ? "Unidade" : root.Name;
                foreach (var file in root.EnumerateFiles("*", options))
                {
                    var inner = Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/');
                    items.Add(new SendItem(file.FullName, $"{name}/{inner}", file.Length));
                }
            }
        }
        return items;
    }

    // Bloqueia até terminar; chame fora da thread da janela. Devolve o que deu errado.
    public List<string> Send(IReadOnlyList<SendItem> items, Action<long, string> progress, CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, _connection.Disconnected);
        var errors = new List<string>();
        long sent = 0;
        _connection.Send(Msg.FileBatch);
        foreach (var item in items)
        {
            linked.Token.ThrowIfCancellationRequested();
            progress(sent, item.Name);
            long before = sent;
            bool started = false;
            try
            {
                using var file = File.OpenRead(item.Source);
                long size = file.Length;
                var name = Encoding.UTF8.GetBytes(item.Name);
                var header = new byte[8 + name.Length];
                BinaryPrimitives.WriteInt64LittleEndian(header, size);
                name.CopyTo(header, 8);

                _reply = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
                _connection.Send(Msg.FileStart, header);
                started = true;

                for (long left = size; left > 0;)
                {
                    var chunk = new byte[Math.Min(left, Protocol.FileChunkSize)];
                    file.ReadExactly(chunk);
                    _connection.SendChunk(chunk, linked.Token);
                    left -= chunk.Length;
                    sent += chunk.Length;
                    progress(sent, item.Name);
                }

                _connection.Send(Msg.FileEnd);
                if (!_reply.Task.Wait(TimeSpan.FromMinutes(1), linked.Token))
                    errors.Add(Loc.F("{0}: o computador remoto não confirmou o recebimento.", item.Name));
                else if (!_reply.Task.Result.Ok)
                    errors.Add(_reply.Task.Result.Text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (started) _connection.Send(Msg.FileCancel);
                errors.Add($"{item.Name}: {e.Message}");
            }
            catch (OperationCanceledException)
            {
                if (started) _connection.Send(Msg.FileCancel);
                throw;
            }
            sent = before + item.Size;
        }
        return errors;
    }
}
