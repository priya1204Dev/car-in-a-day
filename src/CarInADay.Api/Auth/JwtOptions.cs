namespace CarInADay.Api.Auth;

/// <summary>
/// JWT settings. Issuer, audience and lifetime live in appsettings.json.
/// SigningKey comes only from user-secrets or an environment variable (SEC-05).
/// </summary>
public sealed class JwtOptions
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "";
    public string Audience { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 60;

    /// <summary>Base64-encoded key of at least 256 bits.</summary>
    public string SigningKey { get; set; } = "";

    public byte[] KeyBytes()
    {
        try { return Convert.FromBase64String(SigningKey); }
        catch (FormatException) { return []; }
    }
}
