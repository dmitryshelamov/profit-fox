using System.Text.Json.Serialization;

using ProfitFox.Application.Services.Ideas;
using ProfitFox.Infrastructure;
using ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator;
using ProfitFox.Presentation.HealthChecks;
using ProfitFox.Presentation.Logging;

namespace ProfitFox.Presentation;

/// <summary>
///     The web API of the bench: the signals and strategies, the queue of backtests and the previews for the page
///     of the frontend, and the frontend itself when it is built into <c>wwwroot</c>, over the database of the bench. At start
///     it migrates the database, which starts empty. History is read from the market-data service.
/// </summary>
public class Program
{
    public static async Task Main(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        builder.Services.AddInfrastructure(builder.Configuration);

        // The accounts of the exchange (change add-exchange-accounts): without the master key the API does not start.
        builder.Services.RequireMasterKey();

        // The broker T-Invest (change add-tinvest-accounts): with an address other than the official one, or with a root file
        // that is there and does not read, the API does not start.
        builder.Services.RequireTInvestEndpoint(builder.Environment.IsDevelopment(), unreadableRootStopsStart: true);

        // The thresholds of «⚡ всплеск» the list of signals shows (change add-ideas-and-market): those the Worker takes.
        builder.Services.AddSingleton(builder.Configuration.GetSection("Ideas").Get<IdeasSettings>() ?? new IdeasSettings());
        builder.Services.AddSingleton<MarketDataJournal>();

        builder.Services.AddRouting(options => options.LowercaseUrls = true);
        builder.Services
            .AddControllers()
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            });

        // The map of the book of a page of the chart is compressed (change add-pair-order-book, design.md, decision 8): up to
        // 500 columns of a few hundred rows.
        builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        builder.Services.AddOpenApi();

        // /health answers 200 while the database answers.
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

        WebApplication app = builder.Build();

        // A new database stays empty, and signals and strategies are added through the API. A failure stops the start.
        app.Services.MigrateBench();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        // The built frontend, when the service has a wwwroot folder, with its pages falling back to index.html.
        bool hasFrontend = app.Environment.WebRootPath is { Length: > 0 } webRoot && Directory.Exists(webRoot);
        if (hasFrontend)
        {
            // Routing is put before the files by hand: the implicit one would pick the fallback endpoint first, and the files would never be served.
            app.UseDefaultFiles();
            app.UseStaticFiles();
            app.UseRouting();
        }

        app.UseWhen(
            context => context.Request.Path.Value?.EndsWith("/chart/book-map", StringComparison.Ordinal) == true,
            branch => branch.UseResponseCompression());
        app.MapControllers();
        app.MapHealthChecks("/health");
        if (hasFrontend)
        {
            // The fallback leaves /api and /health alone, so an unknown route there stays a 404.
            app.MapFallbackToFile("{*path:regex(^(?!api(/|$)|health$).*$)}", "index.html");
        }

        await app.RunAsync();
    }
}
