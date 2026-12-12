using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DSaladin.CloudflareDnsUpdater
{
    class Program
    {
        public static void Main(string[] args)
        {
            HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

            builder.Logging.ClearProviders();
            builder.Logging.AddSimpleConsole(options =>
            {
                options.IncludeScopes = false;
                options.SingleLine = true;
                options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
                options.UseUtcTimestamp = false;
            });
            // IHttpClientFactory logs every request at Information level; keep the output readable.
            builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);

            builder.Services.AddOptions<UpdaterOptions>()
                .Bind(builder.Configuration)
                .Configure(options => options.ReadLists(builder.Configuration))
                .ValidateOnStart();
            builder.Services.AddSingleton<IValidateOptions<UpdaterOptions>, UpdaterOptionsValidator>();

            builder.Services.AddHttpClient(CloudflareApiClient.HttpClientName, (services, client) =>
            {
                client.BaseAddress = new Uri(CloudflareApiClient.BaseAddress);
                client.Timeout = TimeSpan.FromSeconds(30);
                string token = services.GetRequiredService<IOptions<UpdaterOptions>>().Value.Token!.Trim();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            });
            builder.Services.AddHttpClient(PublicIpResolver.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));

            builder.Services.AddSingleton<IPublicIpProvider, CloudflareTraceIpProvider>();
            builder.Services.AddSingleton<IPublicIpProvider, IcanhazipIpProvider>();
            builder.Services.AddSingleton<PublicIpResolver>();
            builder.Services.AddSingleton<CloudflareApiClient>();
            builder.Services.AddHostedService<DnsUpdateWorker>();

            builder.Build().Run();
        }
    }
}
