using System.Security.Cryptography;
using System.Text;

namespace GXBRIEL.VPN.Domain.Security;

public static class FingerprintCalculator
{
    public static string ComputeFingerprint(
        string protocol,
        string address,
        int port,
        string? userIdOrPassword,
        string? transport = null,
        string? security = null,
        string? sni = null,
        string? flow = null,
        string? publicKey = null,
        string? shortId = null,
        string? pathOrService = null,
        string? host = null,
        string? alpn = null,
        string? tlsFingerprint = null,
        int? alterId = null,
        string? ssMethod = null,
        string? plugin = null,
        string? obfsType = null,
        string? obfsPassword = null,
        string? headerType = null,
        string? congestionControl = null,
        string? udpRelayMode = null,
        bool? insecure = null,
        string? ports = null,
        string? spiderX = null,
        int? hopInterval = null,
        int? upMbps = null,
        int? downMbps = null)
    {
        // Normalize protocol aliases
        var normProto = (protocol ?? string.Empty).Trim().ToLowerInvariant();
        if (normProto is "hy2" or "hysteria2") normProto = "hysteria2";

        var normAddr = (address ?? string.Empty).Trim().ToLowerInvariant();
        var normAuth = (userIdOrPassword ?? string.Empty).Trim();
        
        var normTrans = (transport ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normTrans))
        {
            normTrans = normProto is "hysteria2" or "tuic" ? "udp" : "tcp";
        }

        var normPbk = (publicKey ?? string.Empty).Trim();
        var normSec = (security ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normSec))
        {
            normSec = normProto is "hysteria2" or "tuic" ? "tls" : (normPbk.Length > 0 ? "reality" : "none");
        }

        var normSni = (sni ?? string.Empty).Trim().ToLowerInvariant();
        var normFlow = (flow ?? string.Empty).Trim().ToLowerInvariant();
        var normSid = (shortId ?? string.Empty).Trim().ToLowerInvariant();
        var normPath = NormalizePath(pathOrService);
        var normHost = (host ?? string.Empty).Trim().ToLowerInvariant();
        var normAlpn = NormalizeAlpn(alpn);
        var normTlsFp = (tlsFingerprint ?? string.Empty).Trim().ToLowerInvariant();
        var normAlterId = alterId.HasValue && alterId.Value != 0 ? alterId.Value.ToString() : string.Empty;
        var normSsMethod = (ssMethod ?? string.Empty).Trim().ToLowerInvariant();
        var normPlugin = (plugin ?? string.Empty).Trim().ToLowerInvariant();
        var normObfsType = (obfsType ?? string.Empty).Trim().ToLowerInvariant();
        var normObfsPwd = (obfsPassword ?? string.Empty).Trim();
        var normHeaderType = (headerType ?? string.Empty).Trim().ToLowerInvariant();
        var normCongestion = (congestionControl ?? string.Empty).Trim().ToLowerInvariant();
        var normUdpRelay = (udpRelayMode ?? string.Empty).Trim().ToLowerInvariant();
        var normInsecure = insecure.HasValue && insecure.Value ? "insecure" : string.Empty;
        var normPorts = (ports ?? string.Empty).Trim().ToLowerInvariant();

        var normSpiderX = (spiderX ?? string.Empty).Trim().ToLowerInvariant();
        var normHopInterval = hopInterval.HasValue ? hopInterval.Value.ToString() : string.Empty;
        var normUpMbps = upMbps.HasValue ? upMbps.Value.ToString() : string.Empty;
        var normDownMbps = downMbps.HasValue ? downMbps.Value.ToString() : string.Empty;

        var tokens = new List<string>
        {
            normProto,
            normAddr,
            port.ToString(),
            normAuth,
            normTrans,
            normSec,
            normSni,
            normFlow,
            normPbk,
            normSid,
            normPath,
            normHost,
            normAlpn,
            normTlsFp,
            normAlterId,
            normSsMethod,
            normPlugin,
            normObfsType,
            normObfsPwd,
            normHeaderType,
            normCongestion,
            normUdpRelay,
            normInsecure,
            normPorts
        };

        if (!string.IsNullOrEmpty(normSpiderX) || !string.IsNullOrEmpty(normHopInterval) || !string.IsNullOrEmpty(normUpMbps) || !string.IsNullOrEmpty(normDownMbps))
        {
            tokens.Add(normSpiderX);
            tokens.Add(normHopInterval);
            tokens.Add(normUpMbps);
            tokens.Add(normDownMbps);
        }

        var raw = string.Join(":", tokens);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexStringLower(bytes);
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var trimmed = path.Trim();
        if (trimmed == "/")
            return "/";

        return trimmed.TrimEnd('/');
    }

    private static string NormalizeAlpn(string? alpn)
    {
        if (string.IsNullOrWhiteSpace(alpn))
            return string.Empty;

        var parts = alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => s.ToLowerInvariant())
                        .OrderBy(s => s, StringComparer.Ordinal);
        return string.Join(",", parts);
    }
}

public static class SecretMasker
{
    public static string MaskSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return string.Empty;

        var str = secret.Trim();
        if (str.Length <= 8)
            return "***";

        return string.Concat(str.AsSpan(0, 4), "...", str.AsSpan(str.Length - 4, 4));
    }

    public static string RedactUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return string.Empty;

        var str = uri.Trim();

        // Handle standard HTTP/HTTPS URLs with paths and queries
        if (Uri.TryCreate(str, UriKind.Absolute, out var parsed) && (parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            var host = parsed.Host;
            var portStr = parsed.IsDefaultPort ? "" : $":{parsed.Port}";
            var path = parsed.AbsolutePath;

            // If path contains segments, mask intermediate/trailing sensitive tokens
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            string maskedPath;
            if (segments.Length == 0)
            {
                maskedPath = "";
            }
            else if (segments.Length == 1)
            {
                maskedPath = "/" + (segments[0].Length > 8 ? string.Concat(segments[0].AsSpan(0, 3), "••••••") : "••••••");
            }
            else
            {
                var safeFirst = segments[0];
                maskedPath = "/" + safeFirst + "/••••••";
            }

            var query = parsed.Query;
            if (!string.IsNullOrEmpty(query))
            {
                query = System.Text.RegularExpressions.Regex.Replace(
                    query,
                    @"(token|password|key|uuid|secret|pbk|auth|userinfo|sub|id)=([^&#\s]+)",
                    "$1=••••••",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }

            return $"{parsed.Scheme}://{host}{portStr}{maskedPath}{query}";
        }

        // Mask query string tokens/passwords/keys/secrets/uuids
        var result = System.Text.RegularExpressions.Regex.Replace(
            str,
            @"(token|password|key|uuid|secret|pbk|auth|userinfo|sub|id)=([^&#\s]+)",
            "$1=••••••",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Mask credentials in userinfo (e.g. vless://uuid@host:port or trojan://pwd@host:port)
        result = System.Text.RegularExpressions.Regex.Replace(
            result,
            @"^(?<scheme>[a-zA-Z0-9\+\-\.]+://)(?<user>[^@]+)@",
            match =>
            {
                var scheme = match.Groups["scheme"].Value;
                var user = match.Groups["user"].Value;
                return $"{scheme}{MaskSecret(user)}@";
            });

        return result;
    }
}

public static class SecretProtector
{
    public const string EncryptedPrefix = "ENC:";
    private static readonly byte[] Entropy = "GXBRIEL_VPN_DPAPI_SECRET_STORAGE_V1"u8.ToArray();

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText))
            return string.Empty;

        var str = plainText.Trim();
        if (str.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
            return str;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var plainBytes = Encoding.UTF8.GetBytes(str);
                var encryptedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
                return EncryptedPrefix + Convert.ToBase64String(encryptedBytes);
            }
        }
        catch
        {
            // Non-Windows or DPAPI environment fallback
        }

        return str;
    }

    public static string Unprotect(string? cipherText)
    {
        if (string.IsNullOrWhiteSpace(cipherText))
            return string.Empty;

        var str = cipherText.Trim();
        if (!str.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
            return str;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var base64 = str[EncryptedPrefix.Length..];
                var encryptedBytes = Convert.FromBase64String(base64);
                var plainBytes = ProtectedData.Unprotect(encryptedBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
        }
        catch
        {
            // Decryption failure fallback
        }

        return str;
    }
}
