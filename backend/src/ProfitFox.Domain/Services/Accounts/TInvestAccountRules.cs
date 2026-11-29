using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;

namespace ProfitFox.Domain.Services.Accounts;

/// <summary>
///     Which account of T-Invest the bench takes (change add-tinvest-accounts, design.md, decision 2; spec exchange-accounts
///     «Счета токена Т-Инвест»): an open broker account the token has the full access to. The rules are checked in this order,
///     and the first broken one is the answer: an account that is not open, an account that is not a broker one — at the field
///     of the account —, a token that may not trade — at the field of the token.
/// </summary>
public static class TInvestAccountRules
{
    /// <summary>
    ///     Why the account is refused; null when it is taken.
    /// </summary>
    public static AccountProblem? Check(BrokerAccountInfo account)
    {
        if (account.Status != BrokerAccountStatus.Open)
        {
            return new AccountProblem("AccountNotOpen", account.Status == BrokerAccountStatus.Closed ? "счёт закрыт" : "счёт ещё не открыт", "brokerAccount");
        }

        if (account.Kind != BrokerAccountKind.Broker)
        {
            return new AccountProblem("NotBrokerAccount", account.Kind switch
            {
                BrokerAccountKind.Iis => "нужен брокерский счёт, это ИИС",
                BrokerAccountKind.InvestBox => "нужен брокерский счёт, это инвесткопилка",
                _ => "нужен брокерский счёт"
            }, "brokerAccount");
        }

        return account.Access == BrokerAccess.Full ? null : NotTrading();
    }

    /// <summary>
    ///     The refusal of a token that may not trade with the account: it only reads, or has no access to it.
    /// </summary>
    public static AccountProblem NotTrading()
    {
        return new AccountProblem("TokenCannotTrade", "токен не может торговать: нужен полный доступ", "token");
    }

    /// <summary>
    ///     The refusal of an account the token does not see (spec exchange-accounts «Счёта у токена нет»).
    /// </summary>
    public static AccountProblem Unseen(string brokerAccount)
    {
        return new AccountProblem("UnknownBrokerAccount", $"токен не видит счёт {brokerAccount}", "brokerAccount");
    }

    /// <summary>
    ///     The refusal of an account of T-Invest already added (spec exchange-accounts «Один аккаунт на счёт брокера»), with the
    ///     name it was added under.
    /// </summary>
    public static AccountProblem TakenAccount(string name)
    {
        return new AccountProblem("TakenAccount", $"этот счёт Т-Инвест уже добавлен под именем «{name}»", "brokerAccount");
    }

    /// <summary>
    ///     Why the token is refused before T-Invest is called; null when it is taken (spec exchange-accounts «Пустой токен»,
    ///     «Токен не того вида»). The token goes into the header <c>authorization</c> of every call, so past its trimmed ends
    ///     it is printable ASCII only: no space, no line break, no control, no letter beyond ASCII.
    /// </summary>
    public static AccountProblem? CheckToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new AccountProblem("Required", "нужен токен", "token");
        }

        return IsHeaderValue(token.Trim())
            ? null
            : new AccountProblem("InvalidToken", "токен — латинские буквы, цифры и знаки, без пробелов и переводов строки", "token");
    }

    /// <summary>
    ///     Whether every character of <paramref name="token" /> is printable ASCII, from <c>!</c> to <c>~</c>.
    /// </summary>
    public static bool IsHeaderValue(string token)
    {
        return token.Length > 0 && token.All(character => character is > ' ' and < '\u007f');
    }

    /// <summary>
    ///     The problems of the fields of a new account of T-Invest, before T-Invest is called (spec exchange-accounts «Пустой
    ///     токен»): the name by the rules of a name, a token and an account given.
    /// </summary>
    public static List<AccountProblem> CheckFields(string? name, string? token, string? brokerAccount)
    {
        List<AccountProblem> problems = [];
        if (AccountRules.CheckName(name) is { } problem)
        {
            problems.Add(problem);
        }

        if (CheckToken(token) is { } refused)
        {
            problems.Add(refused);
        }

        if (string.IsNullOrWhiteSpace(brokerAccount))
        {
            problems.Add(new AccountProblem("Required", "нужен счёт", "brokerAccount"));
        }

        return problems;
    }
}
