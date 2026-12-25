using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

// Publisher utility only. The private key stays in the Windows user key store.
const string keyName = "WeeklyMeter.Release.P256.v1";
var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
if (args is ["init"] && !CngKey.Exists(keyName, provider))
{
    using var created = CngKey.Create(CngAlgorithm.ECDsaP256, keyName,
        new CngKeyCreationParameters { Provider = provider, KeyUsage = CngKeyUsages.Signing,
            ExportPolicy = CngExportPolicies.None });
}
if (!CngKey.Exists(keyName, provider)) throw new InvalidOperationException("Release key unavailable.");
using var key = CngKey.Open(keyName, provider);
if (key.ExportPolicy != CngExportPolicies.None) throw new InvalidOperationException("Unexpected export policy.");
using var signer = new ECDsaCng(key);
string publicKey = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
if (args is ["init"])
{
    Console.WriteLine(publicKey);
    return;
}
if (args is not ["sign", string exe, string expectedHash, string expectedKey] ||
    Path.GetFileName(exe) != "WeeklyMeter.exe" || expectedKey != publicKey)
    throw new ArgumentException("Expected sign, WeeklyMeter.exe path, SHA-256 and pinned public key.");
using var input = File.OpenRead(exe);
var hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("File changed.");
var version = Version.Parse(FileVersionInfo.GetVersionInfo(exe).FileVersion!);
if (version.Revision != 0) throw new InvalidDataException("Expected a three-part version.");
byte[] message = Encoding.ASCII.GetBytes($"WeeklyMeter.exe\n{version.ToString(3)}\n{hash}\n");
byte[] signature = signer.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
if (!signer.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
    throw new InvalidDataException("Signature verification failed.");
using var output = new FileStream(exe + ".sig", FileMode.CreateNew, FileAccess.Write);
output.Write(signature);
Console.WriteLine($"Signed {version.ToString(3)}  {hash}");
