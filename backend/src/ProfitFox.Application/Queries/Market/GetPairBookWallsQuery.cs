using MediatR;

using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the history of walls of a pair (change add-pair-order-book, spec pair-order-book «Таблица «Открытые /
///     История»»; design.md, decision 4): the walls of 90 days not smaller than the step of <see cref="Step" />, from the
///     latest start back, <see cref="PageSize" /> a page, the page after the wall of the cursor <see cref="After" /> — the
///     first without it —, and how many stood in the last 24 hours.
/// </summary>
public sealed record GetPairBookWallsQuery(string Symbol, int? Step, string? After) : IRequest<PairBookWallsInternal?>
{
    /// <summary>
    ///     The walls of a page.
    /// </summary>
    public const int PageSize = 50;
}

/// <summary>
///     A page of the history of walls: its walls as the tab shows them and the cursor of the page after it, null after the
///     last one; how many walls stood in the last 24 hours — of the first answer of the service, at most 1000 — and whether
///     more did. Null for a pair outside the set and for a share of MOEX.
/// </summary>
public sealed record PairBookWallsInternal(IReadOnlyList<BookWallRow> Items, string? Next, int LastDay, bool LastDayMore);
