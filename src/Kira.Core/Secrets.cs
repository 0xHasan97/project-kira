using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kira.Core;

/// <summary>DPAPI-backed secret store scoped to the current Windows account.</summary>
public static class Secrets
{
    private const string StoreName = "secrets";
    private const string RootName = "KIRA";
    private const string LegacyRootName = "Fusion";
    private const string EntropyPrefix = "KIRA.v1.";
    private const string LegacyEntropyPrefix = "Fusion.v1.";
    public const string ApiKeyName = "api_key";
    public const string GoogleClientSecretName = "google_client_secret";

    private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string DirectoryPath => Path.Combine(AppData, RootName, StoreName);
    private static string LegacyDirectoryPath => Path.Combine(AppData, LegacyRootName, StoreName);

    private static string PathFor(string name)
    {
        var safe = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(safe) || safe != name)
            throw new ArgumentException("Secret name must be a plain file name.", nameof(name));
        return Path.Combine(DirectoryPath, safe + ".dpapi");
    }

    private static byte[] Entropy(string name) => Encoding.UTF8.GetBytes(EntropyPrefix + name);
    private static byte[] LegacyEntropy(string name) => Encoding.UTF8.GetBytes(LegacyEntropyPrefix + name);

    public static void Set(string name, string value)
    {
        Directory.CreateDirectory(DirectoryPath);
        var plain = Encoding.UTF8.GetBytes(value);
        var blob = ProtectedData.Protect(plain, Entropy(name), DataProtectionScope.CurrentUser);
        var path = PathFor(name);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, blob);
        File.Move(tmp, path, overwrite: true);
        CryptographicOperations.ZeroMemory(plain);
    }

    public static string Get(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) return "";
        var blob = File.ReadAllBytes(path);
        try { return Decode(blob, Entropy(name)); }
        catch (CryptographicException)
        {
            try
            {
                var legacy = Decode(blob, LegacyEntropy(name));
                Set(name, legacy); // re-encrypt under current entropy
                return legacy;
            }
            catch (CryptographicException) { return ""; }
        }
    }

    private static string Decode(byte[] blob, byte[] entropy)
    {
        var plain = ProtectedData.Unprotect(blob, entropy, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Carries settings and DPAPI blobs from the earlier Fusion root into KIRA, then strips any plaintext key.</summary>
    public static void MigrateLegacy()
    {
        MigrateLegacySecrets();
        var legacyConfig = Path.Combine(AppData, LegacyRootName, "config.json");
        if (!File.Exists(legacyConfig)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(legacyConfig));
            if (doc.RootElement.TryGetProperty("ApiKey", out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var legacyKey = prop.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(legacyKey) && string.IsNullOrEmpty(Get(ApiKeyName)))
                    Set(ApiKeyName, legacyKey);
            }
        }
        catch (JsonException) { return; }

        if (File.Exists(KiraConfig.ConfigPath)) return;
        try
        {
            var cfg = JsonSerializer.Deserialize<KiraConfig>(File.ReadAllText(legacyConfig));
            if (cfg is null) return;
            cfg.ApiKey = "";
            cfg.Save();
        }
        catch (JsonException) { /* ignore malformed legacy config */ }
    }

    private static void MigrateLegacySecrets()
    {
        if (!Directory.Exists(LegacyDirectoryPath)) return;
        Directory.CreateDirectory(DirectoryPath);
        foreach (var file in Directory.EnumerateFiles(LegacyDirectoryPath, "*.dpapi"))
        {
            var dest = Path.Combine(DirectoryPath, Path.GetFileName(file));
            if (!File.Exists(dest)) File.Copy(file, dest);
        }
    }
}
