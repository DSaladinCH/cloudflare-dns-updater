using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSaladin.CloudflareDnsUpdater
{
    internal sealed class CloudflareApiClient(IHttpClientFactory httpClientFactory)
    {
        public const string HttpClientName = "cloudflare";
        public const string BaseAddress = "https://api.cloudflare.com/client/v4/";
        private const int PageSize = 100;

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        /// <summary>Looks up the ID of a zone by its name (e.g. "example.com").</summary>
        public async Task<string> GetZoneIdAsync(string zoneName, CancellationToken cancellationToken)
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            using HttpResponseMessage response = await client.GetAsync($"zones?name={Uri.EscapeDataString(zoneName)}", cancellationToken);
            CloudflareResponse<List<CloudflareZone>> body = await ReadResponseAsync<List<CloudflareZone>>(response, $"look up zone {zoneName}", cancellationToken);

            CloudflareZone? zone = body.Result?.FirstOrDefault(z => string.Equals(z.Name, zoneName, StringComparison.OrdinalIgnoreCase));

            return zone?.Id ?? throw new CloudflareApiException(
                $"No zone named '{zoneName}' is visible to this token. Check the name and that the token can read this zone.");
        }

        /// <summary>Returns all A records of a zone, following pagination.</summary>
        public async Task<List<DnsRecord>> GetARecordsAsync(string zoneId, CancellationToken cancellationToken)
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            List<DnsRecord> records = [];

            for (int page = 1; ; page++)
            {
                string url = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records?type=A&per_page={PageSize}&page={page}";
                using HttpResponseMessage response = await client.GetAsync(url, cancellationToken);
                CloudflareResponse<List<DnsRecord>> body = await ReadResponseAsync<List<DnsRecord>>(response, $"list DNS records of zone {zoneId}", cancellationToken);

                records.AddRange(body.Result ?? []);

                if (body.ResultInfo is null || page >= body.ResultInfo.TotalPages)
                    return records;
            }
        }

        /// <summary>
        /// Changes only the content (IP) of a record. PATCH keeps every other field (TTL, proxied,
        /// comment, tags) as it is, whereas PUT would overwrite the whole record.
        /// </summary>
        public async Task UpdateRecordContentAsync(string zoneId, string recordId, string content, CancellationToken cancellationToken)
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            string url = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}";

            using HttpRequestMessage request = new(HttpMethod.Patch, url)
            {
                Content = JsonContent.Create(new { content })
            };
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            await ReadResponseAsync<JsonElement>(response, $"update DNS record {recordId}", cancellationToken);
        }

        private static async Task<CloudflareResponse<T>> ReadResponseAsync<T>(HttpResponseMessage response, string action, CancellationToken cancellationToken)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            CloudflareResponse<T>? body = null;

            try
            {
                body = JsonSerializer.Deserialize<CloudflareResponse<T>>(text, JsonOptions);
            }
            catch (JsonException)
            {
                // Not JSON (e.g. a proxy error page); reported below.
            }

            if (response.IsSuccessStatusCode && body is { Success: true })
                return body;

            string details = body?.Errors is { Count: > 0 } errors
                ? string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}"))
                : text.Length > 300 ? text[..300] + "…" : text;

            throw new CloudflareApiException($"Cloudflare API call to {action} failed with {(int)response.StatusCode} {response.ReasonPhrase}: {details}");
        }
    }

    internal sealed class CloudflareApiException(string message) : Exception(message);

    internal sealed record CloudflareResponse<T>(
        bool Success,
        IReadOnlyList<CloudflareError>? Errors,
        T? Result,
        [property: JsonPropertyName("result_info")] CloudflareResultInfo? ResultInfo);

    internal sealed record CloudflareError(int Code, string Message);

    internal sealed record CloudflareResultInfo(
        int Page,
        [property: JsonPropertyName("total_pages")] int TotalPages);

    internal sealed record CloudflareZone(string Id, string Name);

    internal sealed record DnsRecord(string Id, string Name, string Type, string Content);
}
