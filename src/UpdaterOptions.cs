using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace DSaladin.CloudflareDnsUpdater
{
    /// <summary>
    /// Settings bound from configuration (environment variables, command line, appsettings.json).
    /// </summary>
    internal sealed partial class UpdaterOptions
    {
        public const string ZonesKey = "ZoneIdentifiers";
        public const string RecordNamesKey = "RecordNames";
        public const string IpSourcesKey = "IpSources";

        public static readonly IReadOnlyList<string> DefaultIpSources = [CloudflareTraceIpProvider.ProviderName, IcanhazipIpProvider.ProviderName];

        /// <summary>Cloudflare API token with Zone → DNS → Edit permission.</summary>
        public string? Token { get; set; }

        /// <summary>How often to check the public IP.</summary>
        public TimeSpan Period { get; set; } = TimeSpan.FromMinutes(5);

        // The lists below are deliberately not named like their configuration keys, so the
        // configuration binder leaves them alone. They are filled by ReadLists instead.

        /// <summary>Zones to update, each either a zone ID or a zone name such as "example.com".</summary>
        public List<string> Zones { get; } = [];

        /// <summary>
        /// Optional fully qualified record names (e.g. "home.example.com").
        /// When empty, every A record in the configured zones is updated.
        /// </summary>
        public List<string> Records { get; } = [];

        /// <summary>Ordered list of IP sources. Later sources are fallbacks.</summary>
        public List<string> Sources { get; } = [];

        /// <summary>
        /// Fills the list settings. Each one accepts a comma-separated value, numbered entries, or both:
        /// <c>ZoneIdentifiers=a,b</c>, <c>ZoneIdentifiers__0=a</c> + <c>ZoneIdentifiers__1=b</c>,
        /// or a JSON array in appsettings.json.
        /// </summary>
        public void ReadLists(IConfiguration configuration)
        {
            Zones.AddRange(ReadList(configuration, ZonesKey));
            Records.AddRange(ReadList(configuration, RecordNamesKey));
            Sources.AddRange(ReadList(configuration, IpSourcesKey).Select(s => s.ToLowerInvariant()));

            if (Sources.Count == 0)
                Sources.AddRange(DefaultIpSources);
        }

        private static IEnumerable<string> ReadList(IConfiguration configuration, string key)
        {
            IConfigurationSection section = configuration.GetSection(key);

            IEnumerable<string?> numberedValues = section.GetChildren()
                .OrderBy(child => int.TryParse(child.Key, out int index) ? index : int.MaxValue)
                .ThenBy(child => child.Key, StringComparer.Ordinal)
                .Select(child => child.Value);

            return new[] { section.Value }
                .Concat(numberedValues)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .SelectMany(value => value!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Cloudflare zone IDs are 32 hexadecimal characters; anything else is treated as a zone name.</summary>
        public static bool IsZoneId(string zone) => ZoneIdRegex().IsMatch(zone);

        [GeneratedRegex("^[0-9a-fA-F]{32}$")]
        private static partial Regex ZoneIdRegex();
    }

    internal sealed class UpdaterOptionsValidator(IEnumerable<IPublicIpProvider> ipProviders) : IValidateOptions<UpdaterOptions>
    {
        public ValidateOptionsResult Validate(string? name, UpdaterOptions options)
        {
            List<string> failures = [];

            if (string.IsNullOrWhiteSpace(options.Token))
                failures.Add("The bearer token is empty. Please set the environment variable 'Token'.");

            if (options.Zones.Count == 0)
                failures.Add($"No zones defined. Please set the environment variable '{UpdaterOptions.ZonesKey}' (zone IDs or names).");

            if (options.Period <= TimeSpan.Zero)
                failures.Add($"'Period' must be greater than zero (was {options.Period}).");

            HashSet<string> knownSources = ipProviders.Select(p => p.Name).ToHashSet();

            foreach (string source in options.Sources.Where(s => !knownSources.Contains(s)))
                failures.Add($"Unknown IP source '{source}' in '{UpdaterOptions.IpSourcesKey}'. Valid values: {string.Join(", ", knownSources)}.");

            return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
        }
    }
}
