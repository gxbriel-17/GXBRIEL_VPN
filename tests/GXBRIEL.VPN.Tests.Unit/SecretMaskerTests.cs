using FluentAssertions;
using GXBRIEL.VPN.Domain.Security;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class SecretMaskerTests
{
    [Fact]
    public void MaskSecret_ShortSecret_ReturnsThreeAsterisks()
    {
        SecretMasker.MaskSecret("short").Should().Be("***");
        SecretMasker.MaskSecret("12345678").Should().Be("***");
    }

    [Fact]
    public void MaskSecret_LongSecret_ReturnsPrefixAndSuffixWithEllipsis()
    {
        var secret = "b7449c23-7740-4286-905e-518f8e4e6f43";
        var masked = SecretMasker.MaskSecret(secret);

        masked.Should().Be("b744...6f43");
        masked.Should().NotContain("7740");
    }

    [Fact]
    public void RedactUri_UrlWithTokensAndSecrets_RedactsSensitiveData()
    {
        var url = "https://sub.example.com/api/v1/client/subscribe?token=super_secret_token_12345&type=xray";
        var redacted = SecretMasker.RedactUri(url);

        redacted.Should().NotContain("super_secret_token_12345");
        redacted.Should().Contain("token=••••••");
    }

    [Fact]
    public void RedactUri_VlessUri_RedactsUuidAndPublicKey()
    {
        var uri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?pbk=my_secret_public_key_abc123#Frankfurt";
        var redacted = SecretMasker.RedactUri(uri);

        redacted.Should().NotContain("my_secret_public_key_abc123");
        redacted.Should().Contain("b744...6f43");
        redacted.Should().Contain("pbk=••••••");
    }

    [Fact]
    public void SecretProtector_ProtectAndUnprotect_PreservesPlaintextAndEncryptsAtRest()
    {
        const string rawUrl = "https://example.com/api/v1/client/subscribe?token=super_secret_access_key_12345";

        var encrypted = SecretProtector.Protect(rawUrl);
        if (OperatingSystem.IsWindows())
        {
            encrypted.Should().StartWith(SecretProtector.EncryptedPrefix);
            encrypted.Should().NotContain("super_secret_access_key_12345");
        }

        var decrypted = SecretProtector.Unprotect(encrypted);
        decrypted.Should().Be(rawUrl);
    }
}
