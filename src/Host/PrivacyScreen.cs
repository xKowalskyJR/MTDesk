using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MTDesk.Host;

// Tela preta no computador controlado enquanto houver alguém conectado.
// O Windows só deixa uma janela cobrir o menu Iniciar se o programa dela for assinado e estiver em
// "Arquivos de Programas". Por isso, ao ativar, é criado um certificado só deste computador, a janela
// é assinada com ele e a chave privada é apagada na hora. Desativar remove tudo.
public sealed class PrivacyScreen : IDisposable
{
    private const string Subject = "CN=MTDesk tela de privacidade";
    private const string ResourceName = "MTDeskTela.exe";

    private static string Helper => Path.Combine(AdminMode.Folder, ResourceName);
    private static string Marker => Path.Combine(AdminMode.Folder, "tela.versao");

    private const int MaxFailures = 5;
    private static readonly TimeSpan LockTime = TimeSpan.FromSeconds(60);

    private readonly Process _process;
    private readonly EventWaitHandle _alive;
    private readonly string _pipeName;
    private readonly Func<string, bool> _verify;
    private readonly Action<string> _log;
    private readonly Action _unlocked;
    private volatile NamedPipeServerStream? _pipe;
    private volatile bool _closing;

    public event Action? Lost;

    private PrivacyScreen(Process process, EventWaitHandle alive, string pipeName, Func<string, bool> verify,
        Action<string> log, Action unlocked)
    {
        _process = process;
        _alive = alive;
        _pipeName = pipeName;
        _verify = verify;
        _log = log;
        _unlocked = unlocked;
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => { if (!_closing) Lost?.Invoke(); };
    }

    // Instalada e da mesma versão que este executável.
    public static bool Installed =>
        File.Exists(Helper) && File.Exists(Marker) && File.ReadAllText(Marker) == Revision(Resource());

    // Roda elevado, no modo administrador.
    public static void Install()
    {
        var program = Resource();
        for (int attempt = 1; ; attempt++)
        {
            Remove();
            try
            {
                File.WriteAllBytes(Helper, program);
                Sign(Helper);
                File.WriteAllText(Marker, Revision(program));
                return;
            }
            // O antivírus pode estar lendo o arquivo recém-criado; vale tentar de novo.
            catch (Exception e) when (attempt < 3 && e is IOException or InvalidOperationException)
            {
                Log.Write($"tela preta, tentativa {attempt}: {e.Message}");
                Thread.Sleep(1500);
            }
            catch
            {
                Remove();
                throw;
            }
        }
    }

    public static void Remove()
    {
        using (var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine))
        {
            store.Open(OpenFlags.ReadWrite);
            foreach (var certificate in store.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, Subject, false))
                store.Remove(certificate);
        }
        KillLeftovers();
        File.Delete(Marker);
        File.Delete(Helper);
    }

    // Se o MTDesk fechar no instante em que a janela está abrindo, o Windows pode deixar o processo
    // parado antes de começar. Ele não mostra nada, mas prende o arquivo.
    private static void KillLeftovers()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ResourceName)))
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Log.Write($"tela preta: {e.Message}");
                }
            }
    }

    // Devolve null se a tela preta não puder ser mostrada.
    // verify confere a senha digitada diante da tela preta; unlocked é chamado quando ela está certa.
    public static PrivacyScreen? Start(Func<string, bool> verify, Action<string> log, Action unlocked)
    {
        if (!AdminMode.Active || !Installed) return null;
        KillLeftovers();

        var suffix = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\MTDesk.Tela.Pronta.{suffix}");
        var alive = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\MTDesk.Tela.Viva.{suffix}");
        var pipeName = $"MTDesk.Tela.Senha.{suffix}";

        var info = new ProcessStartInfo(Helper) { UseShellExecute = true };
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add($@"Local\MTDesk.Tela.Pronta.{suffix}");
        info.ArgumentList.Add($@"Local\MTDesk.Tela.Viva.{suffix}");
        info.ArgumentList.Add(pipeName);

        Process? process = null;
        try
        {
            process = Process.Start(info);
            var limit = Stopwatch.StartNew();
            while (process is { HasExited: false } && limit.ElapsedMilliseconds < 6000)
                if (ready.WaitOne(100))
                {
                    var screen = new PrivacyScreen(process, alive, pipeName, verify, log, unlocked);
                    screen.ListenForPassword();
                    return screen;
                }
            if (process is { HasExited: false }) process.Kill();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write($"tela preta: {e.Message}");
        }
        process?.Dispose();
        alive.Dispose();
        return null;
    }

    // Quem está diante do computador clica, a janela pede a senha e a manda por aqui. A senha é a mesma da
    // conexão. Só o usuário que roda o MTDesk consegue abrir este canal, e erros seguidos o travam por um minuto.
    private void ListenForPassword()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        var pipe = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.None, 0, 0, security);
        _pipe = pipe;
        new Thread(() => ServePasswords(pipe)) { IsBackground = true, Name = "senha-tela" }.Start();
    }

    private void ServePasswords(NamedPipeServerStream pipe)
    {
        int failures = 0;
        DateTime lockedUntil = DateTime.MinValue;
        try
        {
            while (!_closing)
            {
                pipe.WaitForConnection();
                try
                {
                    var length = new byte[2];
                    pipe.ReadExactly(length);
                    int size = length[0] | length[1] << 8;
                    if (size is 0 or > 256) continue;
                    var data = new byte[size];
                    pipe.ReadExactly(data);
                    string typed = Encoding.UTF8.GetString(data);

                    byte answer;
                    if (DateTime.UtcNow < lockedUntil) answer = 2;
                    else if (_verify(typed)) answer = 1;
                    else
                    {
                        answer = 0;
                        _log(Loc.T("Senha incorreta ao tentar desativar a tela preta."));
                        if (++failures >= MaxFailures)
                        {
                            failures = 0;
                            lockedUntil = DateTime.UtcNow + LockTime;
                        }
                    }

                    if (answer == 1)
                    {
                        _unlocked();
                        return;
                    }
                    pipe.WriteByte(answer);
                    pipe.Flush();
                }
                catch (IOException) { }
                finally
                {
                    if (pipe.IsConnected) pipe.Disconnect();
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // desligada enquanto esperava
        }
    }

    // Chamado a cada mensagem do outro lado.
    public void KeepAlive()
    {
        try
        {
            if (!_closing) _alive.Set();
        }
        catch (ObjectDisposedException) { } // desligada enquanto a mensagem chegava
    }

    public void Dispose()
    {
        _closing = true;
        try { _pipe?.Dispose(); }
        catch (IOException) { }
        try
        {
            if (!_process.HasExited) _process.Kill();
            _process.WaitForExit(3000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write($"tela preta: {e.Message}"); // o silêncio faz a janela se fechar sozinha
        }
        _process.Dispose();
        _alive.Dispose();
    }

    private static byte[] Resource()
    {
        using var source = typeof(PrivacyScreen).Assembly.GetManifestResourceStream(ResourceName)!;
        var copy = new MemoryStream();
        source.CopyTo(copy);
        return copy.ToArray();
    }

    private static string Revision(byte[] program) => Convert.ToHexString(SHA256.HashData(program));

    private static void Sign(string path)
    {
        string script = $$"""
            $ErrorActionPreference = 'Stop'
            $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject '{{Subject}}' `
                -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddYears(10)
            try {
                $public = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (,$cert.RawData)
                $store = New-Object Security.Cryptography.X509Certificates.X509Store 'Root', 'LocalMachine'
                $store.Open('ReadWrite')
                $store.Add($public)
                $store.Close()
                $result = Set-AuthenticodeSignature -FilePath '{{path}}' -Certificate $cert -HashAlgorithm SHA256
                if ($result.Status -ne 'Valid') { throw $result.StatusMessage }
            }
            finally {
                Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -DeleteKey
            }
            """;
        var file = Path.Combine(AdminMode.Folder, "assinar.ps1");
        File.WriteAllText(file, script, new UTF8Encoding(true));
        try
        {
            var windows = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
            var info = new ProcessStartInfo(Path.Combine(windows, "powershell.exe"),
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{file}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            // Só os módulos do Windows: nada de pasta que um programa sem privilégio possa alterar.
            info.Environment["PSModulePath"] = Path.Combine(windows, "Modules");
            using var process = Process.Start(info)!;
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000) || process.ExitCode != 0)
                throw new InvalidOperationException(Loc.T("O Windows não assinou a janela de privacidade. ") +
                    (errors.IsCompleted ? errors.Result.Trim() : ""));
        }
        finally
        {
            File.Delete(file);
        }
    }
}

// A tela preta de uma conexão, que quem controla pode ligar e desligar.
public sealed class SessionPrivacy(Action<PrivacyState> report, Action<string> log, Func<string, bool> verify) : IDisposable
{
    private readonly object _sync = new();
    private volatile PrivacyScreen? _cover;
    private volatile bool _ended;

    public void Show()
    {
        lock (_sync)
        {
            if (_ended) return;
            if (_cover is null)
            {
                var cover = PrivacyScreen.Start(verify, log, Unlocked);
                if (cover is null)
                {
                    log(Loc.T("Não foi possível mostrar a tela preta."));
                    report(PrivacyState.Failed);
                    return;
                }
                cover.Lost += () =>
                {
                    log(Loc.T("A tela preta foi fechada."));
                    report(PrivacyState.Failed);
                };
                _cover = cover;
            }
            report(PrivacyState.Active);
        }
    }

    // A senha foi digitada no próprio computador: a tela preta some e quem controla é avisado na hora.
    private void Unlocked()
    {
        lock (_sync)
        {
            if (_ended || _cover is null) return;
            _cover.Dispose();
            _cover = null;
        }
        log(Loc.T("A tela preta foi desativada no computador controlado, com a senha."));
        report(PrivacyState.Unlocked);
    }

    // Devolve true se o pedido foi atendido.
    public bool Toggle(bool on)
    {
        lock (_sync)
        {
            if (_ended) return false;
            try
            {
                if (on)
                {
                    if (!AdminMode.Active) throw new InvalidOperationException(Loc.T("O modo administrador está desligado."));
                    if (!PrivacyScreen.Installed) PrivacyScreen.Install();
                    Show();
                    log(Loc.T("Tela preta ligada remotamente."));
                }
                else
                {
                    _cover?.Dispose();
                    _cover = null;
                    log(Loc.T("Tela preta desligada remotamente."));
                    report(PrivacyState.Off);
                }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception)
            {
                log(Loc.F("Não foi possível mudar a tela preta: {0}", e.Message));
                report(on ? PrivacyState.Failed : _cover is null ? PrivacyState.Off : PrivacyState.Active);
                return false;
            }
        }
    }

    public void KeepAlive() => _cover?.KeepAlive();

    public void Dispose()
    {
        _ended = true;
        lock (_sync)
        {
            _cover?.Dispose();
            _cover = null;
        }
    }
}
