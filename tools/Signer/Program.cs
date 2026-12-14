using System.Security.Cryptography;

var keyFile = Environment.GetEnvironmentVariable("MTDESK_SIGNING_KEY")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mtdesk", "release-key.pem");

switch (args)
{
    case ["keygen"]:
        if (File.Exists(keyFile))
        {
            Console.Error.WriteLine($"Já existe uma chave em {keyFile}. Nada foi alterado.");
            return 1;
        }
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
            File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());
            Console.WriteLine($"Chave privada: {keyFile} (faça backup e nunca publique)");
            Console.WriteLine($"Chave pública (UpdatePublicKey): {Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())}");
        }
        return 0;

    case ["sign", var file]:
        using (var key = ECDsa.Create())
        {
            key.ImportFromPem(File.ReadAllText(keyFile));
            using var stream = File.OpenRead(file);
            File.WriteAllBytes(file + ".sig", key.SignData(stream, HashAlgorithmName.SHA256));
            Console.WriteLine($"Assinatura gravada em {file}.sig");
        }
        return 0;

    default:
        Console.Error.WriteLine("Uso: Signer keygen | Signer sign <arquivo>");
        return 1;
}
