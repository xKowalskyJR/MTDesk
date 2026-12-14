using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace MTDesk;

public sealed record Release(Version Version, Uri Executable, Uri Signature);

public sealed class Updater
{
    public const string WaitArgument = "--wait";
    private const string ExecutableAsset = "MTDesk.exe";
    private const string SignatureAsset = "MTDesk.exe.sig";
    private const long MaxDownload = 300 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _repository;
    private readonly string _publicKey;

    public static Version CurrentVersion { get; } = Normalize(typeof(Updater).Assembly.GetName().Version!);

    public bool IsConfigured => _repository.Length > 0 && _publicKey.Length > 0;

    public Updater() : this(Metadata("UpdateRepository"), Metadata("UpdatePublicKey"), new HttpClientHandler()) { }

    public Updater(string repository, string publicKey, HttpMessageHandler handler)
    {
        _repository = repository;
        _publicKey = publicKey;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"MTDesk/{CurrentVersion}");
    }

    public async Task<Release?> CheckAsync()
    {
        using var response = await _http.GetAsync($"https://api.github.com/repos/{_repository}/releases/latest");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) return null;
        version = Normalize(version);
        if (version <= CurrentVersion) return null;

        Uri? executable = null, signature = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            var url = new Uri(asset.GetProperty("browser_download_url").GetString()!);
            if (url.Scheme != Uri.UriSchemeHttps) continue;
            if (name == ExecutableAsset) executable = url;
            else if (name == SignatureAsset) signature = url;
        }
        return executable is null || signature is null ? null : new Release(version, executable, signature);
    }

    // Baixa, confere a assinatura e a versão, e só então troca o executável.
    public async Task InstallAsync(Release release, string target, IProgress<(long Done, long? Total)>? progress = null)
    {
        var download = target + ".new";
        try
        {
            await DownloadAsync(release.Executable, download, progress);
            var signature = await _http.GetByteArrayAsync(release.Signature);

            if (!VerifySignature(download, signature))
                throw new InvalidDataException(Loc.T("A assinatura da atualização é inválida. Nada foi instalado."));

            // A versão está dentro do arquivo assinado, o que impede reinstalar uma versão antiga.
            if (!Version.TryParse(FileVersionInfo.GetVersionInfo(download).FileVersion, out var version)
                || Normalize(version) != release.Version || release.Version <= CurrentVersion)
                throw new InvalidDataException(Loc.T("A versão do arquivo baixado difere da anunciada. Nada foi instalado."));

            var old = target + ".old";
            File.Delete(old);
            File.Move(target, old);
            try { File.Move(download, target); }
            catch
            {
                File.Move(old, target);
                throw;
            }
        }
        finally
        {
            if (File.Exists(download)) File.Delete(download);
        }
    }

    // Falhas de rede, disco ou de um arquivo inválido; o resto é erro do programa.
    public static bool IsExpected(Exception e) => e is HttpRequestException or TaskCanceledException or IOException
        or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException;

    public static void Restart(bool autostart)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add(WaitArgument);
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        if (autostart) info.ArgumentList.Add(Host.Startup.Argument);
        Process.Start(info);
        System.Windows.Application.Current.Shutdown();
    }

    public static void RemoveOldVersion()
    {
        try { File.Delete(Environment.ProcessPath + ".old"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public bool VerifySignature(string file, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(_publicKey), out _);
        using var stream = File.OpenRead(file);
        return key.VerifyData(stream, signature, HashAlgorithmName.SHA256);
    }

    private async Task DownloadAsync(Uri url, string path, IProgress<(long, long?)>? progress)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync();
        await using var file = File.Create(path);

        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            total += read;
            if (total > MaxDownload) throw new InvalidDataException(Loc.T("Arquivo de atualização grande demais."));
            await file.WriteAsync(buffer.AsMemory(0, read));
            progress?.Report((total, response.Content.Headers.ContentLength));
        }
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static string Metadata(string key) =>
        typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value ?? "";
}
