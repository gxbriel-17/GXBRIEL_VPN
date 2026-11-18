using FluentAssertions;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;
using GXBRIEL.VPN.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class SubscriptionSecurityIntegrationTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseBootstrap _bootstrap;
    private readonly SqliteSubscriptionRepository _repo;

    public SubscriptionSecurityIntegrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gxbriel_sec_test_{Guid.NewGuid():N}.db");
        _bootstrap = new DatabaseBootstrap(_dbPath);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();
        _repo = new SqliteSubscriptionRepository(_bootstrap);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }
        catch { }
    }

    [SkippableFact]
    public async Task Subscription_UrlIsEncryptedAtRest_AndDecryptedOnRetrieval()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI encryption test requires Windows.");

        var sensitiveToken = "super_secret_user_token_987654321";
        var rawUrl = $"https://sub.example.com/api/v1/client/subscribe?token={sensitiveToken}";

        var sub = new Subscription
        {
            Id = "sub-sec-1",
            Name = "Secure Subscription",
            Url = rawUrl,
            Enabled = true
        };

        await _repo.AddSubscriptionAsync(sub);

        // 1. Verify that raw SQLite inspection does NOT contain the plaintext sensitive token
        await using (var rawConn = new SqliteConnection($"Data Source={_dbPath}"))
        {
            await rawConn.OpenAsync();
            await using var cmd = rawConn.CreateCommand();
            cmd.CommandText = "SELECT Url FROM Subscription WHERE Id = 'sub-sec-1';";
            var rawStoredUrl = (string?)await cmd.ExecuteScalarAsync();

            rawStoredUrl.Should().NotBeNull();
            rawStoredUrl!.Should().NotContain(sensitiveToken);
            rawStoredUrl.Should().StartWith(SecretProtector.EncryptedPrefix);
        }

        // 2. Verify that retrieval via repository transparently decrypts the URL
        var retrieved = await _repo.GetSubscriptionByIdAsync("sub-sec-1");
        retrieved.Should().NotBeNull();
        retrieved!.Url.Should().Be(rawUrl);
        retrieved.Url.Should().Contain(sensitiveToken);
    }
}
