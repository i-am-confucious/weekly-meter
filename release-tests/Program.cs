using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WeeklyMeter;

// Synthetic releases only. Generate a fresh key pair and random bytes on each run.
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
var version = new Version(1, 3, 0);
const string bin = "WeeklyMeter.exe", sig = bin + ".sig";
var bytes = RandomNumberGenerator.GetBytes(85000);
string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
string hash = Digest(bytes);
var proof = key.SignData(Encoding.ASCII.GetBytes($"WeeklyMeter.exe\n1.3.0\n{hash}\n"),
    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
int count = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    count++;
}
Check(ReleaseClient.Verify(publicKey, version, hash.ToUpperInvariant(), proof), "valid signature");
Check(!ReleaseClient.Verify(publicKey, new Version(1, 3, 1), hash, proof), "version bound");
Check(!ReleaseClient.Verify(publicKey, version, hash, proof[..63]), "truncated signature");
Check(!ReleaseClient.Verify("invalid", version, hash, proof), "malformed key");
var legacy = JsonSerializer.Deserialize<Preferences>("""{"FiveHours":true,"AutoUpdate":false}""")!;
Check(legacy is { Animations: true, Balloons: true, PopSound: true, MergeSound: true, ResetSound: true }, "legacy motion defaults");
Check(legacy is { SplitSound: true, RubSound: true, Volume: 70, FiveHours: true, AutoUpdate: false }, "legacy sound defaults");
var quietSplits = legacy with { Animations = false, SplitSound = false, RubSound = false, Volume = 37 };
Check(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(quietSplits)) == quietSplits,
    "preserve volume and muted split sound when animations are off");
Check(JsonSerializer.Deserialize<Preferences>("""{"MergeSound":false,"Balloons":false,"Volume":0}""") is
    { MergeSound: false, SplitSound: true, Volume: 0 }, "mute keeps split preference independent of merge and balloons");
Check((legacy with { Volume = -8 }).Volume == 0 && (legacy with { Volume = 115 }).Volume == 100,
    "volume clamped to slider range");
Check(JsonSerializer.Deserialize<Preferences>("{}") == new Preferences(), "missing keys match fresh install");
Check(JsonSerializer.Deserialize<Preferences>("""{"ResetSound":false}""") is
    { Animations: true, Balloons: true, PopSound: true, ResetSound: false }, "existing reset mute independent of pop sound");
var mutedPops = legacy with { PopSound = false };
Check(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(mutedPops)) is
    { Balloons: true, PopSound: false, ResetSound: true }, "muting pops preserves balloons and reset chime");
var hiddenPops = mutedPops with { Balloons = false, Animations = false };
Check(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(hiddenPops)) == hiddenPops,
    "preserve muted pop preference when balloons are off");
Check(JsonSerializer.Deserialize<Preferences>("""{"Balloons":false,"PopSound":false}""") is
    { Animations: true, MergeSound: true }, "merge sound independent of balloons");
var mutedMerge = legacy with { Animations = false, MergeSound = false };
Check(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(mutedMerge)) == mutedMerge,
    "preserve muted merge preference while animations are off");
Check(JsonSerializer.Deserialize<Preferences>("""{"Animations":false}""") is
    { Animations: false, Balloons: true, ResetSound: true }, "master switch retains balloon preference and sound");
var motionOff = legacy with { Animations = false, Balloons = false, ResetSound = false, LastReadVersion = "1.4.0" };
Check(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(motionOff)) == motionOff,
    "persist motion and sound alongside existing choices");
Check(legacy.HasNews(version, true) && !new Preferences().HasNews(version, false), "upgrade vs first install");
var read = legacy with { LastReadVersion = version.ToString() };
var restored = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(read))!;
Check(restored.FiveHours && !restored.AutoUpdate && !restored.HasNews(version, true), "reading notes preserves settings");
Check(restored.HasNews(new Version(1, 4, 0), true) && !restored.HasNews(new Version(1, 2, 0), true),
    "new notes only for a later version");
using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
Check(!ReleaseClient.Verify(Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()), version, hash, proof),
    "wrong publisher");

async Task Run(string name, string tag = "v1.3.0", bool draft = false, bool preview = false,
    bool sameOrOlder = false, bool valid = false, string? redirect = null, bool loop = false,
    bool duplicate = false, bool missing = false, string? digest = null, long? size = null,
    byte[]? binary = null, byte[]? signature = null, bool exists = false, bool wrongUrl = false,
    bool cancel = false, bool expectBinary = false, bool noticeOnly = false,
    bool cancelOnProof = false, bool cancelOnNotice = false)
{
    string file = Path.Combine(Path.GetTempPath(), $"weekly-meter-{Guid.NewGuid():N}.tmp");
    const string api = "https://api.github.com/repos/i-am-confucious/weekly-meter/releases/latest";
    string url = $"https://github.com/i-am-confucious/weekly-meter/releases/download/{tag}/";
    signature ??= proof;
    var assets = new List<object>();
    object executable = new { name = bin, state = "uploaded", size = size ?? bytes.Length,
        digest = digest ?? "sha256:" + hash, browser_download_url = wrongUrl ? url + "bogus" : url + bin };
    assets.Add(executable);
    if (duplicate) assets.Add(executable);
    if (!missing) assets.Add(new { name = sig, state = "uploaded", size = signature.Length,
        digest = "sha256:" + Digest(signature), browser_download_url = url + sig });
    var metadata = JsonSerializer.SerializeToUtf8Bytes(new { tag_name = tag, draft, prerelease = preview, assets });
    using var stop = new CancellationTokenSource();
    int calls = 0, notices = 0;
    bool requestedBinary = false, unexpected = false;
    using var client = new HttpClient(new Handler(request =>
    {
        calls++;
        if (request.Method != HttpMethod.Get || request.Headers.Authorization != null ||
            request.Headers.Contains("Cookie") || request.Headers.UserAgent.Count == 0)
            unexpected = true;
        string? uri = request.RequestUri?.AbsoluteUri;
        if (uri == api) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(metadata) };
        if (uri == url + sig)
        {
            if (cancelOnProof) stop.Cancel();
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(signature) };
        }
        if (uri == url + bin || (valid || loop) && uri == redirect)
        {
            if (notices != 1) unexpected = true;
            requestedBinary = true;
            if (redirect != null && (uri == url + bin || loop))
                return new(HttpStatusCode.Found) { Headers = { Location = new Uri(redirect) } };
            var stream = new MemoryStream(binary ?? bytes);
            return new(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        }
        unexpected = true;
        return new(HttpStatusCode.NotFound);
    }));
    var reader = new ReleaseClient(publicKey, client);
    if (exists) File.WriteAllText(file, "preserved");
    try
    {
        if (cancel) stop.Cancel();
        Version? found = null;
        bool failed = false, cancelled = false;
        void OnAvailable(Version newer)
        {
            notices++;
            if (calls != 2 || requestedBinary || newer != version || reader.VerifiedHash != null)
                unexpected = true;
            if (cancelOnNotice) stop.Cancel();
        }
        try { found = await reader.DownloadAsync(new Version(1, 2, 1), noticeOnly ? null : file, stop.Token, OnAvailable); }
        catch (OperationCanceledException) { cancelled = failed = true; }
        catch (Exception e) when (e is InvalidDataException or IOException or HttpRequestException or
                                      InvalidOperationException) { failed = true; }
        Check(cancelled == (cancel || cancelOnProof || cancelOnNotice), name + " cancellation");
        Check(notices == (valid || expectBinary || cancelOnNotice ? 1 : 0), name + " notification");
        Check(!unexpected && calls <= 7 && requestedBinary == (valid && !noticeOnly || expectBinary), name + " requests");
        if (sameOrOlder)
            Check(!failed && found == null && reader.VerifiedHash == null && calls == 1 && !File.Exists(file), name);
        else if (valid && noticeOnly)
            Check(!failed && found == version && reader.VerifiedHash == null && calls == 2 && !File.Exists(file), name);
        else if (valid)
            Check(!failed && found == version && reader.VerifiedHash == hash &&
                bytes.SequenceEqual(File.ReadAllBytes(file)), name);
        else
            Check(failed && reader.VerifiedHash == null &&
                (exists ? File.ReadAllText(file) == "preserved" : !File.Exists(file)), name);
    }
    finally { File.Delete(file); }
}

await Run("direct", valid: true);
await Run("notice only", valid: true, noticeOnly: true);
await Run("notice for same version", tag: "v1.2.1", sameOrOlder: true, noticeOnly: true);
await Run("notice for older version", tag: "v1.2.0", sameOrOlder: true, noticeOnly: true);
await Run("notice for forged release", signature: new byte[64], noticeOnly: true);
await Run("cancel during authentication", cancelOnProof: true);
await Run("cancel before binary", cancelOnNotice: true);
await Run("cancel notice only", cancelOnNotice: true, noticeOnly: true);
const string cdn = "https://release-assets.githubusercontent.com/example";
await Run("GitHub asset redirect", valid: true, redirect: cdn);
await Run("no update", tag: "v1.2.1", sameOrOlder: true);
await Run("no downgrade", tag: "v1.0.0", sameOrOlder: true);
await Run("draft", draft: true);
await Run("prerelease", preview: true);
foreach (var tag in new[] { "1.3.0", "v01.3.0", "v1.3", "v1.3.0.1", "v1.3.0-rc1", "v1.3.0/other" })
    await Run("invalid tag " + tag, tag: tag);
await Run("replayed signature", tag: "v1.4.0");
await Run("duplicate executable", duplicate: true);
await Run("missing signature", missing: true);
await Run("unexpected URL", wrongUrl: true);
await Run("altered signature", signature: new byte[64]);
await Run("wrong digest", digest: "sha256:" + Digest(proof));
await Run("missing digest", digest: "");
await Run("excessive size", size: 200 * 1024 * 1024);
await Run("wrong length", binary: bytes[..100], expectBinary: true);
await Run("corruption", binary: new byte[bytes.Length], expectBinary: true);
await Run("existing file", exists: true, expectBinary: true);
await Run("redirect loop", redirect: cdn, loop: true, expectBinary: true);
foreach (var uri in new[] { "http://github.com/download", "https://github.com.example.org/x",
                           "https://github.com:8443/x", "https://user@github.com/x" })
    await Run("unsafe redirect " + uri, redirect: uri, expectBinary: true);
await Run("cancel", cancel: true);
Console.WriteLine($"{count} release checks passed.");

sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(respond(request));
    }
}
