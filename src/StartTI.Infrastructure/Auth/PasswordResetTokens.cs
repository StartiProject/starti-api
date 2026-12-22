using System.Security.Cryptography;
using System.Text;
using StartTI.Application.Abstractions;

namespace StartTI.Infrastructure.Auth;

internal sealed class PasswordResetTokens : IPasswordResetTokens
{
    public GeneratedSecret Generate()
    {
        var value = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new GeneratedSecret(value, Hash(value));
    }

    public string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
