using MediatR;

using Microsoft.AspNetCore.Mvc;

using ProfitFox.Application.Commands.Accounts.AddAccount;
using ProfitFox.Application.Commands.Accounts.AddTInvestAccount;
using ProfitFox.Application.Commands.Accounts.DeleteAccount;
using ProfitFox.Application.Commands.Accounts.RenameAccount;
using ProfitFox.Application.Contracts.Accounts;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Accounts;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Presentation.Contracts.Accounts;
using ProfitFox.Presentation.Contracts.Errors;

namespace ProfitFox.Presentation.Controllers;

/// <summary>
///     <c>/api/accounts</c> (change add-exchange-accounts, spec exchange-accounts; design.md, decisions 6 and 8): the
///     accounts of Bybit, their addition with the check of the key at Bybit, a new name, the removal and the free money.
///     A refused field or key answers 422 at its field, a key Bybit does not take 422 at <c>apiKey</c> with the reason of
///     Bybit, an exchange that did not answer 503, another refusal of Bybit 502, a secret that does not decrypt 409. The
///     accounts of T-Invest (change add-tinvest-accounts, design.md, decision 3) have their own addition and the accounts of a
///     token, with the token in the body; a token T-Invest does not take is 422 at <c>token</c>, and a balance while the broker
///     counts the limits anew 503; a certificate of T-Invest the bench does not trust 502 with the root file to put in place.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AccountsController(ISender sender) : ControllerBase
{
    /// <summary>
    ///     Every account, or with <paramref name="exchange" /> — <c>bybit</c> or <c>tinvest</c> — only those of that exchange: the
    ///     dialog of an entry and the default account of «Риск» take the accounts of Bybit (change add-tinvest-accounts,
    ///     design.md, decision 4). Another exchange is 422 at <c>exchange</c>.
    /// </summary>
    [HttpGet(Name = "ListAccounts")]
    [ProducesResponseType<AccountResponse[]>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AccountResponse[]>> List([FromQuery] string? exchange, CancellationToken cancellation)
    {
        if (exchange is { Length: > 0 } and not ("bybit" or "tinvest"))
        {
            return UnprocessableEntity(new ErrorResponse([new RequestError("UnknownExchange", "биржа — bybit или tinvest") { Field = "exchange" }]));
        }

        Exchange? only = exchange switch
        {
            "bybit" => Exchange.Bybit,
            "tinvest" => Exchange.TInvest,
            _ => null
        };
        return (await sender.Send(new GetAccountsQuery(only), cancellation)).Select(Of).ToArray();
    }

    [HttpPost(Name = "AddAccount")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AccountResponse>> Add(AddAccountRequest request, CancellationToken cancellation)
    {
        return await Answer<AccountResponse>(async () =>
        {
            ExchangeAccount account = await sender.Send(new AddAccountCommand(request.Name, request.ApiKey, request.Secret), cancellation);
            return CreatedAtRoute("ListAccounts", null, Of(account));
        });
    }

    /// <summary>
    ///     The accounts the token of T-Invest sees, each with whether it can be an account of the bench; nothing is kept.
    /// </summary>
    [HttpPost("tinvest/brokers", Name = "ListTInvestBrokerAccounts")]
    [ProducesResponseType<TInvestBrokerAccountResponse[]>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<TInvestBrokerAccountResponse[]>> TInvestBrokers(TInvestBrokersRequest request, CancellationToken cancellation)
    {
        return await Answer<TInvestBrokerAccountResponse[]>(async () =>
            (await sender.Send(new GetTInvestBrokerAccountsQuery(request.Token), cancellation)).Select(Of).ToArray());
    }

    /// <summary>
    ///     Adds an account of T-Invest: the server asks T-Invest the accounts of the token anew before it saves anything.
    /// </summary>
    [HttpPost("tinvest", Name = "AddTInvestAccount")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AccountResponse>> AddTInvest(AddTInvestAccountRequest request, CancellationToken cancellation)
    {
        return await Answer<AccountResponse>(async () =>
        {
            ExchangeAccount account = await sender.Send(new AddTInvestAccountCommand(request.Name, request.Token, request.BrokerAccount), cancellation);
            return CreatedAtRoute("ListAccounts", null, Of(account));
        });
    }

    [HttpPut("{id:guid}", Name = "RenameAccount")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AccountResponse>> Rename(Guid id, RenameAccountRequest request, CancellationToken cancellation)
    {
        return await Answer<AccountResponse>(async () => Of(await sender.Send(new RenameAccountCommand(id, request.Name), cancellation)));
    }

    /// <summary>
    ///     Removes the account; 409 while a trade of it holds its pair (change take-idea-trades).
    /// </summary>
    [HttpDelete("{id:guid}", Name = "DeleteAccount")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken cancellation)
    {
        try
        {
            return await sender.Send(new DeleteAccountCommand(id), cancellation) ? NoContent() : Problem($"There is no account {id}.", statusCode: StatusCodes.Status404NotFound);
        }
        catch (TradeConflictException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>
    ///     The free money of the account, read at its exchange now; nothing is kept. An account of T-Invest whose token no
    ///     longer sees it at the broker answers 200 with <c>read: false</c> and the reason in <c>notRead</c>: its
    ///     <c>free</c> is nought that is no balance.
    /// </summary>
    [HttpGet("{id:guid}/balance", Name = "GetAccountBalance")]
    [ProducesResponseType<AccountBalanceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AccountBalanceResponse>> Balance(Guid id, CancellationToken cancellation)
    {
        return await Answer<AccountBalanceResponse>(async () =>
        {
            AccountBalanceInternal balance = await sender.Send(new GetAccountBalanceQuery(id), cancellation);
            return new AccountBalanceResponse(balance.Free, balance.MarginMode, balance.Currency, balance.Tariff, balance.Tradable, balance.Read, balance.NotRead);
        });
    }

    private static AccountResponse Of(ExchangeAccount account)
    {
        return new AccountResponse(
            account.Id,
            account.Name,
            ExchangeName(account.Exchange),
            account.Uid,
            account.ApiKey,
            account.BrokerAccount,
            account.BrokerAccountName,
            account.MarginMode,
            account.Tariff,
            account.CreatedAt);
    }

    private static TInvestBrokerAccountResponse Of(BrokerAccountInternal broker)
    {
        BrokerAccountInfo account = broker.Account;
        string kind = account.Kind switch
        {
            BrokerAccountKind.Broker => "broker",
            BrokerAccountKind.Iis => "iis",
            BrokerAccountKind.InvestBox => "investBox",
            _ => "other"
        };
        string status = account.Status switch
        {
            BrokerAccountStatus.New => "new",
            BrokerAccountStatus.Open => "open",
            BrokerAccountStatus.Closed => "closed",
            _ => "unknown"
        };
        string access = account.Access switch
        {
            BrokerAccess.Full => "full",
            BrokerAccess.ReadOnly => "readOnly",
            _ => "none"
        };
        return new TInvestBrokerAccountResponse(account.Id, account.Name, kind, status, access, broker.Suitable, broker.Refusal?.Reason);
    }

    /// <summary>
    ///     The exchange as the API names it: <c>bybit</c> or <c>tinvest</c>.
    /// </summary>
    public static string ExchangeName(Exchange exchange)
    {
        return exchange == Exchange.TInvest ? "tinvest" : "bybit";
    }

    private async Task<ActionResult<T>> Answer<T>(Func<Task<ActionResult<T>>> act)
    {
        try
        {
            return await act();
        }
        catch (AccountRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Problems.Select(problem => new RequestError(problem.Code, problem.Reason) { Field = problem.Field })]));
        }
        catch (ExchangeKeyRejectedException exception) when (exception.Exchange == Exchange.TInvest)
        {
            return UnprocessableEntity(new ErrorResponse([new RequestError("TokenRejected", exception.Message) { Field = "token" }]));
        }
        catch (ExchangeKeyRejectedException exception)
        {
            return UnprocessableEntity(new ErrorResponse([new RequestError("KeyRejected", exception.Message) { Field = "apiKey" }]));
        }
        catch (ExchangeUntrustedException exception)
        {
            // The advice of the root file only where the root file cures it (fourth round); the journal has the full reason.
            string detail = exception.Problem switch
            {
                CertificateProblem.UntrustedRoot => "Стенд не доверяет сертификату Т-Инвест: положите корневой сертификат russian_trusted_root_ca.cer в Clients/TInvest/Certificates рядом с приложением.",
                CertificateProblem.NameMismatch => "Стенд не доверяет сертификату Т-Инвест: имя в сертификате сервера не совпадает с адресом TInvest:Endpoint. Корневой сертификат тут не поможет.",
                CertificateProblem.Dates => "Стенд не доверяет сертификату Т-Инвест: сертификат сервера или его цепочки просрочен или ещё не действует. Проверьте часы этой машины; корневой сертификат тут не поможет.",
                _ => "Стенд не доверяет сертификату Т-Инвест: сертификат сервера не прошёл проверку, причина — в журнале. Корневой сертификат тут не поможет."
            };
            return Problem(detail, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (ExchangeUnavailableException exception)
        {
            string exchange = exception.Exchange == Exchange.TInvest ? "Т-Инвест" : "Bybit";
            return Problem(exception.Detail ?? $"{exchange} не отвечает: попробуйте ещё раз позже.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (ExchangeException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (BalanceRecountingException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (SecretUnreadableException exception) when (exception.Exchange == Exchange.TInvest)
        {
            return Problem("Токен аккаунта не читается: удалите аккаунт и добавьте его заново.", statusCode: StatusCodes.Status409Conflict);
        }
        catch (SecretUnreadableException)
        {
            return Problem("Секрет аккаунта не читается: удалите аккаунт и добавьте его заново.", statusCode: StatusCodes.Status409Conflict);
        }
        catch (KeyNotFoundException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }
}
