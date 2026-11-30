using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.MarketData;

/// <summary>
///     The shares of the bench for the form of a run (change add-moex-shares, spec bench-run-queue «Биржа в форме запуска и в
///     CLI»): whether they are on, their default costs and the set of shares, ordered by ticker; no share while they are off.
/// </summary>
public sealed record GetSharesQuery : IRequest<SharesInternal>;

/// <summary>
///     Whether the shares are on, their default costs and the set of shares.
/// </summary>
public sealed record SharesInternal(bool Enabled, ShareCosts Costs, IReadOnlyList<Instrument> Shares);
