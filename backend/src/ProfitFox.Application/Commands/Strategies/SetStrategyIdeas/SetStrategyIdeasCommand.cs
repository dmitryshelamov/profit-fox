using MediatR;

using ProfitFox.Domain.ValueObjects.Ideas;

namespace ProfitFox.Application.Commands.Strategies.SetStrategyIdeas;

/// <summary>
///     Turns the ideas of the saved strategy <see cref="Strategy" /> on or off on <see cref="Timeframes" /> (change
///     add-ideas-and-market, spec strategy-ideas «Включение идей у стратегии») on <see cref="Exchange" />: <c>bybit</c> when
///     not given, or <c>tinvest</c> for the shares (change add-moex-ideas, spec strategy-ideas «Включение идей по акциям»).
/// </summary>
public sealed record SetStrategyIdeasCommand(string Strategy, bool Enabled, IReadOnlyList<string>? Timeframes, string? Exchange = null) : IRequest<StrategyIdeas>;
