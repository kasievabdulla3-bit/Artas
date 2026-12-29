using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Artas.Core.SystemStatus;

namespace Artas.Execution.SystemStatus;

public sealed class HttpNetworkStatusProbe : INetworkStatusProbe
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(3) };

    public async Task<NetworkStatusSnapshot> ProbeAsync(CancellationToken cancellationToken)
    {
        var localAddresses = LocalIPv4Addresses();
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            return new NetworkStatusSnapshot(false, false, null, "No active network interface is available.", localAddresses);
        }

        var started = Stopwatch.GetTimestamp();
        string? externalAddress = null;
        string? externalError = null;
        try
        {
            externalAddress = await ReadPublicIPv4Async(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or InvalidDataException)
        {
            externalError = ex.GetType().Name;
        }

        try
        {
            using var response = await Client.GetAsync("https://example.com/", HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var latency = Stopwatch.GetElapsedTime(started).Milliseconds;
            var ipEvidence = externalAddress is null
                ? " Public IPv4 probe failed" + (externalError is null ? "." : ": " + externalError + ".")
                : string.Empty;
            return new NetworkStatusSnapshot(true, response.IsSuccessStatusCode, latency, $"HTTPS probe returned {(int)response.StatusCode} {response.ReasonPhrase}." + ipEvidence, localAddresses, externalAddress);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            var reachableByIpProbe = externalAddress is null ? (bool?)false : true;
            return new NetworkStatusSnapshot(true, reachableByIpProbe, null, "HTTPS connectivity probe failed: " + ex.GetType().Name, localAddresses, externalAddress);
        }
    }

    private static async Task<string?> ReadPublicIPv4Async(CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync("https://api.ipify.org/", HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var text = (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim();
        return text.Length <= 45 && IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetwork
            ? text
            : throw new InvalidDataException("Public IPv4 probe returned an invalid address.");
    }

    private static string[] LocalIPv4Addresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(item => item.OperationalStatus == OperationalStatus.Up && item.NetworkInterfaceType is not NetworkInterfaceType.Loopback)
                .SelectMany(item => item.GetIPProperties().UnicastAddresses)
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
                .Select(address => address.Address.ToString())
                .Distinct(StringComparer.Ordinal)
                .Take(4)
                .ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            return [];
        }
    }
}
