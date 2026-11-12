using RunWise.Services.InjuryRisk;
using System.Security.Cryptography;
using System.Text.Json;

namespace RunWise.Services;

// Everything the injury risk feature keeps, stored on the device only
public class InjuryRiskState
{
    // Minimal copy of the run history (date, distance, pace, heart rate) so the daily
    // background check works offline and never needs the full run records
    public List<RunInput> Runs { get; set; } = new();
    public List<RiskAssessment> History { get; set; } = new();   // one per day, newest last
    public DateTime? LastHighAlertUtc { get; set; }
    public DateTime? EasySessionDay { get; set; }
}

// Encrypted JSON file (AES-256-CBC + HMAC-SHA256). The key lives in SecureStorage,
// which is backed by the Android Keystore.
public class InjuryRiskStore
{
    private const string FileName = "injury_risk.dat";
    private const string KeyName = "injury_risk_key_v1";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, FileName);

    public async Task<InjuryRiskState> LoadAsync()
    {
        try
        {
            if (!File.Exists(_path)) return new InjuryRiskState();
            var key = await GetKeyAsync(create: false);
            if (key == null) return new InjuryRiskState();
            var plain = Decrypt(await File.ReadAllBytesAsync(_path), key);
            return plain == null
                ? new InjuryRiskState()
                : JsonSerializer.Deserialize<InjuryRiskState>(plain, JsonOptions) ?? new InjuryRiskState();
        }
        catch (Exception ex)
        {
            // A restored backup without its Keystore key can't be read; start over,
            // the next run sync rebuilds it
            System.Diagnostics.Debug.WriteLine($"Injury risk store unreadable, resetting: {ex.Message}");
            return new InjuryRiskState();
        }
    }

    public async Task SaveAsync(InjuryRiskState state)
    {
        try
        {
            var key = await GetKeyAsync(create: true);
            if (key == null) return;
            var bytes = Encrypt(JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions), key);
            var tmp = _path + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Injury risk store save failed: {ex.Message}");
        }
    }

    public void Delete()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
        try { SecureStorage.Default.Remove(KeyName); } catch { }
    }

    private static async Task<byte[]?> GetKeyAsync(bool create)
    {
        try
        {
            var stored = await SecureStorage.Default.GetAsync(KeyName);
            if (!string.IsNullOrEmpty(stored)) return Convert.FromBase64String(stored);
            if (!create) return null;
            var key = RandomNumberGenerator.GetBytes(64); // 32 for AES, 32 for HMAC
            await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(key));
            return key;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Injury risk key unavailable: {ex.Message}");
            return null;
        }
    }

    // iv(16) | ciphertext | hmac(32)
    private static byte[] Encrypt(byte[] plain, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key[..32];
        aes.GenerateIV();
        var cipher = aes.EncryptCbc(plain, aes.IV);
        var body = aes.IV.Concat(cipher).ToArray();
        var mac = HMACSHA256.HashData(key[32..], body);
        return body.Concat(mac).ToArray();
    }

    private static byte[]? Decrypt(byte[] data, byte[] key)
    {
        if (data.Length < 16 + 16 + 32) return null;
        var body = data[..^32];
        if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key[32..], body), data[^32..])) return null;
        using var aes = Aes.Create();
        aes.Key = key[..32];
        return aes.DecryptCbc(body[16..], body[..16]);
    }
}
