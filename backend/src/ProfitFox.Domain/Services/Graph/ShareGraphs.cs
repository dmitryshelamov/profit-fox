using ProfitFox.Domain.Services.Nodes;
using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Domain.Services.Graph;

/// <summary>
///     The graph of a strategy computed on shares (change add-moex-shares, design.md, decision 10; spec strategy-backtest
///     «Граф, который на акциях не считается»): a share has no funding and no open interest, so a node of the funding rate or
///     of the open interest is an error, and a node <c>pair-candle</c> may name only a share of the set of shares. The graph
///     is the expanded one; a node of a signal is reported on the <c>signal</c> node it came from.
/// </summary>
public static class ShareGraphs
{
    public static List<GraphError> Check(GraphDefinition graph, IReadOnlyCollection<string> shares)
    {
        var known = new HashSet<string>(shares, StringComparer.Ordinal);
        List<GraphError> errors = [];
        foreach (NodeDefinition node in graph.Nodes)
        {
            string? reason = node.Kind switch
            {
                NodeCatalog.FundingRate => "у акций фандинга нет",
                NodeCatalog.OpenInterest => "у акций нет OI",
                NodeCatalog.PairCandle when node.Settings.TryGetValue(NodeCatalog.Symbol, out string? symbol) && !known.Contains(symbol) => $"{symbol} нет среди акций",
                _ => null
            };
            if (reason is null)
            {
                continue;
            }

            GraphErrorCode code = node.Kind == NodeCatalog.PairCandle ? GraphErrorCode.UnknownPair : GraphErrorCode.NotOnShares;
            int slash = node.Id.IndexOf('/', StringComparison.Ordinal);
            errors.Add(slash < 0
                ? new GraphError(code, $"Узел {node.Id} ({node.Kind}) на акциях не считается: {reason}.") { Node = node.Id }
                : new GraphError(code, $"Узел {node.Id[(slash + 1)..]} ({node.Kind}) сигнала на акциях не считается: {reason}.") { Node = node.Id[..slash] });
        }

        return errors;
    }
}
