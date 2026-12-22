using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace SolaxHub.Infrastructure.Mqtt.Client;

/// <summary>
/// Decides whether the broker's TLS certificate is accepted: issued by a system CA, or by the
/// private CA of <c>MqttOptions:CaCertificatePath</c>, and always matching the host name.
/// </summary>
internal static class MqttCertificateValidator
{
    /// <summary>Loads one or more CA certificates from a PEM file, or a single one from a DER file.</summary>
    public static X509Certificate2Collection LoadCaCertificates(string path)
    {
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPemFile(path);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Not PEM: try DER below.
        }

        if (certificates.Count == 0)
            certificates.Add(X509CertificateLoader.LoadCertificateFromFile(path));

        return certificates;
    }

    /// <param name="certificate">The certificate the broker presented.</param>
    /// <param name="presentedChain">The chain the platform built, used for the intermediates the broker sent.</param>
    /// <param name="errors">What the platform's own check (system CAs + host name) found.</param>
    /// <param name="privateCas">The private CA to trust as well, if any.</param>
    /// <param name="allowUntrusted">Skip the check.</param>
    /// <param name="reason">Why the certificate was refused; null when accepted.</param>
    public static bool IsAccepted(
        X509Certificate? certificate,
        X509Chain? presentedChain,
        SslPolicyErrors errors,
        X509Certificate2Collection? privateCas,
        bool allowUntrusted,
        out string? reason)
    {
        reason = null;

        if (allowUntrusted || errors == SslPolicyErrors.None)
            return true;

        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            reason = "the broker presented no certificate";
            return false;
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            reason = "the certificate is not valid for the broker's host name";
            return false;
        }

        // Only chain errors are left: not issued by a CA the system trusts.
        if (privateCas is not { Count: > 0 })
        {
            reason = $"not issued by a trusted CA ({Describe(presentedChain)}); for a private CA set MqttOptions:CaCertificatePath";
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(privateCas);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (presentedChain is not null)
        {
            foreach (var element in presentedChain.ChainElements)
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        }

        var leaf = certificate as X509Certificate2 ?? new X509Certificate2(certificate);
        if (chain.Build(leaf))
            return true;

        reason = $"not issued by a system CA or by the CA in MqttOptions:CaCertificatePath ({Describe(chain)})";
        return false;
    }

    private static string Describe(X509Chain? chain)
    {
        if (chain is null || chain.ChainStatus.Length == 0)
            return "chain could not be built";

        return string.Join(", ", chain.ChainStatus.Select(s => s.Status.ToString()).Distinct());
    }
}
