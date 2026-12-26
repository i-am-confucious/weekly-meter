using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WeeklyMeter;

internal sealed class ReleaseClient(string publicKey)
{
    private const string Repo = "i-am-confucious/weekly-meter";
    private const string Latest = $"https://api.github.com/repos/{Repo}/releases/latest";
    private const string FileName = "WeeklyMeter.exe";
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    });
    private readonly HttpClient http = Shared;
    internal ReleaseClient(string publicKey, HttpClient client) : this(publicKey) => http = client;
    internal string? VerifiedHash { get; private set; }

    internal static bool Verify(string publicKey, Version version, string sha256, byte[] signature)
    {
        if (signature.Length != 64 || version.Build < 0 || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
            return false;
        try
        {
            using var key = ECDsa.Create();
            byte[] der = Convert.FromBase64String(publicKey);
            key.ImportSubjectPublicKeyInfo(der, out int used);
            if (used != der.Length || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                return false;
            // The signed message binds the Windows binary to its exact version.
            var message = Encoding.ASCII.GetBytes($"{FileName}\n{version.ToString(3)}\n{sha256.ToLowerInvariant()}\n");
            return key.VerifyData(message, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException) { return false; }
    }

    public async Task<Version?> DownloadAsync(Version installed, string? destination, CancellationToken token,
        Action<Version>? available = null)
    {
        VerifiedHash = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        token = timeout.Token;
        using var metadata = await GetAsync(Latest, token);
        await metadata.Content.LoadIntoBufferAsync(512 * 1024, token);
        using var document = JsonDocument.Parse(await metadata.Content.ReadAsByteArrayAsync(token));
        var release = document.RootElement;
        string? tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag is not ['v', ..] || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision != -1 || tag != $"v{version}")
            throw new InvalidDataException("Invalid stable release.");
        if (version <= installed) return null;

        // Construct URLs locally. Only follow GitHub's own asset redirects.
        (string Url, long Size, string Hash) Asset(string name)
        {
            var asset = release.GetProperty("assets").EnumerateArray()
                .Single(a => a.GetProperty("name").GetString() == name);
            string url = $"https://github.com/{Repo}/releases/download/{tag}/{name}";
            if (asset.GetProperty("state").GetString() != "uploaded" ||
                asset.GetProperty("browser_download_url").GetString() != url ||
                asset.GetProperty("digest").GetString() is not { Length: 71 } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid release asset.");
            return (url, asset.GetProperty("size").GetInt64(), digest[7..].ToLowerInvariant());
        }
        var exe = Asset(FileName);
        var sig = Asset(FileName + ".sig");
        if (exe.Size is <= 0 or > 192 * 1024 * 1024 || sig.Size != 64) throw new InvalidDataException();
        using var proof = await GetAsync(sig.Url, token);
        await proof.Content.LoadIntoBufferAsync(64, token);
        byte[] signature = await proof.Content.ReadAsByteArrayAsync(token);
        if (Convert.ToHexStringLower(SHA256.HashData(signature)) != sig.Hash ||
            !Verify(publicKey, version, exe.Hash, signature))
            throw new InvalidDataException("Update signature failed verification.");

        // A notice authenticates the release. Only a verified download sets VerifiedHash.
        token.ThrowIfCancellationRequested();
        available?.Invoke(version);
        token.ThrowIfCancellationRequested();
        if (destination == null) return version;

        using var response = await GetAsync(exe.Url, token);
        if (response.Content.Headers.ContentLength is long length && length != exe.Size)
            throw new InvalidDataException("Incorrect update size.");
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // CreateNew must succeed before taking ownership of cleanup.
        var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            await using (file)
            {
                var buffer = new byte[81920];
                long remaining = exe.Size;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    if ((remaining -= read) < 0) throw new InvalidDataException("Oversized update.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (remaining != 0 || Convert.ToHexStringLower(hash.GetHashAndReset()) != exe.Hash)
                    throw new InvalidDataException("Update contents failed verification.");
            }
            token.ThrowIfCancellationRequested();
            VerifiedHash = exe.Hash;
            return version;
        }
        catch
        {
            File.Delete(destination);
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken token)
    {
        var uri = new Uri(url);
        for (int redirects = 0; redirects <= 4; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("WeeklyMeter");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (url == Latest || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { } location)
                    throw new HttpRequestException("Could not retrieve release.", null, response.StatusCode);
                uri = new Uri(uri, location);
                if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                    uri.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or
                        "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new InvalidDataException("Untrusted release redirect.");
            }
        }
        throw new InvalidDataException("Too many release redirects.");
    }
}
