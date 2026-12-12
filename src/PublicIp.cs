using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DSaladin.CloudflareDnsUpdater
{
    internal interface IPublicIpProvider
    {
        /// <summary>The name used in the 'IpSources' setting.</summary>
        string Name { get; }

        /// <summary>Returns the public IPv4 address, or throws if it cannot be determined reliably.</summary>
        Task<IPAddress> GetIPv4Async(CancellationToken cancellationToken);
    }

    /// <summary>Uses Cloudflare's trace endpoint on 1.1.1.1, which reports the caller's address as "ip=...".</summary>
    internal sealed class CloudflareTraceIpProvider(IHttpClientFactory httpClientFactory) : IPublicIpProvider
    {
        public const string ProviderName = "cloudflare";
        private const string Url = "https://1.1.1.1/cdn-cgi/trace";

        public string Name => ProviderName;

        public async Task<IPAddress> GetIPv4Async(CancellationToken cancellationToken)
        {
            HttpClient client = httpClientFactory.CreateClient(PublicIpResolver.HttpClientName);
            string body = await client.GetStringAsync(Url, cancellationToken);

            foreach (string line in body.Split('\n'))
            {
                if (line.StartsWith("ip=", StringComparison.Ordinal))
                    return IpParsing.ParseIPv4(line["ip=".Length..], Name);
            }

            throw new InvalidDataException($"The response from {Url} did not contain an 'ip=' line.");
        }
    }

    /// <summary>Uses icanhazip.com (IPv4-only host name), which returns the caller's address as plain text.</summary>
    internal sealed class IcanhazipIpProvider(IHttpClientFactory httpClientFactory) : IPublicIpProvider
    {
        public const string ProviderName = "icanhazip";
        private const string Url = "https://ipv4.icanhazip.com";

        public string Name => ProviderName;

        public async Task<IPAddress> GetIPv4Async(CancellationToken cancellationToken)
        {
            HttpClient client = httpClientFactory.CreateClient(PublicIpResolver.HttpClientName);
            string body = await client.GetStringAsync(Url, cancellationToken);
            return IpParsing.ParseIPv4(body, Name);
        }
    }

    internal static class IpParsing
    {
        /// <summary>
        /// Strictly parses a dotted-quad IPv4 address. Anything else (HTML error pages, IPv6, shorthand
        /// forms like "1" that IPAddress.TryParse would accept as 0.0.0.1) is rejected.
        /// </summary>
        public static IPAddress ParseIPv4(string text, string source)
        {
            string trimmed = text.Trim();

            if (IPAddress.TryParse(trimmed, out IPAddress? ip)
                && ip.AddressFamily == AddressFamily.InterNetwork
                && ip.ToString() == trimmed)
            {
                return ip;
            }

            string preview = trimmed.Length > 100 ? trimmed[..100] + "…" : trimmed;
            throw new InvalidDataException($"IP source '{source}' returned something that is not an IPv4 address: '{preview}'.");
        }
    }

    /// <summary>Asks the configured IP sources in order and returns the first valid answer.</summary>
    internal sealed class PublicIpResolver(
        IEnumerable<IPublicIpProvider> providers,
        IOptions<UpdaterOptions> options,
        ILogger<PublicIpResolver> logger)
    {
        public const string HttpClientName = "public-ip";

        private readonly Dictionary<string, IPublicIpProvider> providersByName = providers.ToDictionary(p => p.Name);

        public async Task<IPAddress?> ResolveAsync(CancellationToken cancellationToken)
        {
            foreach (string sourceName in options.Value.Sources)
            {
                try
                {
                    IPAddress ip = await providersByName[sourceName].GetIPv4Async(cancellationToken);
                    logger.LogDebug("IP source {source} returned {ip}", sourceName, ip);
                    return ip;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("IP source {source} failed: {message}", sourceName, ex.Message);
                }
            }

            return null;
        }
    }
}
