using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     Certificates made for one test run (change add-tinvest-accounts, task 3.2): a root of its own, as «Russian Trusted
///     Root CA» is to the system store, an intermediate it signed, as «Russian Trusted Sub CA», and the certificate of the
///     server <c>localhost</c> the intermediate signed; a self-signed certificate of <c>localhost</c> nobody trusts; and, signed by
///     the intermediate, a certificate of another name and one that has ended. Not a
///     secret of anything.
/// </summary>
public sealed class TestCertificates : IDisposable
{
    private static readonly Lazy<TestCertificates> Shared = new Lazy<TestCertificates>(() => new TestCertificates());

    private TestCertificates()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Root = Authority("CN=profit-fox test root", null, now);
        Intermediate = Authority("CN=profit-fox test sub", Root, now);
        Server = Leaf("CN=localhost", Intermediate, now);
        SelfSigned = Leaf("CN=localhost", null, now);
        OtherName = Leaf("CN=other.example", Intermediate, now, "other.example");
        Expired = Leaf("CN=localhost", Intermediate, now.AddMonths(-3), validFor: TimeSpan.FromDays(30));
    }

    /// <summary>
    ///     The certificates of the run, made once.
    /// </summary>
    public static TestCertificates Instance => Shared.Value;

    public X509Certificate2 Root { get; }

    public X509Certificate2 Intermediate { get; }

    /// <summary>
    ///     The certificate of <c>localhost</c> with its private key, signed by <see cref="Intermediate" />.
    /// </summary>
    public X509Certificate2 Server { get; }

    /// <summary>
    ///     A certificate of <c>localhost</c> with its private key that signed itself.
    /// </summary>
    public X509Certificate2 SelfSigned { get; }

    /// <summary>
    ///     A certificate of <c>other.example</c> only, with its private key, signed by <see cref="Intermediate" />: its chain ends at
    ///     <see cref="Root" />, its name is not the one of the server (fourth round of the review).
    /// </summary>
    public X509Certificate2 OtherName { get; }

    /// <summary>
    ///     A certificate of <c>localhost</c> with its private key, signed by <see cref="Intermediate" />, that ended two months
    ///     ago (fourth round of the review).
    /// </summary>
    public X509Certificate2 Expired { get; }

    public void Dispose()
    {
        Root.Dispose();
        Intermediate.Dispose();
        Server.Dispose();
        SelfSigned.Dispose();
        OtherName.Dispose();
        Expired.Dispose();
    }

    private static X509Certificate2 Authority(string subject, X509Certificate2? issuer, DateTimeOffset now)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        if (issuer is null)
        {
            return Reload(request.CreateSelfSigned(now.AddMonths(-6), now.AddYears(1)));
        }

        // From half a year back, so that the certificate that has ended is within the time of its issuer.
        using X509Certificate2 signed = request.Create(issuer, now.AddMonths(-6), now.AddMonths(6), Serial());
        return Reload(signed.CopyWithPrivateKey(key));
    }

    private static X509Certificate2 Leaf(string subject, X509Certificate2? issuer, DateTimeOffset from, string? name = null, TimeSpan? validFor = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        if (name is null)
        {
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            names.AddIpAddress(IPAddress.IPv6Loopback);
        }
        else
        {
            names.AddDnsName(name);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        DateTimeOffset notBefore = from.AddDays(-1);
        DateTimeOffset notAfter = validFor is { } valid ? from.Add(valid) : from.AddMonths(3);
        if (issuer is null)
        {
            return Reload(request.CreateSelfSigned(notBefore, notAfter));
        }

        using X509Certificate2 signed = request.Create(issuer, notBefore, notAfter, Serial());
        return Reload(signed.CopyWithPrivateKey(key));
    }

    // A certificate with its key as a file would give it: SslStream of the server wants a key it can use.
    private static X509Certificate2 Reload(X509Certificate2 made)
    {
        using (made)
        {
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
        }
    }

    private static byte[] Serial()
    {
        return RandomNumberGenerator.GetBytes(16);
    }
}
