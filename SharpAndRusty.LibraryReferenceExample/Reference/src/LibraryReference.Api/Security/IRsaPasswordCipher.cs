namespace LibraryReference.Api.Security;

/// <summary>
/// Encrypts and verifies user passwords using RSA (OAEP-SHA256).
/// </summary>
public interface IRsaPasswordCipher
{
    string Encrypt(string plaintextPassword);
    bool Verify(string plaintextPassword, string encryptedPasswordBase64);
}
