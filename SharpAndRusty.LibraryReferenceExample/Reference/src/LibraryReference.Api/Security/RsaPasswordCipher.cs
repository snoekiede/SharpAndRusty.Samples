using System.Security.Cryptography;
using System.Text;

namespace LibraryReference.Api.Security;

/// <summary>
/// RSA-based password encryption service (2048-bit OAEP-SHA256).
/// Persists a generated key pair under <c>App_Data/rsa-password-key.pem</c> unless
/// <c>Security:RsaPrivateKeyPem</c> is provided via configuration.
/// </summary>
public sealed class RsaPasswordCipher : IRsaPasswordCipher, IDisposable
{
    private readonly RSA _rsa;

    public RsaPasswordCipher(IConfiguration configuration, IHostEnvironment environment)
    {
        _rsa = RSA.Create(2048);

        var configuredPem = configuration["Security:RsaPrivateKeyPem"];
        if (!string.IsNullOrWhiteSpace(configuredPem))
        {
            _rsa.ImportFromPem(configuredPem);
            return;
        }

        var keyDirectory = Path.Combine(environment.ContentRootPath, "App_Data");
        var keyPath = Path.Combine(keyDirectory, "rsa-password-key.pem");

        if (File.Exists(keyPath))
        {
            var pem = File.ReadAllText(keyPath);
            _rsa.ImportFromPem(pem);
        }
        else
        {
            Directory.CreateDirectory(keyDirectory);
            var pem = _rsa.ExportPkcs8PrivateKeyPem();
            File.WriteAllText(keyPath, pem);
        }
    }

    public string Encrypt(string plaintextPassword)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintextPassword);

        var bytes = Encoding.UTF8.GetBytes(plaintextPassword);
        var encrypted = _rsa.Encrypt(bytes, RSAEncryptionPadding.OaepSHA256);
        return Convert.ToBase64String(encrypted);
    }

    public bool Verify(string plaintextPassword, string encryptedPasswordBase64)
    {
        if (string.IsNullOrEmpty(plaintextPassword) || string.IsNullOrWhiteSpace(encryptedPasswordBase64))
        {
            return false;
        }

        try
        {
            var ciphertext = Convert.FromBase64String(encryptedPasswordBase64);
            var decryptedBytes = _rsa.Decrypt(ciphertext, RSAEncryptionPadding.OaepSHA256);
            var candidateBytes = Encoding.UTF8.GetBytes(plaintextPassword);
            return CryptographicOperations.FixedTimeEquals(decryptedBytes, candidateBytes);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public void Dispose() => _rsa.Dispose();
}
