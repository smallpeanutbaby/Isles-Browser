using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 基于进程内随机 256-bit HMAC-SHA256 密钥的能力令牌权威实现（密钥永不落盘，释放时清零内存）。
/// 强制绑定宿主实例随机数、归属、受众、传输连接防转交标识、工具清单版本、环境、代次与中继身份。
/// </summary>
public sealed class HmacAgentCapabilityAuthority : IAgentCapabilityAuthority, IDisposable
{
    private readonly byte[] _signingKey;
    private readonly ConcurrentDictionary<string, byte> _revokedTokenIds = new(StringComparer.Ordinal);
    private int _disposed;

    /// <summary>
    /// 初始化面向当前活跃宿主实例的能力令牌权威。
    /// </summary>
    /// <param name="hostInstanceNonce">当前活跃宿主的 128-bit 随机实例标识。</param>
    /// <param name="ownerId">当前活跃宿主归属标识（如 <c>desktop</c>、<c>cli-serve</c>、<c>standalone</c>）。</param>
    public HmacAgentCapabilityAuthority(string hostInstanceNonce, string ownerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostInstanceNonce);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        HostInstanceNonce = hostInstanceNonce.Trim();
        OwnerId = ownerId.Trim();
        _signingKey = RandomNumberGenerator.GetBytes(32);
    }

    /// <inheritdoc />
    public string HostInstanceNonce { get; }

    /// <inheritdoc />
    public string OwnerId { get; }

    /// <inheritdoc />
    public string Issue(AgentCapabilityClaims claims)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(claims);

        if (string.IsNullOrWhiteSpace(claims.TokenId))
        {
            throw new ArgumentException("TokenId must not be empty.", nameof(claims));
        }

        if (string.IsNullOrWhiteSpace(claims.ConnectionNonce))
        {
            throw new ArgumentException("ConnectionNonce must not be empty for transport anti-relay binding.", nameof(claims));
        }

        if (!string.Equals(claims.HostInstanceNonce, HostInstanceNonce, StringComparison.Ordinal))
        {
            throw new ArgumentException("Claims HostInstanceNonce does not match this authority.", nameof(claims));
        }

        if (!string.Equals(claims.OwnerId, OwnerId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Claims OwnerId does not match this authority.", nameof(claims));
        }

        if (claims.ExpiresAtUtc <= claims.IssuedAtUtc)
        {
            throw new ArgumentException("Claims ExpiresAtUtc must be later than IssuedAtUtc.", nameof(claims));
        }

        if (claims.SessionGeneration <= 0)
        {
            throw new ArgumentException("Claims SessionGeneration must be greater than zero.", nameof(claims));
        }

        if (claims.Audience == AgentCapabilityAudience.SidePanel &&
            (!claims.ProfileId.HasValue || claims.ProfileId.Value == Guid.Empty || claims.MaxTier >= AgentToolTier.Tier3AdminOnly))
        {
            throw new ArgumentException("SidePanel capability claims must bind a single ProfileId and cannot grant Tier 3.", nameof(claims));
        }

        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(claims, AgentCoreJsonContext.Default.AgentCapabilityClaims);
        var payloadPart = Base64UrlEncode(payloadBytes);
        var sigBytes = ComputeSignature(payloadPart);
        var sigPart = Base64UrlEncode(sigBytes);
        return $"{payloadPart}.{sigPart}";
    }

    /// <inheritdoc />
    public AgentCapabilityVerificationResult Verify(string? token, AgentCapabilityVerificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return AgentCapabilityVerificationResult.Failure("authority_disposed", "Capability authority is no longer active.");
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return AgentCapabilityVerificationResult.Failure("capability_missing", "Capability token is required.");
        }

        var dot = token.IndexOf('.');
        if (dot <= 0 || dot >= token.Length - 1 || token.IndexOf('.', dot + 1) >= 0)
        {
            return AgentCapabilityVerificationResult.Failure("capability_malformed", "Capability token format is invalid.");
        }

        var payloadPart = token[..dot];
        var sigPart = token[(dot + 1)..];

        if (!TryBase64UrlDecode(sigPart, out var providedSig) || providedSig is null)
        {
            return AgentCapabilityVerificationResult.Failure("capability_malformed", "Capability token signature encoding is invalid.");
        }

        var expectedSig = ComputeSignature(payloadPart);
        if (providedSig.Length != expectedSig.Length ||
            !CryptographicOperations.FixedTimeEquals(providedSig, expectedSig))
        {
            return AgentCapabilityVerificationResult.Failure("capability_invalid_signature", "Capability token signature verification failed.");
        }

        if (!TryBase64UrlDecode(payloadPart, out var payloadBytes) || payloadBytes is null)
        {
            return AgentCapabilityVerificationResult.Failure("capability_malformed", "Capability token payload encoding is invalid.");
        }

        AgentCapabilityClaims? claims;
        try
        {
            claims = JsonSerializer.Deserialize(payloadBytes, AgentCoreJsonContext.Default.AgentCapabilityClaims);
        }
        catch (JsonException)
        {
            return AgentCapabilityVerificationResult.Failure("capability_malformed", "Capability token payload JSON is invalid.");
        }

        if (claims is null || string.IsNullOrWhiteSpace(claims.TokenId))
        {
            return AgentCapabilityVerificationResult.Failure("capability_malformed", "Capability token claims are incomplete.");
        }

        if (_revokedTokenIds.ContainsKey(claims.TokenId))
        {
            return AgentCapabilityVerificationResult.Failure("capability_revoked", "Capability token has been revoked.");
        }

        var now = request.NowUtc ?? DateTimeOffset.UtcNow;
        if (now > claims.ExpiresAtUtc || now < claims.IssuedAtUtc.AddMinutes(-1))
        {
            return AgentCapabilityVerificationResult.Failure("capability_expired", "Capability token has expired.");
        }

        if (!string.Equals(claims.HostInstanceNonce, HostInstanceNonce, StringComparison.Ordinal) ||
            !string.Equals(claims.HostInstanceNonce, request.ExpectedHostInstanceNonce, StringComparison.Ordinal))
        {
            return AgentCapabilityVerificationResult.Failure("capability_host_mismatch", "Capability token does not match the active host instance.");
        }

        if (!string.Equals(claims.OwnerId, OwnerId, StringComparison.Ordinal) ||
            !string.Equals(claims.OwnerId, request.ExpectedOwnerId, StringComparison.Ordinal))
        {
            return AgentCapabilityVerificationResult.Failure("capability_owner_mismatch", "Capability token owner does not match the active host.");
        }

        if (claims.Audience != request.ExpectedAudience)
        {
            return AgentCapabilityVerificationResult.Failure("capability_audience_mismatch", "Capability token audience does not match this channel.");
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedConnectionNonce) ||
            !FixedTimeEqualsUtf8(claims.ConnectionNonce, request.ExpectedConnectionNonce))
        {
            return AgentCapabilityVerificationResult.Failure("capability_connection_mismatch", "Capability token is not bound to this transport connection.");
        }

        if (!string.Equals(claims.ManifestVersion, request.ExpectedManifestVersion, StringComparison.Ordinal))
        {
            return AgentCapabilityVerificationResult.Failure("capability_manifest_mismatch", "Capability token tool manifest version does not match.");
        }

        if (claims.MaxTier < request.RequiredTier)
        {
            return AgentCapabilityVerificationResult.Failure("capability_insufficient_tier", $"Capability token tier '{claims.MaxTier}' cannot execute '{request.RequiredTier}' operation.");
        }

        if (request.RequireInteractiveAuthorization && !claims.InteractiveAuthorized)
        {
            return AgentCapabilityVerificationResult.Failure("capability_interactive_auth_required", "Explicit interactive authorization is required for this Tier 3 operation.");
        }

        if (request.ExpectedProfileId.HasValue &&
            (!claims.ProfileId.HasValue || claims.ProfileId.Value == Guid.Empty || claims.ProfileId.Value != request.ExpectedProfileId.Value))
        {
            return AgentCapabilityVerificationResult.Failure("capability_profile_mismatch", "Capability token must be strictly bound to the target profile.");
        }

        if (request.ExpectedSessionGeneration.HasValue &&
            (claims.SessionGeneration <= 0 || claims.SessionGeneration != request.ExpectedSessionGeneration.Value))
        {
            return AgentCapabilityVerificationResult.Failure("capability_session_generation_mismatch", "Capability token session generation is missing or stale.");
        }

        if (!string.IsNullOrWhiteSpace(request.ExpectedRelayIdentity) &&
            (string.IsNullOrWhiteSpace(claims.RelayIdentity) ||
             !string.Equals(claims.RelayIdentity, request.ExpectedRelayIdentity, StringComparison.Ordinal)))
        {
            return AgentCapabilityVerificationResult.Failure("capability_relay_mismatch", "Capability token must be strictly bound to the target relay identity.");
        }

        return AgentCapabilityVerificationResult.Success(claims);
    }

    /// <inheritdoc />
    public void Revoke(string tokenId)
    {
        if (!string.IsNullOrWhiteSpace(tokenId))
        {
            _revokedTokenIds[tokenId.Trim()] = 0;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            CryptographicOperations.ZeroMemory(_signingKey);
            _revokedTokenIds.Clear();
        }
    }

    /// <summary>
    /// 使用进程内随机密钥计算负载段的 HMAC-SHA256 签名。
    /// </summary>
    /// <param name="payloadPart">Base64Url 编码的负载字符串。</param>
    /// <returns>32 字节摘要。</returns>
    private byte[] ComputeSignature(string payloadPart)
    {
        var input = Encoding.ASCII.GetBytes(payloadPart);
        return HMACSHA256.HashData(_signingKey, input);
    }

    /// <summary>
    /// 使用恒定时间比较两段 UTF-8 文本是否完全相等。
    /// </summary>
    /// <param name="a">左侧文本。</param>
    /// <param name="b">右侧文本。</param>
    /// <returns>完全相等返回 <see langword="true"/>。</returns>
    private static bool FixedTimeEqualsUtf8(string a, string b)
    {
        var left = Encoding.UTF8.GetBytes(a);
        var right = Encoding.UTF8.GetBytes(b);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    /// <summary>
    /// 将字节数组编码为无填充 Base64Url 字符串。
    /// </summary>
    /// <param name="bytes">输入字节数组。</param>
    /// <returns>Base64Url 字符串。</returns>
    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// 尝试解码无填充 Base64Url 字符串。
    /// </summary>
    /// <param name="text">输入编码文本。</param>
    /// <param name="bytes">解码成功时输出的字节数组。</param>
    /// <returns>解码成功返回 <see langword="true"/>。</returns>
    private static bool TryBase64UrlDecode(string text, out byte[]? bytes)
    {
        bytes = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var padded = text.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2:
                padded += "==";
                break;
            case 3:
                padded += "=";
                break;
            case 1:
                return false;
        }

        try
        {
            bytes = Convert.FromBase64String(padded);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
