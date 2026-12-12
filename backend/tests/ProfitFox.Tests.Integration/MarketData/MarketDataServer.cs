using System.Net;

using Grpc.Net.Client;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     The fake market-data service in the test process, reached through an in-memory gRPC channel — or, started with
///     sockets, over real TCP ports as the bench reaches the service: the REST by HTTP/1.1 with the timeout of a minute of
///     the bench, gRPC by HTTP/2 (review of group 11: a broken connection is one of sockets).
/// </summary>
public sealed class MarketDataServer : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly HttpClient? _sockets;

    public FakeMarketData Data { get; } = new FakeMarketData();

    public GrpcChannel Channel { get; }

    /// <summary>
    ///     The catalog the fake service lists: three linear USDT perpetuals, a spot pair and a USDC perpetual of BTC, with their
    ///     base coins (change redesign-pair-page, task 9.4).
    /// </summary>
    public const string Catalog =
        """
        [
          { "id": "btc", "listing": { "category": "Linear", "symbol": "BTCUSDT", "baseAsset": "BTC", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "eth", "listing": { "category": "Linear", "symbol": "ETHUSDT", "baseAsset": "ETH", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "sol", "listing": { "category": "Linear", "symbol": "SOLUSDT", "baseAsset": "SOL", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-btc", "listing": { "category": "Spot", "symbol": "BTCUSDT", "baseAsset": "BTC", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "usdc-btc", "listing": { "category": "Linear", "symbol": "BTCPERP", "baseAsset": "BTC", "quoteAsset": "USDC", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null }
        ]
        """;

    /// <summary>
    ///     The catalog of shares of T-Invest the fake service lists (change add-moex-shares): <c>SBER</c> with its terms and a
    ///     short allowed, <c>GAZP</c> without a name and without the flag of a short, and a delisted share.
    /// </summary>
    // The shape of GET api/instruments/tinvest of the real service (its own controller test): the exchange, the uid, the
    // ticker, the rules, the name and the flag of a short are inside «listing»; at the top only id, listing, firstSeenAt and
    // delistedAt. GAZP has no name and no flag of a short.
    public const string SharesCatalog =
        """
        [
          { "id": "sber", "listing": { "exchange": "tinvest", "uid": "uid-sber", "ticker": "SBER", "rules": { "tickSize": 0.01, "quantityStep": 10, "minQuantity": 10, "minAmount": null }, "name": "Сбер Банк", "shortEnabled": true }, "firstSeenAt": "2026-03-01T00:00:00+00:00", "delistedAt": null },
          { "id": "gazp", "listing": { "exchange": "tinvest", "uid": "uid-gazp", "ticker": "GAZP", "rules": { "tickSize": 0.01, "quantityStep": 10, "minQuantity": 10, "minAmount": null }, "name": null, "shortEnabled": null }, "firstSeenAt": "2026-03-01T00:00:00+00:00", "delistedAt": null },
          { "id": "old", "listing": { "exchange": "tinvest", "uid": "uid-old", "ticker": "OLDS", "rules": { "tickSize": 0.1, "quantityStep": 1, "minQuantity": 1, "minAmount": null }, "name": "Старая", "shortEnabled": false }, "firstSeenAt": "2026-03-01T00:00:00+00:00", "delistedAt": "2026-06-01T00:00:00+00:00" }
        ]
        """;

    public HttpClient Http => _sockets ?? _host.GetTestClient();

    private MarketDataServer(IHost host, GrpcChannel channel, FakeMarketData data, HttpClient? sockets = null)
    {
        _host = host;
        Channel = channel;
        Data = data;
        _sockets = sockets;
    }

    public static async Task<MarketDataServer> Start(bool sockets = false)
    {
        var data = new FakeMarketData();
        IHost host = await new HostBuilder()
            .ConfigureWebHost(web => (sockets
                    ? web.UseKestrel(kestrel =>
                    {
                        kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1);
                        kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2);
                    })
                    : web.UseTestServer())
                .ConfigureServices(services =>
                {
                    services.AddGrpc();
                    services.AddSingleton(data);
                })
                .Configure(app =>
                {
                    // The outage of the service (review of group 11), before every endpoint.
                    app.Use(async (context, next) =>
                    {
                        switch (data.OutageNow())
                        {
                            case FakeOutage.Hang:
                                await Task.Delay(Timeout.Infinite, context.RequestAborted);
                                return;
                            case FakeOutage.Reset:
                                context.Abort();
                                return;
                            case FakeOutage.Slow:
                                await Task.Delay(data.SlowAnswer, context.RequestAborted);
                                break;
                        }

                        if (data.FailWhen?.Invoke(context.Request.Path.Value ?? "") == true)
                        {
                            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                            return;
                        }

                        await next();
                    });
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapGrpcService<FakeCandleFeed>();
                        endpoints.MapGrpcService<FakeFundingFeed>();
                        endpoints.MapGrpcService<FakeFundingRateFeed>();
                        endpoints.MapGrpcService<FakeOpenInterestFeed>();
                        endpoints.MapGrpcService<FakeLongShortRatioFeed>();
                        endpoints.MapGet("/api/instruments/bybit", () =>
                        {
                            lock (data)
                            {
                                data.CatalogReads++;
                                data.CatalogAnswered = true;
                            }

                            return Results.Text(data.Catalog, "application/json");
                        });
                        endpoints.MapGet("/api/instruments/tinvest", async () =>
                        {
                            lock (data)
                            {
                                data.SharesCatalogReads++;
                            }

                            if (data.SharesCatalogGate is { } gate)
                            {
                                await gate.Task;
                            }

                            return data.SharesCatalogFailure is { } failure ? Results.StatusCode(failure) : Results.Text(data.SharesCatalog, "application/json");
                        });
                        endpoints.MapGet("/api/trading-schedule/tinvest", (HttpRequest request) => FakeScheduleDay.Answer(data, request));
                        endpoints.MapGet("/api/instruments/{id}/candles", (HttpRequest request, string id) => FakeRecentHistory.Candles(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/funding-payments", (HttpRequest request, string id) => FakeRecentHistory.Funding(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/open-interest", (HttpRequest request, string id) => FakeRecentHistory.OpenInterest(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/long-short-ratio", (HttpRequest request, string id) => FakeRecentHistory.LongShortRatio(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/funding-rate", (HttpRequest request, string id) => FakeRecentHistory.FundingRate(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/liquidations", (HttpRequest request, string id) => FakeRecentHistory.Liquidations(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/order-book", (HttpRequest request, string id) => FakeOrderBook.Now(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/order-book/walls", (HttpRequest request, string id) => FakeOrderBook.Walls(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/order-book/minutes", (HttpRequest request, string id) => FakeOrderBook.Minutes(data, request, id));
                        endpoints.MapGet("/api/instruments/{id}/order-book/map", (HttpRequest request, string id) => FakeOrderBook.Map(data, request, id));
                    });
                }))
            .StartAsync();
        if (sockets)
        {
            // The first address is that of HTTP/1.1, the second that of HTTP/2, as they are listened to.
            string[] addresses = [.. host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses];
            var rest = new HttpClient { BaseAddress = new Uri(addresses[0]), Timeout = TimeSpan.FromMinutes(1) };
            return new MarketDataServer(host, GrpcChannel.ForAddress(addresses[1]), data, rest);
        }

        var channel = GrpcChannel.ForAddress(
            "http://localhost",
            new GrpcChannelOptions { HttpHandler = host.GetTestServer().CreateHandler() });
        return new MarketDataServer(host, channel, data);
    }

    public async ValueTask DisposeAsync()
    {
        _sockets?.Dispose();
        Channel.Dispose();
        await _host.StopAsync();
        _host.Dispose();
    }
}
