using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FastTunnel.Core.Security;

namespace FastTunnel.Core.P2P;

/// <summary>
/// 设备入网码：管理员签发、客户端一次性兑换成长期凭据。
/// 码本身自包含（HMAC + 截止时间），服务端只需保存码指纹即可判定重复使用。
/// <c>fte2.</c> 格式进一步把节点地址与证书指纹一起签进码里——设备端只需要
/// 粘贴这一串码，不需要再填任何地址或指纹；签名在服务端兑换时校验。
/// </summary>
public static class PeerEnrollment
{
    private const string Prefix = "fte1.";
    private const string Prefix2 = "fte2.";

    /// <summary>入网码默认有效分钟数。</summary>
    public const int DefaultMinutes = 15;

    /// <summary>入网码最长有效期。</summary>
    public const int MaxMinutes = 60;

    /// <summary>入网码最大长度（fte2 自包含节点地址与指纹，比 fte1 长）。</summary>
    public const int MaxCodeLength = 512;

    /// <summary>为新建的待用记录签发入网码，签名密钥复用 <c>FastTunnel:P2PInviteKey</c>。
    /// 传入 <paramref name="endpoint"/>（形如 <c>node.example.net:443</c>）时签发自包含的
    /// fte2 码，节点地址与 <paramref name="fingerprint"/> 一起被签名保护。</summary>
    public static string Create(string key, Guid ticket, int minutes, string? endpoint = null, string? fingerprint = null)
    {
        if (ticket == Guid.Empty)
            throw new ArgumentException("入网码需要一个非空票据编号", nameof(ticket));
        if (minutes is < 1 or > MaxMinutes)
            throw new ArgumentOutOfRangeException(nameof(minutes), $"入网码有效期应为 1–{MaxMinutes} 分钟");
        Span<byte> secret = stackalloc byte[32];
        if (!DeriveKey(key, secret))
            throw new ArgumentException("FastTunnel:P2PInviteKey 应为 64 位十六进制随机密钥", nameof(key));

        try
        {
            string text;
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                text = string.Create(CultureInfo.InvariantCulture,
                    $"{Prefix}{ticket:N}.{DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeSeconds()}");
            }
            else
            {
                if (endpoint.Length > 255)
                    throw new ArgumentException("节点地址过长", nameof(endpoint));
                var fp = string.IsNullOrWhiteSpace(fingerprint)
                    ? "0"
                    : fingerprint.Replace(":", "").Replace("-", "").ToLowerInvariant();
                if (fp != "0" && (fp.Length != 64 || !fp.All(char.IsAsciiHexDigit)))
                    throw new ArgumentException("证书指纹应为 64 位十六进制", nameof(fingerprint));

                text = string.Create(CultureInfo.InvariantCulture,
                    $"{Prefix2}{Encode(endpoint)}.{ticket:N}.{DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeSeconds()}.{fp}");
            }

            return text + "." + Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes(text)));
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    /// <summary>兑换校验的结果：票据编号、截止时间，以及 fte2 码里自带节点地址与证书指纹。</summary>
    public readonly record struct EnrollCode(Guid Ticket, DateTimeOffset Expires, string? Endpoint, string? Fingerprint);

    /// <summary>校验入网码签名与截止时间，取出票据编号（fte2 码还带出节点地址与指纹）。</summary>
    public static EnrollCode? Read(string? code, string? key, DateTimeOffset now)
    {
        if (code is not { Length: > 0 and <= MaxCodeLength })
            return null;

        Guid ticket;
        DateTimeOffset deadline;
        string? endpoint = null;
        string? fingerprint = null;
        if (code.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var fields = code.Split('.', 4);
            if (fields.Length != 4 || !Guid.TryParseExact(fields[1], "N", out ticket) || ticket == Guid.Empty
                || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
                || expires is <= 0 or > 253402300799L || fields[3].Length != 64 || !fields[3].All(char.IsAsciiHexDigit))
                return null;

            deadline = DateTimeOffset.FromUnixTimeSeconds(expires);
        }
        else if (code.StartsWith(Prefix2, StringComparison.Ordinal))
        {
            var fields = code.Split('.');
            if (fields.Length != 6 || !Guid.TryParseExact(fields[2], "N", out ticket) || ticket == Guid.Empty
                || !long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
                || expires is <= 0 or > 253402300799L
                || !TryDecode(fields[1], out endpoint)
                || (fields[4] != "0"
                    && (fields[4].Length != 64 || !fields[4].All(char.IsAsciiHexDigit)))
                || fields[5].Length != 64 || !fields[5].All(char.IsAsciiHexDigit))
                return null;

            fingerprint = fields[4] == "0" ? null : fields[4];
            deadline = DateTimeOffset.FromUnixTimeSeconds(expires);
        }
        else
        {
            return null;
        }

        if (deadline <= now || deadline > now.AddMinutes(MaxMinutes))
            return null;

        Span<byte> secret = stackalloc byte[32];
        if (!DeriveKey(key, secret))
            return null;
        try
        {
            Span<byte> received = stackalloc byte[32];
            if (!PeerInvites.ReadKey(code[(code.LastIndexOf('.') + 1)..], received))
                return null;
            var expected = HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes(code[..code.LastIndexOf('.')]));
            return CryptographicOperations.FixedTimeEquals(received, expected) ? new EnrollCode(ticket, deadline, endpoint, fingerprint) : null;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    /// <summary>
    /// 客户端解析自包含入网码里的节点地址与证书指纹。客户端没有签名密钥，只做结构解析；
    /// 签名由服务端在兑换时校验，伪造的码最多让设备连错地址后被服务端拒绝。
    /// </summary>
    public static (string Endpoint, string? Fingerprint)? ParseEnvelope(string? code)
    {
        if (code is not { Length: > 0 and <= MaxCodeLength } || !code.StartsWith(Prefix2, StringComparison.Ordinal))
            return null;

        var fields = code.Split('.');
        if (fields.Length != 6 || !TryDecode(fields[1], out var endpoint))
            return null;

        string? fingerprint = null;
        if (fields[4] != "0")
        {
            if (fields[4].Length != 64 || !fields[4].All(char.IsAsciiHexDigit))
                return null;
            fingerprint = fields[4];
        }

        return (endpoint, fingerprint);
    }

    /// <summary>入网码指纹，服务端只存这个，泄露状态文件也无法兑换。</summary>
    internal static string Fingerprint(string code) => BanRegistry.Fingerprint(code);

    private static string Encode(string text)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecode(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
    {
        value = null;
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            value = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            return value.Length > 0 && value.Length <= 255;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool DeriveKey(string? key, Span<byte> secret)
    {
        Span<byte> root = stackalloc byte[32];
        if (!PeerInvites.ReadKey(key, root))
            return false;
        try
        {
            var rootBytes = root.ToArray();
            try
            {
                var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, rootBytes, secret.Length,
                    "FastTunnel/enroll/1"u8.ToArray());
                derived.CopyTo(secret);
                CryptographicOperations.ZeroMemory(derived);
            }
            finally { CryptographicOperations.ZeroMemory(rootBytes); }
            return true;
        }
        finally { CryptographicOperations.ZeroMemory(root); }
    }
}
