using System.Net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DSaladin.CloudflareDnsUpdater
{
    internal sealed class DnsUpdateWorker(
        CloudflareApiClient cloudflare,
        PublicIpResolver ipResolver,
        IOptions<UpdaterOptions> options,
        ILogger<DnsUpdateWorker> logger) : BackgroundService
    {
        private IPAddress? lastIp;

        // Zone name -> zone ID. Filled lazily so a failed lookup is retried on the next run.
        private readonly Dictionary<string, string> zoneIdsByName = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            UpdaterOptions settings = options.Value;
            IReadOnlyList<string> zones = settings.Zones;
            HashSet<string> recordNames = new(settings.Records, StringComparer.OrdinalIgnoreCase);

            logger.LogInformation("Starting Cloudflare DNS Update service. Checking every {period} for zone(s) {zones} using IP sources: {sources}.",
                settings.Period, string.Join(", ", zones), string.Join(", ", settings.Sources));

            if (recordNames.Count == 0)
                logger.LogWarning("'RecordNames' is not set: every A record in the configured zones will be pointed at this machine's public IP.");

            // PeriodicTimer never overlaps runs: if one run takes longer than the period, the next tick waits for it.
            using PeriodicTimer timer = new(settings.Period);

            try
            {
                do
                {
                    await RunOnceAsync(zones, recordNames, stoppingToken);
                }
                while (await timer.WaitForNextTickAsync(stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }

            logger.LogInformation("Stopping Cloudflare DNS Update service.");
        }

        private async Task RunOnceAsync(IReadOnlyList<string> zones, HashSet<string> recordNames, CancellationToken cancellationToken)
        {
            IPAddress? ip = await ipResolver.ResolveAsync(cancellationToken);

            if (ip is null)
            {
                logger.LogError("Could not determine the public IP from any source. Skipping this run.");
                return;
            }

            if (!ip.Equals(lastIp))
                logger.LogInformation("Current public IP: {ip}", ip);

            string ipText = ip.ToString();
            HashSet<string> matchedNames = new(StringComparer.OrdinalIgnoreCase);
            bool allSucceeded = true;

            foreach (string zone in zones)
            {
                try
                {
                    string zoneId = await GetZoneIdAsync(zone, cancellationToken);
                    List<DnsRecord> records = await cloudflare.GetARecordsAsync(zoneId, cancellationToken);

                    foreach (DnsRecord record in records)
                    {
                        if (recordNames.Count > 0 && !recordNames.Contains(record.Name))
                            continue;

                        matchedNames.Add(record.Name);

                        if (record.Content == ipText)
                        {
                            logger.LogDebug("DNS record {dnsName} is already up to date.", record.Name);
                            continue;
                        }

                        try
                        {
                            await cloudflare.UpdateRecordContentAsync(zoneId, record.Id, ipText, cancellationToken);
                            logger.LogInformation("Updated DNS record {dnsName}: {oldIp} -> {newIp}", record.Name, record.Content, ipText);
                        }
                        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                        {
                            allSucceeded = false;
                            logger.LogError("Failed to update DNS record {dnsName}: {message}", record.Name, ex.Message);
                        }
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    allSucceeded = false;
                    logger.LogError("Failed to process zone {zone}: {message}", zone, ex.Message);
                }
            }

            foreach (string missing in recordNames.Where(n => !matchedNames.Contains(n)))
                logger.LogWarning("No A record named {dnsName} was found in the configured zones.", missing);

            // Only remember the IP once everything succeeded, so the "Current public IP" line
            // is logged again on the next run after a failure.
            lastIp = allSucceeded ? ip : null;
        }

        private async Task<string> GetZoneIdAsync(string zone, CancellationToken cancellationToken)
        {
            if (UpdaterOptions.IsZoneId(zone))
                return zone;

            if (!zoneIdsByName.TryGetValue(zone, out string? zoneId))
            {
                zoneId = await cloudflare.GetZoneIdAsync(zone, cancellationToken);
                zoneIdsByName[zone] = zoneId;
                logger.LogInformation("Resolved zone {zoneName} to ID {zoneId}", zone, zoneId);
            }

            return zoneId;
        }
    }
}
