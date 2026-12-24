using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Login;

/// <summary>ASP.NET Core Identity's hasher (PBKDF2, HMAC-SHA512, random salt) and the password rules.</summary>
public sealed class PasswordService
{
    public const int MinimumLength = 12;
    public const string Rules = "Use at least 12 characters. A short sentence works well. It cannot contain your user name.";

    private static readonly string[] TooCommon = ["password", "rosmerta", "welcome", "qwerty", "123456"];

    private readonly PasswordHasher<object> _hasher = new(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));
    private readonly string _decoy;
    private static readonly object User = new();

    public PasswordService() => _decoy = Hash(CreateTemporary());

    public string Hash(string password) => _hasher.HashPassword(User, password);

    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(User, hash, password) != PasswordVerificationResult.Failed;

    /// <summary>Spends the same time as a real check, so response time does not reveal whether a user exists.</summary>
    public void VerifyDecoy(string password) => Verify(_decoy, password);

    public static void Validate(string password, string userName)
    {
        if (password.Length < MinimumLength)
            throw new BusinessRuleException($"Use at least {MinimumLength} characters.", "NewPassword");
        if (password.Contains(userName, StringComparison.OrdinalIgnoreCase))
            throw new BusinessRuleException("The password cannot contain your user name.", "NewPassword");
        // A common word is fine inside a longer phrase, but not as most of the password.
        if (TooCommon.Any(w => password.Contains(w, StringComparison.OrdinalIgnoreCase) && password.Length - w.Length < 8) || password.Distinct().Count() < 5)
            throw new BusinessRuleException("This password is too easy to guess. Try a longer phrase.", "NewPassword");
    }

    /// <summary>Readable aloud: no characters that look alike.</summary>
    public static string CreateTemporary()
    {
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
        return string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(letters, 4)));
    }
}
