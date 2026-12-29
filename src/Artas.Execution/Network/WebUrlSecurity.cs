using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Artas.Core.Privacy;

namespace Artas.Execution.Network;

internal static partial class WebUrlSecurity
{
    private static readonly TimeSpan DnsBudget = TimeSpan.FromMilliseconds(1200);

    public static bool TryNormalize(string value, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        var candidate = string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (candidate.Length == 0 || candidate.Length > 2048 || candidate.Any(character => char.IsControl(character) || character == '\x7f'))
        {
            error = "URL is empty, too long, or contains control characters.";
            return false;
        }

        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            if (candidate.Any(char.IsWhiteSpace))
            {
                error = "Input does not look like a safe web address.";
                return false;
            }

            candidate = "https://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri)
            || uri.Scheme is not ("http" or "https")
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.Host.Length > 253)
        {
            error = "Only absolute HTTP/HTTPS URLs without embedded credentials are allowed.";
            uri = null;
            return false;
        }

        if (PrivacyGateway.Scan(uri.AbsoluteUri).Count != 0)
        {
            error = "The URL appears to contain secret material; Artas does not transmit secrets through browser or web network actions.";
            uri = null;
            return false;
        }

        return true;
    }

    public static async Task<WebNetworkClass> ClassifyAsync(Uri uri, CancellationToken cancellationToken)
    {
        var host = uri.Host.TrimEnd('.').Trim('[', ']');
        if (IPAddress.TryParse(host, out var literal))
        {
            return IsPrivateOrNonPublic(literal) ? WebNetworkClass.LocalOrPrivate : WebNetworkClass.Public;
        }

        if (IsLocalHostShape(host))
        {
            return WebNetworkClass.LocalOrPrivate;
        }

        if (NumericLikeHostRegex().IsMatch(host) && host.Any(char.IsDigit))
        {
            return WebNetworkClass.LocalOrPrivate;
        }

        IPAddress[] addresses;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(DnsBudget);
            addresses = await Dns.GetHostAddressesAsync(host, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return WebNetworkClass.Unresolved;
        }

        if (addresses.Length == 0)
        {
            return WebNetworkClass.Unresolved;
        }

        return addresses.Any(IsPrivateOrNonPublic) ? WebNetworkClass.LocalOrPrivate : WebNetworkClass.Public;
    }

    internal static bool IsObviouslyLocalOrPrivateHost(string host)
    {
        var normalized = host.TrimEnd('.').Trim('[', ']');
        if (IPAddress.TryParse(normalized, out var literal))
        {
            return IsPrivateOrNonPublic(literal);
        }

        return IsLocalHostShape(normalized) || NumericLikeHostRegex().IsMatch(normalized) && normalized.Any(char.IsDigit);
    }

    private static bool IsLocalHostShape(string host)
    {
        var normalized = host.ToLowerInvariant();
        return normalized.Length == 0
            || normalized == "localhost"
            || normalized.EndsWith(".localhost", StringComparison.Ordinal)
            || normalized.EndsWith(".local", StringComparison.Ordinal)
            || !normalized.Contains('.', StringComparison.Ordinal);
    }

    internal static bool IsPrivateOrNonPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6Multicast)
        {
            return true;
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 192 && bytes[1] == 0)
                || (bytes[0] == 198 && bytes[1] is 18 or 19)
                || (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100)
                || (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113)
                || bytes[0] >= 224;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return (bytes[0] & 0xfe) == 0xfc
                || bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80
                || (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8);
        }

        return true;
    }

    [GeneratedRegex("^[0-9a-fA-FxX.]+$")]
    private static partial Regex NumericLikeHostRegex();
}

internal enum WebNetworkClass
{
    Public,
    LocalOrPrivate,
    Unresolved,
}
