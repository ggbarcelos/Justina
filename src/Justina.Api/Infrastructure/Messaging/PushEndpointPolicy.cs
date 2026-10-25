using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Justina.Api.Infrastructure.Messaging;

public interface IPushEndpointDnsResolver
{
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}

public sealed class SystemPushEndpointDnsResolver : IPushEndpointDnsResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// A URL plus one public DNS answer approved for this single request. The HTTP transport
/// connects only to the pinned address while HttpClient still uses the URL host for SNI/TLS.
/// </summary>
public sealed class ValidatedPushEndpoint
{
    internal ValidatedPushEndpoint(Uri uri, IPAddress pinnedAddress, int allowlistVersion)
    {
        Uri = uri;
        Host = uri.IdnHost;
        PinnedAddress = pinnedAddress;
        AllowlistVersion = allowlistVersion;
    }

    public Uri Uri { get; }

    public string Host { get; }

    public IPAddress PinnedAddress { get; }

    public int AllowlistVersion { get; }
}

public sealed class PushEndpointPolicyException(string code)
    : Exception("The push endpoint or message failed transport policy validation.")
{
    internal const string DnsUnavailableCode = "push.dns.unavailable";

    public string Code { get; } = code;
}

/// <summary>
/// SSRF guard for browser-supplied push endpoints. The exact hostname set is versioned so
/// adding a provider is a reviewable policy change rather than a generic suffix wildcard.
/// </summary>
public sealed class PushEndpointPolicy(IPushEndpointDnsResolver dnsResolver)
{
    public const int CurrentAllowlistVersion = 1;
    public const int MaximumEndpointLength = 4096;
    public const int MaximumP256dhLength = 128;
    public const int MaximumAuthLength = 64;
    public const int MaximumPayloadBytes = 4096;

    private static readonly string[] allowedHosts =
    [
        "fcm.googleapis.com",
        "push.services.mozilla.com",
        "updates.push.services.mozilla.com",
        "web.push.apple.com"
    ];

    private static readonly (IPAddress Network, int Prefix)[] blockedIpv4Ranges =
    [
        Cidr("0.0.0.0", 8),
        Cidr("10.0.0.0", 8),
        Cidr("100.64.0.0", 10),
        Cidr("127.0.0.0", 8),
        Cidr("169.254.0.0", 16),
        Cidr("172.16.0.0", 12),
        Cidr("192.0.0.0", 24),
        Cidr("192.0.2.0", 24),
        Cidr("192.88.99.0", 24),
        Cidr("192.168.0.0", 16),
        Cidr("198.18.0.0", 15),
        Cidr("198.51.100.0", 24),
        Cidr("203.0.113.0", 24),
        Cidr("224.0.0.0", 4),
        Cidr("240.0.0.0", 4),
        Cidr("168.63.129.16", 32)
    ];

    private static readonly (IPAddress Network, int Prefix)[] blockedIpv6Ranges =
    [
        Cidr("2001::", 23),
        Cidr("2001:db8::", 32),
        Cidr("2002::", 16),
        Cidr("3fff::", 20)
    ];

    public static IReadOnlyList<string> AllowedHosts => Array.AsReadOnly(allowedHosts);

    private readonly IPushEndpointDnsResolver dnsResolver = dnsResolver
        ?? throw new ArgumentNullException(nameof(dnsResolver));

    public async Task<ValidatedPushEndpoint> ValidateAsync(
        string endpoint,
        string p256dh,
        string auth,
        int payloadBytes,
        CancellationToken cancellationToken = default)
    {
        var endpointUri = ValidateEndpoint(endpoint);
        ValidateKeyMaterial(p256dh, auth);
        if (payloadBytes is < 0 or > MaximumPayloadBytes)
        {
            throw new PushEndpointPolicyException("push.payload.invalid");
        }

        IReadOnlyList<IPAddress> resolvedAddresses;
        try
        {
            resolvedAddresses = await dnsResolver.ResolveAsync(endpointUri.IdnHost, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            throw new PushEndpointPolicyException(PushEndpointPolicyException.DnsUnavailableCode);
        }

        if (resolvedAddresses.Count == 0 || resolvedAddresses.Any(address => !IsPublicAddress(address)))
        {
            throw new PushEndpointPolicyException("push.endpoint.address_rejected");
        }

        var pinnedAddress = resolvedAddresses
            .Distinct()
            .OrderBy(address => address.AddressFamily)
            .ThenBy(address => Convert.ToHexString(address.GetAddressBytes()), StringComparer.Ordinal)
            .First();
        return new ValidatedPushEndpoint(endpointUri, pinnedAddress, CurrentAllowlistVersion);
    }

    private static Uri ValidateEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)
            || endpoint.Length > MaximumEndpointLength
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Port != 443
            || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0
            || uri.HostNameType != UriHostNameType.Dns
            || uri.IdnHost.EndsWith('.', StringComparison.Ordinal)
            || !allowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new PushEndpointPolicyException("push.endpoint.invalid");
        }

        return uri;
    }

    private static void ValidateKeyMaterial(string p256dh, string auth)
    {
        if (!TryDecodeBase64Url(p256dh, MaximumP256dhLength, out var publicKey)
            || publicKey.Length != 65
            || publicKey[0] != 0x04
            || !IsValidP256PublicKey(publicKey)
            || !TryDecodeBase64Url(auth, MaximumAuthLength, out var authenticationSecret)
            || authenticationSecret.Length != 16)
        {
            throw new PushEndpointPolicyException("push.keys.invalid");
        }
    }

    internal static bool TryDecodeBase64Url(string? value, int maximumLength, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(value)
            || value.Length > maximumLength
            || value.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
        {
            return false;
        }

        var standardBase64 = value.Replace('-', '+').Replace('_', '/');
        standardBase64 += (standardBase64.Length % 4) switch
        {
            0 => string.Empty,
            2 => "==",
            3 => "=",
            _ => "!"
        };
        try
        {
            bytes = Convert.FromBase64String(standardBase64);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsValidP256PublicKey(byte[] publicKey)
    {
        try
        {
            using var key = ECDiffieHellman.Create();
            key.ImportParameters(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = publicKey[1..33],
                    Y = publicKey[33..65]
                }
            });
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !blockedIpv4Ranges.Any(range => IsInCidr(address, range.Network, range.Prefix));
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6
            || !IsInCidr(address, IPAddress.Parse("2000::"), 3))
        {
            return false;
        }

        return !blockedIpv6Ranges.Any(range => IsInCidr(address, range.Network, range.Prefix));
    }

    private static bool IsInCidr(IPAddress address, IPAddress network, int prefixLength)
    {
        var addressBytes = address.GetAddressBytes();
        var networkBytes = network.GetAddressBytes();
        if (addressBytes.Length != networkBytes.Length)
        {
            return false;
        }

        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;
        if (!addressBytes.AsSpan(0, fullBytes).SequenceEqual(networkBytes.AsSpan(0, fullBytes)))
        {
            return false;
        }

        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xff << (8 - remainingBits));
        return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }

    private static (IPAddress Network, int Prefix) Cidr(string network, int prefix) =>
        (IPAddress.Parse(network), prefix);
}
