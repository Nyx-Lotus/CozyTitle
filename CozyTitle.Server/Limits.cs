using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;

namespace CozyTitle.Server;

/// <summary>Counts how often things happen, in memory only. Counts for anyone who's gone quiet are thrown away by themselves.</summary>
public sealed class Limits(Options options) : IDisposable
{
    private readonly PartitionedRateLimiter<long> titles = PerInstall(1, options.TitleEvery);
    private readonly PartitionedRateLimiter<long> asks = PerInstall(options.AsksPerHour, TimeSpan.FromHours(1));
    private readonly PartitionedRateLimiter<string> newInstalls = PerAddress(options.NewInstallsPerHour, TimeSpan.FromHours(1));
    private readonly PartitionedRateLimiter<string> calls = PerAddress(options.CallsPerMinute, TimeSpan.FromMinutes(1));

    // Each returns true when it's allowed, and counts it.
    public bool Title(long install) => titles.AttemptAcquire(install).IsAcquired;
    public bool Ask(long install) => asks.AttemptAcquire(install).IsAcquired;
    public bool NewInstall(IPAddress? from) => newInstalls.AttemptAcquire(Address(from)).IsAcquired;
    public bool Call(IPAddress? from) => calls.AttemptAcquire(Address(from)).IsAcquired;

    /// <summary>
    /// With the newer kind of address (IPv6) one home gets billions of them, all sharing the first half, so that half is what
    /// counts as one address.
    /// </summary>
    internal static string Address(IPAddress? address)
    {
        if (address == null) return "?";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)) : address.ToString();
    }

    private static PartitionedRateLimiter<long> PerInstall(int count, TimeSpan window) =>
        PartitionedRateLimiter.Create<long, long>(id =>
            window > TimeSpan.Zero ? RateLimitPartition.GetFixedWindowLimiter(id, _ => Window(count, window)) : RateLimitPartition.GetNoLimiter(id));

    private static PartitionedRateLimiter<string> PerAddress(int count, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(a => RateLimitPartition.GetFixedWindowLimiter(a, _ => Window(count, window)));

    private static FixedWindowRateLimiterOptions Window(int count, TimeSpan window) => new() { PermitLimit = count, Window = window };

    public void Dispose() { titles.Dispose(); asks.Dispose(); newInstalls.Dispose(); calls.Dispose(); }
}
