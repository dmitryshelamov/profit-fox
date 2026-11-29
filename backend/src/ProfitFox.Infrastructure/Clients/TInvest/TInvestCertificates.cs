using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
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
    /// <exception cref="TInvestRootUnreadableException">The file is there and does not read.</exception>
    public static TInvestCertificates FromFile(string file)
    {
        var roots = new X509Certificate2Collection();
        if (ReadRoot(file) is { } root)
        {
            roots.Add(root);
        }

        return new TInvestCertificates(roots);
    }

    /// <summary>
    ///     The certificate of <paramref name="file" />; null when there is no file.
    /// </summary>
    /// <exception cref="TInvestRootUnreadableException">
    ///     The file is there and does not read — empty, of another format, not allowed to read —; the message names it.
    /// </exception>
    public static X509Certificate2? ReadRoot(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return X509CertificateLoader.LoadCertificateFromFile(file);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new TInvestRootUnreadableException(
                file,
                $"The root certificate of T-Invest {file} does not read ({exception.GetType().Name}: {exception.Message}): put there the root «Russian Trusted Root CA» as a .cer file, or take the file away to trust the system store only.",
                exception);
        }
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

/// <summary>
///     The validation of the bench did not take the certificate of the server of T-Invest (third round of the review, finding
///     2): thrown by the validation callback of the channel, so only a handshake that failed on the certificate carries it —
///     not one that failed on the version of TLS or on an alert from the way. The message names what was wrong with the
///     certificate and its chain; nothing of a call is in it.
/// </summary>
internal sealed class TInvestCertificateRejectedException(SslPolicyErrors errors, X509Chain? chain) : AuthenticationException(Describe(errors, chain))
{
    private static string Describe(SslPolicyErrors errors, X509Chain? chain)
    {
        string[] statuses = chain is null ? [] : [.. chain.ChainStatus.Select(status => status.Status.ToString()).Distinct()];
        return statuses.Length > 0
            ? $"the certificate of the server is not taken: {errors} ({string.Join(", ", statuses)})"
            : $"the certificate of the server is not taken: {errors}";
    }
}

/// <summary>
///     The root file of T-Invest is there and does not read — empty, of another format, not allowed to read. The message
///     names the file and tells what to do with it.
/// </summary>
internal sealed class TInvestRootUnreadableException(string file, string message, Exception inner) : InvalidOperationException(message, inner)
{
    public string File { get; } = file;
}
