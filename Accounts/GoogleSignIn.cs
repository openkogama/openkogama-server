using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenKogama.Accounts;

public sealed record GoogleUser(string Subject, string? Email);

public sealed class GoogleSignIn(string client)
{
    const string KeysUrl = "https://www.googleapis.com/oauth2/v3/certs";
    const int MaxToken = 4096;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    static readonly TimeSpan KeysLife = TimeSpan.FromHours(1);
    static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    readonly SemaphoreSlim _fetching = new(1, 1);
    Dictionary<string, RSAParameters> _keys = [];
    long _expires;
    long _retry;

    public static GoogleSignIn? FromEnvironment() =>
        Environment.GetEnvironmentVariable("OPENKOGAMA_GOOGLE_CLIENT") is { Length: > 0 } client ? new GoogleSignIn(client) : null;

    public async Task<GoogleUser?> CheckAsync(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxToken) return null;
        string[] parts = token.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            if (JsonNode.Parse(Base64Url.DecodeFromChars(parts[0])) is not JsonObject header || JsonNode.Parse(Base64Url.DecodeFromChars(parts[1])) is not JsonObject claims)
                return null;
            if (header["alg"]?.GetValue<string>() != "RS256" || header["kid"]?.GetValue<string>() is not string kid) return null;
            if (await KeyAsync(kid) is not RSAParameters key) return null;
            using RSA rsa = RSA.Create(key);
            if (!rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                return null;

            if (claims["iss"]?.GetValue<string>() is not ("accounts.google.com" or "https://accounts.google.com")) return null;
            if (claims["aud"]?.GetValue<string>() != client) return null;
            if (claims["exp"]?.GetValue<long>() is not long expires || expires < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            if (claims["sub"]?.GetValue<string>() is not { Length: > 0 } subject) return null;
            bool verified = claims["email_verified"] is JsonValue flag && flag.TryGetValue(out bool value) && value;
            return new GoogleUser(subject, verified ? claims["email"]?.GetValue<string>() : null);
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or CryptographicException)
        {
            return null;
        }
    }

    async Task<RSAParameters?> KeyAsync(string kid)
    {
        await _fetching.WaitAsync();
        try
        {
            long now = Environment.TickCount64;
            if (now > _expires || (!_keys.ContainsKey(kid) && now > _retry))
            {
                _keys = await FetchKeysAsync();
                _expires = now + (long)KeysLife.TotalMilliseconds;
                _retry = now + (long)Minute.TotalMilliseconds;
            }
            return _keys.TryGetValue(kid, out RSAParameters key) ? key : null;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or FormatException or InvalidOperationException)
        {
            Console.WriteLine($"google: {error.Message}");
            return null;
        }
        finally
        {
            _fetching.Release();
        }
    }

    static async Task<Dictionary<string, RSAParameters>> FetchKeysAsync()
    {
        var keys = new Dictionary<string, RSAParameters>();
        if (JsonNode.Parse(await Http.GetStringAsync(KeysUrl))?["keys"] is not JsonArray list) return keys;
        foreach (JsonNode? key in list)
            if (key?["kid"]?.GetValue<string>() is string kid && key["n"]?.GetValue<string>() is string n && key["e"]?.GetValue<string>() is string e)
                keys[kid] = new RSAParameters { Modulus = Base64Url.DecodeFromChars(n), Exponent = Base64Url.DecodeFromChars(e) };
        return keys;
    }
}
