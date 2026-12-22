using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Infrastructure.Mqtt.Services;
using Xunit;

namespace SolaxHub.Integration.Tests.Mqtt;

/// <summary>The small pure rules of the MQTT client: own machine, back-off, outbox, certificate check.</summary>
public class MqttClientRulesTests
{
    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.0.1.1", true)]
    [InlineData("::1", true)]
    [InlineData("host.docker.internal", true)]
    [InlineData("192.168.1.10", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("mosquitto", false)]
    [InlineData("mqtt.example.com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Given_A_Host_Then_Own_Machine_Is(string? host, bool expected)
        => MqttHostRules.IsOwnMachine(host).Should().Be(expected);

    [Fact]
    public void Given_Repeated_Failures_Then_Backoff_Doubles_From_1s_To_30s()
    {
        // Arrange
        var backoff = new MqttBackoff();

        // Act
        var delays = Enumerable.Range(0, 8).Select(_ => backoff.Next().TotalSeconds).ToArray();

        // Assert
        delays.Should().Equal(1, 2, 4, 8, 16, 30, 30, 30);
    }

    [Fact]
    public void Given_A_Reset_Then_Backoff_Starts_At_1s_Again()
    {
        // Arrange
        var backoff = new MqttBackoff();
        backoff.Next();
        backoff.Next();
        backoff.Next();

        // Act
        backoff.Reset();

        // Assert
        backoff.Next().Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Given_Two_States_Put_When_Taken_Then_Only_The_Newer_Comes_Out()
    {
        // Arrange
        var outbox = new MqttOutbox();
        outbox.Put(new MqttInverterState("{\"n\":1}"));
        outbox.Put(new MqttInverterState("{\"n\":2}"));

        // Act
        var first = outbox.TryTake(out var state);
        var second = outbox.TryTake(out _);

        // Assert — newest wins, nothing queues up
        first.Should().BeTrue();
        state!.StateJson.Should().Be("{\"n\":2}");
        second.Should().BeFalse();
    }

    [Fact]
    public async Task Given_A_State_Put_Then_A_Waiting_Worker_Wakes_At_Once()
    {
        // Arrange
        var outbox = new MqttOutbox();
        var wait = outbox.WaitAsync(TimeSpan.FromMinutes(1), CancellationToken.None);

        // Act
        outbox.Put(new MqttInverterState("{}"));

        // Assert
        (await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(5)))).Should().Be(wait);
    }

    [Fact]
    public void Given_The_Platform_Found_No_Errors_Then_The_Certificate_Is_Accepted()
    {
        using var pki = new TestPki();

        var accepted = MqttCertificateValidator.IsAccepted(pki.Leaf, null, SslPolicyErrors.None, null, false, out var reason);

        accepted.Should().BeTrue();
        reason.Should().BeNull();
    }

    [Fact]
    public void Given_A_Private_Ca_Certificate_Then_It_Is_Refused_Without_And_Accepted_With_The_Ca()
    {
        using var pki = new TestPki();

        var without = MqttCertificateValidator.IsAccepted(
            pki.Leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, null, false, out var reasonWithout);
        var with = MqttCertificateValidator.IsAccepted(
            pki.Leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, [pki.Ca], false, out var reasonWith);

        without.Should().BeFalse();
        reasonWithout.Should().Contain("CaCertificatePath");
        with.Should().BeTrue();
        reasonWith.Should().BeNull();
    }

    [Fact]
    public void Given_Another_Ca_Then_The_Certificate_Is_Refused()
    {
        using var pki = new TestPki();
        using var other = new TestPki();

        var accepted = MqttCertificateValidator.IsAccepted(
            pki.Leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, [other.Ca], false, out var reason);

        accepted.Should().BeFalse();
        reason.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Given_A_Host_Name_Mismatch_Then_The_Certificate_Is_Refused_Even_With_The_Right_Ca()
    {
        using var pki = new TestPki();

        var accepted = MqttCertificateValidator.IsAccepted(
            pki.Leaf, null,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch,
            [pki.Ca], false, out var reason);

        accepted.Should().BeFalse();
        reason.Should().Contain("host name");
    }

    [Fact]
    public void Given_Allow_Untrusted_Then_Any_Certificate_Is_Accepted()
    {
        using var pki = new TestPki();

        var accepted = MqttCertificateValidator.IsAccepted(
            pki.Leaf, null,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch,
            null, allowUntrusted: true, out _);

        accepted.Should().BeTrue();
    }

    [Fact]
    public void Given_A_Pem_File_Then_The_Ca_Is_Loaded()
    {
        using var pki = new TestPki();
        var path = pki.WriteCaPem();
        try
        {
            var loaded = MqttCertificateValidator.LoadCaCertificates(path);

            loaded.Should().ContainSingle().Which.Thumbprint.Should().Be(pki.Ca.Thumbprint);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

/// <summary>A throw-away CA and a broker certificate issued by it.</summary>
internal sealed class TestPki : IDisposable
{
    private readonly RSA _caKey = RSA.Create(2048);
    private readonly RSA _leafKey = RSA.Create(2048);

    public TestPki()
    {
        var now = DateTimeOffset.UtcNow;

        var caRequest = new CertificateRequest("CN=SolaxHub Test CA", _caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        Ca = caRequest.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        var leafRequest = new CertificateRequest("CN=broker.test", _leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        Leaf = leafRequest.Create(Ca, now.AddDays(-1), now.AddDays(29), RandomNumberGenerator.GetBytes(8));
    }

    public X509Certificate2 Ca { get; }
    public X509Certificate2 Leaf { get; }

    public string WriteCaPem()
    {
        var path = Path.Combine(Path.GetTempPath(), $"solaxhub-test-ca-{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, Ca.ExportCertificatePem());
        return path;
    }

    public void Dispose()
    {
        Ca.Dispose();
        Leaf.Dispose();
        _caKey.Dispose();
        _leafKey.Dispose();
    }
}
