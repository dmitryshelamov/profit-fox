namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The section <c>TInvest</c> of the settings (change add-tinvest-accounts, design.md, decision 5): where the calls of
///     T-Invest go, the name of the application in the header <c>x-app-name</c> and how long a call may take. There is no
///     token here: a token comes with each call, from the account.
/// </summary>
internal sealed class TInvestSettings
{
    /// <summary>
    ///     The only address the token of T-Invest goes to outside development.
    /// </summary>
    public const string OfficialEndpoint = "https://invest-public-api.tbank.ru";

    public string Endpoint { get; set; } = OfficialEndpoint;

    public string AppName { get; set; } = "profit-fox";

    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     Why the settings are refused, naming the setting; null when they are taken. The token of the full access goes where
    ///     <see cref="Endpoint" /> points (design.md, decision 5), so it is the official address of Invest API over https on
    ///     the port 443, and in development also an https address of this machine — <c>localhost</c>, <c>127.0.0.1</c> or
    ///     <c>::1</c> — for the stub of the tests. Plain http never.
    /// </summary>
    public string? Problem(bool development)
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || uri.PathAndQuery != "/" || uri.UserInfo.Length > 0)
        {
            return $"The setting TInvest:Endpoint is not an https address of Invest API: {OfficialEndpoint} is the only one taken.";
        }

        bool official = uri.IdnHost == new Uri(OfficialEndpoint).IdnHost && uri.Port == 443;
        bool local = uri.IsLoopback && (uri.IdnHost == "localhost" || uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6);
        if (!official && !(development && local))
        {
            return development
                ? $"The setting TInvest:Endpoint is {uri.GetLeftPart(UriPartial.Authority)}: the token of T-Invest goes only to {OfficialEndpoint}, or in development to an https address of this machine."
                : $"The setting TInvest:Endpoint is {uri.GetLeftPart(UriPartial.Authority)}: the token of T-Invest goes only to {OfficialEndpoint}.";
        }

        if (CallTimeout <= TimeSpan.Zero)
        {
            return "The setting TInvest:CallTimeout is not above zero: every call of T-Invest needs a deadline.";
        }

        return string.IsNullOrWhiteSpace(AppName) ? "The setting TInvest:AppName is empty." : null;
    }
}
