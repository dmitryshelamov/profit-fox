using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using ProfitFox.Application.Exceptions;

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
        return Rejection(certificate, chain, errors) is null;
    }

    /// <summary>
    ///     Why the certificate of the server is not taken, with the statuses of the system chain and — when it was built — of
    ///     the chain to the roots of the file; null when it is taken (<see cref="Accepts" />).
    /// </summary>
    public TInvestCertificateRejectedException? Rejection(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return null;
        }

        X509ChainStatusFlags[] system = Statuses(chain);
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null || Roots.Count == 0)
        {
            return new TInvestCertificateRejectedException(errors, system);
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

        bool built;
        if (certificate is X509Certificate2 typed)
        {
            built = custom.Build(typed);
        }
        else
        {
            using X509Certificate2 loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            built = custom.Build(loaded);
        }

        return built ? null : new TInvestCertificateRejectedException(errors, [.. system, .. Statuses(custom)]);
    }

    private static X509ChainStatusFlags[] Statuses(X509Chain? chain)
    {
        return chain is null ? [] : [.. chain.ChainStatus.Select(status => status.Status)];
    }
}

/// <summary>
///     The validation of the bench did not take the certificate of the server of T-Invest (third round of the review, finding
///     2): thrown by the validation callback of the channel, so only a handshake that failed on the certificate carries it —
///     not one that failed on the version of TLS or on an alert from the way. The message names what was wrong with the
///     certificate and its chains; nothing of a call is in it. <see cref="Problem" /> sorts it for the owner (fourth round): a
///     wrong name first, then a date, then a root or a chain the root file can cure.
/// </summary>
internal sealed class TInvestCertificateRejectedException(SslPolicyErrors errors, IReadOnlyCollection<X509ChainStatusFlags> statuses) : AuthenticationException(Describe(errors, statuses))
{
    private const X509ChainStatusFlags DateFlags = X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.NotTimeNested;
    private const X509ChainStatusFlags RootFlags = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;

    public CertificateProblem Problem { get; } = Sort(errors, statuses);

    private static CertificateProblem Sort(SslPolicyErrors errors, IReadOnlyCollection<X509ChainStatusFlags> statuses)
    {
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return CertificateProblem.NameMismatch;
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return CertificateProblem.Other;
        }

        if (statuses.Any(status => (status & DateFlags) != 0))
        {
            return CertificateProblem.Dates;
        }

        // A failed chain with no status told is taken as the root: the advice of the file is then the likely one.
        return statuses.Count == 0 || statuses.Any(status => (status & RootFlags) != 0) ? CertificateProblem.UntrustedRoot : CertificateProblem.Other;
    }

    private static string Describe(SslPolicyErrors errors, IReadOnlyCollection<X509ChainStatusFlags> statuses)
    {
        string[] told = [.. statuses.Select(status => status.ToString()).Distinct()];
        return told.Length > 0
            ? $"the certificate of the server is not taken: {errors} ({string.Join(", ", told)})"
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
