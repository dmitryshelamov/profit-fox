using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The generated clients of the services of T-Invest the trades of the shares use (change take-moex-idea-trades, design.md,
///     decisions 1, 5 and 11), built over the one channel of the process the first time one is asked for. A root file that does
///     not read as the channel is built leaves no channel: every call is then a broker that is unavailable, naming the file, as
///     <see cref="TInvestWithoutRoot" /> answers for the reads of the accounts, so the Worker leads the trades of Bybit
///     whatever happens to T-Invest.
/// </summary>
internal sealed class TInvestClients(Func<TInvestChannel> channel)
{
    private readonly Lazy<Set> _set = new Lazy<Set>(() => Build(channel));

    public TInvestClients(TInvestChannel channel)
        : this(() => channel)
    {
    }

    public OrdersService.OrdersServiceClient Orders => _set.Value.Orders;

    public StopOrdersService.StopOrdersServiceClient StopOrders => _set.Value.StopOrders;

    public MarketDataService.MarketDataServiceClient MarketData => _set.Value.MarketData;

    public OperationsService.OperationsServiceClient Operations => _set.Value.Operations;

    public OrdersStreamService.OrdersStreamServiceClient OrdersStream => _set.Value.OrdersStream;

    public OperationsStreamService.OperationsStreamServiceClient OperationsStream => _set.Value.OperationsStream;

    public MarketDataStreamService.MarketDataStreamServiceClient MarketDataStream => _set.Value.MarketDataStream;

    private static Set Build(Func<TInvestChannel> channel)
    {
        try
        {
            return new Set(channel().Channel);
        }
        catch (TInvestRootUnreadableException exception)
        {
            throw new ExchangeUnavailableException($"T-Invest is unavailable: the root certificate {exception.File} does not read")
            {
                Exchange = Exchange.TInvest,
                Detail = $"Т-Инвест недоступен: файл корневого сертификата {exception.File} не читается. Положите туда корень «Russian Trusted Root CA» в формате .cer или уберите файл и перезапустите стенд."
            };
        }
    }

    private sealed class Set(Grpc.Net.Client.GrpcChannel channel)
    {
        public OrdersService.OrdersServiceClient Orders { get; } = new OrdersService.OrdersServiceClient(channel);

        public StopOrdersService.StopOrdersServiceClient StopOrders { get; } = new StopOrdersService.StopOrdersServiceClient(channel);

        public MarketDataService.MarketDataServiceClient MarketData { get; } = new MarketDataService.MarketDataServiceClient(channel);

        public OperationsService.OperationsServiceClient Operations { get; } = new OperationsService.OperationsServiceClient(channel);

        public OrdersStreamService.OrdersStreamServiceClient OrdersStream { get; } = new OrdersStreamService.OrdersStreamServiceClient(channel);

        public OperationsStreamService.OperationsStreamServiceClient OperationsStream { get; } = new OperationsStreamService.OperationsStreamServiceClient(channel);

        public MarketDataStreamService.MarketDataStreamServiceClient MarketDataStream { get; } = new MarketDataStreamService.MarketDataStreamServiceClient(channel);
    }
}
