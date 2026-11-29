using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     Which certificate of the server of T-Invest the channel trusts (change add-tinvest-accounts, design.md, decision 5): a
///     chain the system store trusts, or a chain that ends at one of <see cref="Roots" /> — the root «Russian Trusted Root
///     CA» from the file next to the application, which the stores of macOS and of the Linux images do not have. The roots
///     are seen by this channel only, never by the system store; the name of the host is checked always.
/// </summary>
internal sealed class TInvestCertificates(X509Certificate2Collection roots)
{
    /// <summary>
    ///     The file of the root next to the application.
    /// </summary>
    public static string RootFile { get; } = Path.Combine(AppContext.BaseDirectory, "Clients", "TInvest", "Certificates", "russian_trusted_root_ca.cer");

    public X509Certificate2Collection Roots { get; } = roots;

    /// <summary>
    ///     The roots of <paramref name="file" />; none when there is no file: the system store is then the only trust.
    /// </summary>
    public static TInvestCertificates FromFile(string file)
    {
        var roots = new X509Certificate2Collection();
        if (File.Exists(file))
        {
            roots.Add(X509CertificateLoader.LoadCertificateFromFile(file));
        }

        return new TInvestCertificates(roots);
    }

    /// <summary>
    ///     Whether the certificate of the server is taken: the system validation passed, or only its chain failed and the chain
    ///     ends at a root of the file. A wrong name or no certificate is never taken.
    /// </summary>
    public bool Accepts(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null || Roots.Count == 0)
        {
            return false;
        }

        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.CustomTrustStore.AddRange(Roots);
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            // The intermediate certificates the server sent with its own.
            custom.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);
            foreach (X509ChainElement element in chain.ChainElements)
            {
                custom.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        if (certificate is X509Certificate2 typed)
        {
            return custom.Build(typed);
        }

        using X509Certificate2 loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return custom.Build(loaded);
    }
}
