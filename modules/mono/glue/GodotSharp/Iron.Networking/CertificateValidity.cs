using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Iron.Networking;

/// <summary>
/// Reads the validity period of a PEM certificate. The engine's own certificate class has no accessor for it, and a host
/// that reuses an expired certificate would otherwise only show up as a TLS failure of every client.
/// </summary>
internal static class CertificateValidity
{
    /// <summary>
    /// Why the first certificate of <paramref name="pem"/> cannot be used at <paramref name="now"/> ("expired on 2031-01-01"),
    /// or <c>null</c> when it can or cannot be read here (loading it reports that). <paramref name="generatedByIron"/> is
    /// whether it is a self-signed certificate made for <see cref="TransportSecurity.SelfSignedName"/> by the engine, which
    /// the host may replace; anything else is the user's.
    /// </summary>
    public static string? Problem(string pem, DateTimeOffset now, out bool generatedByIron)
    {
        generatedByIron = false;
        X509Certificate2 certificate;
        try
        {
            certificate = X509Certificate2.CreateFromPem(pem);
        }
        catch (CryptographicException)
        {
            return null;
        }
        using (certificate)
        {
            // Whatever order the writer put the name parts in.
            generatedByIron = certificate.Subject == certificate.Issuer
                && certificate.GetNameInfo(X509NameType.SimpleName, false) == TransportSecurity.SelfSignedName
                && certificate.Subject.Contains("O=Iron Engine", StringComparison.Ordinal);
            DateTimeOffset notAfterUtc = certificate.NotAfter.ToUniversalTime();
            DateTimeOffset notBeforeUtc = certificate.NotBefore.ToUniversalTime();
            if (now > notAfterUtc)
                return "expired on " + notAfterUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (now < notBeforeUtc)
                return "is not valid before " + notBeforeUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return null;
        }
    }
}
