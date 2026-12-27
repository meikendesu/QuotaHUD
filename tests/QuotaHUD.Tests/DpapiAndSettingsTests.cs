using QuotaHUD.Models;
using QuotaHUD.Services;

namespace QuotaHUD.Tests;

public class DpapiAndSettingsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "QuotaHUD_Tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void DpapiProtector_RoundTripsSecret_AndDoesNotStorePlaintext()
    {
        const string secret = "sk-test-deepseek-secret-9876543210";

        var encrypted = DpapiProtector.Protect(secret);

        Assert.False(string.IsNullOrWhiteSpace(encrypted));
        Assert.DoesNotContain(secret, encrypted, StringComparison.Ordinal);
        Assert.Equal(secret, DpapiProtector.Unprotect(encrypted));
    }

    [Fact]
    public void DpapiProtector_ReturnsNull_OnEmptyOrInvalidInput()
    {
        Assert.Null(DpapiProtector.Protect(null));
        Assert.Null(DpapiProtector.Protect("   "));
        Assert.Null(DpapiProtector.Unprotect(null));
        Assert.Null(DpapiProtector.Unprotect("not-valid-base64!!!"));
    }

    [Fact]
    public void SettingsStore_SavesAndReloadsWithEncryptedSecrets()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var store = new SettingsStore(path);

        var settings = new AppSettings
        {
            WindowLeft = 1420,
            WindowTop = 48,
            AutoStart = true,
            AntigravityPollSeconds = 45,
            WorkBuddyAccountUid = "uid-12345",
            DeepSeekApiKeyProtected = DpapiProtector.Protect("sk-live-secret-key"),
            WorkBuddyAuthTokenProtected = DpapiProtector.Protect("Bearer wb-secret-token")
        };

        store.Save(settings);

        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain("sk-live-secret-key", rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain("wb-secret-token", rawJson, StringComparison.Ordinal);

        var reloaded = store.Load();
        Assert.Equal(1420, reloaded.WindowLeft);
        Assert.Equal(48, reloaded.WindowTop);
        Assert.True(reloaded.AutoStart);
        Assert.Equal(45, reloaded.AntigravityPollSeconds);
        Assert.Equal("uid-12345", reloaded.WorkBuddyAccountUid);
        Assert.Equal("sk-live-secret-key", DpapiProtector.Unprotect(reloaded.DeepSeekApiKeyProtected));
        Assert.Equal("Bearer wb-secret-token", DpapiProtector.Unprotect(reloaded.WorkBuddyAuthTokenProtected));
    }
}
