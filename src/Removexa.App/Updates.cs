// Finds and downloads new versions. A download is only accepted when `SHA256SUMS.txt` of the release has a valid
// signature of the update key and lists the file under its exact name. The name contains the version, so an old
// release cannot be passed off as a new one.

using System.Formats.Asn1;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Removexa.Platform;

namespace Removexa.App;

/// <summary>A published version that is newer than this one.</summary>
public sealed record Update(string Version, string Page);

/// <summary>Checks GitHub on request only. Downloads are verified with the built-in public key.</summary>
public interface IUpdater
{
    /// <summary><c>null</c> when this version is the latest. Throws <see cref="UpdateException"/>.</summary>
    Update? Check();

    /// <summary>Returns the verified file. Throws <see cref="UpdateException"/>.</summary>
    string Download(Update update);
}

public sealed class UpdateException(string message) : Exception(message);

public sealed class GitHubUpdater(Host host, Dirs dirs, string version) : IUpdater
{
    private const string Latest = "https://api.github.com/repos/IgorBabayan/removexa/releases/latest";
    private const string Downloads = "https://github.com/IgorBabayan/removexa/releases/download";
    private const long MaxDownload = 500_000_000;

    private readonly string _suffix =
        PackageSuffix(host.Family, Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 });

    private readonly string _target = Path.Combine(dirs.AppData(), "updates");

    /// <summary>Set by the release workflow: the base64 DER form of the key, on one line.</summary>
    private static string? PublicKey() => typeof(GitHubUpdater).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "UpdatePublicKey")
        ?.Value;

    /// <summary>The package that fits this installation.</summary>
    internal static string PackageSuffix(Family family, bool isAppImage) => family switch
    {
        Family.Windows => "win-x64-setup.exe",
        _ when isAppImage => "linux-x64.AppImage",
        Family.Debian => "linux-x64.deb",
        Family.Fedora or Family.Suse => "linux-x64.rpm",
        _ => "linux-x64.tar.gz",
    };

    private byte[] Bytes(string url, long limit)
    {
        try
        {
            using var client = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) })
            {
                Timeout = TimeSpan.FromSeconds(900),
            };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Removexa", version));
            if (!url.StartsWith("https://", StringComparison.Ordinal))
            {
                throw new UpdateException("Only encrypted connections are used");
            }
            using var response = client.Send(new HttpRequestMessage(HttpMethod.Get, url), HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"GitHub could not be reached: {(int)response.StatusCode} {response.ReasonPhrase}");
            }
            using var body = response.Content.ReadAsStream();
            var data = new MemoryStream();
            var buffer = new byte[1 << 16];
            int read;
            while ((read = body.Read(buffer)) > 0)
            {
                if (data.Length + read > limit)
                {
                    throw new UpdateException("The download is larger than expected");
                }
                data.Write(buffer, 0, read);
            }
            return data.ToArray();
        }
        catch (HttpRequestException error)
        {
            throw new UpdateException($"GitHub could not be reached: {error.Message}");
        }
        catch (Exception error) when (error is IOException or TaskCanceledException)
        {
            throw new UpdateException($"The download was interrupted: {error.Message}");
        }
    }

    public Update? Check()
    {
        string tag;
        try
        {
            using var json = JsonDocument.Parse(Bytes(Latest, 2_000_000));
            tag = json.RootElement.GetProperty("tag_name").GetString() ?? string.Empty;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpdateException("GitHub sent an unexpected answer");
        }
        var latest = tag.TrimStart('v');
        var found = ParseVersion(latest) ?? throw new UpdateException("The latest release has no valid version");
        var current = ParseVersion(version) ?? (0, 0, 0);
        return found.CompareTo(current) > 0
            ? new Update(latest, $"https://github.com/IgorBabayan/removexa/releases/tag/v{latest}")
            : null;
    }

    public string Download(Update update)
    {
        if (PublicKey() is not { Length: > 0 } key)
        {
            throw new UpdateException(
                "This build has no update key, so a download cannot be verified. Use the release page instead");
        }
        if (ParseVersion(update.Version) is null)
        {
            throw new UpdateException("The version is not valid");
        }
        var name = $"Removexa-{update.Version}-{_suffix}";
        var from = $"{Downloads}/v{update.Version}";
        var sums = Bytes($"{from}/SHA256SUMS.txt", 100_000);
        Verify(key, sums, Bytes($"{from}/SHA256SUMS.txt.sig", 10_000));
        var expected = Checksum(sums, name) ?? throw new UpdateException($"The release has no file {name}");
        var file = Bytes($"{from}/{name}", MaxDownload);
        if (Convert.ToHexStringLower(SHA256.HashData(file)) != expected)
        {
            throw new UpdateException("The downloaded file does not match its signed checksum and was discarded");
        }
        try
        {
            if (Directory.Exists(_target))
            {
                Directory.Delete(_target, recursive: true);
            }
            Directory.CreateDirectory(_target);
            var path = Path.Combine(_target, name);
            File.WriteAllBytes(path, file);
            return path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"The download could not be saved: {error.Message}");
        }
    }

    /// <summary><c>Major.Minor.Patch</c> and nothing else.</summary>
    internal static (uint Major, uint Minor, uint Patch)? ParseVersion(string text)
    {
        var parts = text.Split('.');
        return parts.Length == 3
            && uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            && uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
                ? (major, minor, patch)
                : null;
    }

    /// <summary><c>&lt;hash&gt;  &lt;name&gt;</c> lines, as <c>sha256sum</c> writes them.</summary>
    internal static string? Checksum(ReadOnlySpan<byte> sums, string name)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(sums);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        foreach (var line in text.Split('\n'))
        {
            var split = line.AsSpan().IndexOfAny(' ', '\t');
            if (split > 0 && line[split..].Trim().TrimStart('*') == name)
            {
                return line[..split].ToLowerInvariant();
            }
        }
        return null;
    }

    /// <param name="signature">The base64 text that <c>packaging/update-signing.sh</c> writes into a <c>.sig</c> file.</param>
    internal static void Verify(string key, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        static UpdateException Invalid(string what) => new($"The release was not accepted: {what}");

        byte[] der;
        try
        {
            der = Convert.FromBase64String(key);
        }
        catch (FormatException)
        {
            throw Invalid("the built-in update key is damaged");
        }
        byte[] signed;
        try
        {
            signed = Convert.FromBase64String(string.Concat(Encoding.ASCII.GetString(signature).Where(c => !char.IsWhiteSpace(c))));
        }
        catch (FormatException)
        {
            throw Invalid("its signature is damaged");
        }
        bool valid;
        try
        {
            valid = Algorithm(der) switch
            {
                "ecdsa" => VerifyEcdsa(der, message, signed),
                "rsa" => VerifyRsa(der, message, signed),
                _ => throw Invalid("the built-in update key has an unsupported type"),
            };
        }
        catch (CryptographicException)
        {
            throw Invalid("the built-in update key has an unsupported type");
        }
        if (!valid)
        {
            throw Invalid("its signature does not belong to Removexa");
        }
    }

    private static bool VerifyEcdsa(byte[] key, ReadOnlySpan<byte> message, byte[] signature)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(key, out _);
        return ecdsa.KeySize is 256 or 384
            && ecdsa.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    private static bool VerifyRsa(byte[] key, ReadOnlySpan<byte> message, byte[] signature)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(key, out _);
        return rsa.KeySize >= 2048
            && rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>Which kind of key a DER <c>SubjectPublicKeyInfo</c> holds.</summary>
    private static string? Algorithm(byte[] der)
    {
        try
        {
            var reader = new AsnReader(der, AsnEncodingRules.DER).ReadSequence().ReadSequence();
            return reader.ReadObjectIdentifier() switch
            {
                "1.2.840.10045.2.1" => "ecdsa",
                "1.2.840.113549.1.1.1" => "rsa",
                _ => null,
            };
        }
        catch (AsnContentException)
        {
            return null;
        }
    }
}
