using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Services.Ideas;

/// <summary>
///     An enabled strategy on one of its timeframes, as the scanner runs it: its latest version, checked and expanded, on the
///     exchange of its inclusion (change add-moex-ideas).
/// </summary>
public sealed record StrategyRunSpec(Guid Id, string Name, int Version, TimeSpan Timeframe, TradingStrategy Strategy, Exchange Exchange = Exchange.Bybit)
{
    public string Key => Exchange == Exchange.Bybit ? $"s:{Id}:{Version}:{Timeframe.Ticks}" : $"s:{Id}:{Version}:{Timeframe.Ticks}:tinvest";
}

/// <summary>
///     An enabled label: its signal on its latest version and the timeframe of the label.
/// </summary>
public sealed record LabelRunSpec(Guid SignalId, string Text, int Version, TimeSpan Timeframe, Signal Signal)
{
    public string Key => $"l:{SignalId}:{Version}:{Timeframe.Ticks}:{Text}";
}
