using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Trades.SaveTradeSettings;

/// <summary>
///     Saves the settings of the risk module in place of those before (spec trade-risk «Настройки риска»): they act on the
///     next entries, the trades already there keep their numbers. The moment of the save is kept to the microsecond, as the
///     store keeps it.
/// </summary>
public sealed record SaveTradeSettingsCommand(TradeSettings Settings, Exchange Exchange = Exchange.Bybit) : IRequest<TradeSettings>;

internal sealed class SaveTradeSettingsCommandHandler(ITradeSettingsRepository settings, IExchangeAccountRepository accounts, TimeProvider time)
    : IRequestHandler<SaveTradeSettingsCommand, TradeSettings>
{
    /// <exception cref="TradeSettingsRequestException">A field is refused, or the default account is not there or not of Bybit.</exception>
    public async Task<TradeSettings> Handle(SaveTradeSettingsCommand request, CancellationToken cancellationToken)
    {
        List<SettingsProblem> problems = [.. TradeSettingsRules.Check(request.Settings, request.Exchange)];
        if (request.Settings.DefaultAccountId is { } id)
        {
            ExchangeAccount? account = await accounts.FindAsync(id, cancellationToken);
            if (account is null)
            {
                problems.Insert(0, new SettingsProblem("defaultAccountId", "NoAccount", "такого аккаунта нет"));
            }
            else if (account.Exchange != request.Exchange)
            {
                // An account trades on its own exchange (change take-moex-idea-trades, spec exchange-accounts «Аккаунт торгует
                // на своей бирже»): the set of an exchange takes an account of it only.
                problems.Insert(0, request.Exchange == Exchange.Bybit
                    ? new SettingsProblem("defaultAccountId", "NotBybitAccount", $"аккаунт «{account.Name}» — Т-Инвест, а сделки по идеям идут на Bybit")
                    : new SettingsProblem("defaultAccountId", "NotTInvestAccount", $"аккаунт «{account.Name}» — Bybit, а сделки по акциям идут через Т-Инвест"));
            }
        }

        if (problems.Count > 0)
        {
            throw new TradeSettingsRequestException(problems);
        }

        DateTimeOffset now = time.GetUtcNow();
        TradeSettings saved = request.Settings with { SavedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)) };
        await settings.SaveAsync(request.Exchange, saved, cancellationToken);
        return saved;
    }
}
