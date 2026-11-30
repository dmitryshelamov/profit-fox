namespace ProfitFox.Tests.Shared.Generators.Domain.Entities.Backtests;

/// <summary>
///     Graphs of strategies a share can compute (change add-moex-shares): only candles, no funding and no open interest.
/// </summary>
public static class ShareStrategies
{
    /// <summary>
    ///     A long on the first candle whose close is at least the threshold, closed after 4 hours.
    /// </summary>
    public const string CloseLong =
        """
        {
          "formatVersion": 1,
          "parameters": [{ "name": "threshold", "type": "number", "value": 100 }],
          "nodes": [
            { "id": "p", "kind": "parameters" },
            { "id": "c", "kind": "candle" },
            { "id": "high", "kind": "compare", "settings": { "operation": "ge" } },
            { "id": "first", "kind": "first-time" },
            { "id": "enter", "kind": "enter", "settings": { "side": "long" }, "inputs": { "size": 100 } },
            { "id": "position", "kind": "position" },
            { "id": "close-after", "kind": "close-after", "inputs": { "after": "4h" } }
          ],
          "wires": [
            { "from": "c.close", "to": "high.a" },
            { "from": "p.threshold", "to": "high.b" },
            { "from": "high.result", "to": "first.value" },
            { "from": "first.event", "to": "enter.when" },
            { "from": "enter.order", "to": "position.orders" },
            { "from": "position.position", "to": "close-after.position" },
            { "from": "close-after.order", "to": "position.orders" }
          ]
        }
        """;

    /// <summary>
    ///     <see cref="CloseLong" /> with a node <c>pair-candle</c> of <paramref name="symbol" /> in its graph.
    /// </summary>
    public static string WithPairCandle(string symbol)
    {
        return CloseLong.Replace(
            """{ "id": "c", "kind": "candle" },""",
            $$"""{ "id": "c", "kind": "candle" }, { "id": "other", "kind": "pair-candle", "settings": { "symbol": "{{symbol}}" } },""",
            StringComparison.Ordinal);
    }
}
