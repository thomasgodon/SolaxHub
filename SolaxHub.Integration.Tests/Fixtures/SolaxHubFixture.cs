using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SolaxHub.Domain.Inverter;
using SolaxHub.Extensions;
using SolaxHub.Infrastructure.Knx.Client;
using SolaxHub.Infrastructure.Mqtt.Client;
using SolaxHub.Integration.Tests.Fixtures.Extensions;

namespace SolaxHub.Integration.Tests.Fixtures;

public class SolaxHubFixture
{
    private readonly ServiceCollection _serviceCollection = [];

    public ServiceProvider ServiceProvider { get; }

    /// <param name="configure">Extra registrations, applied after the hub's own.</param>
    /// <param name="settings">
    /// When given, the configuration is built from these keys only (no appsettings.json, no
    /// environment), so a test can leave whole option sections out.
    /// </param>
    public SolaxHubFixture(Action<IServiceCollection>? configure = null, IDictionary<string, string?>? settings = null)
    {
        IConfigurationBuilder configurationBuilder = settings is null
            ? new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                .AddEnvironmentVariables()
            : new ConfigurationBuilder().AddInMemoryCollection(settings);
        IConfiguration configuration = configurationBuilder.Build();

        _serviceCollection.AddLogging();
        _serviceCollection.AddSingleton(configuration);
        _serviceCollection.AddSolaxHub(configuration);

        configure?.Invoke(_serviceCollection);

        _serviceCollection.ReplaceWithMock<IInverterRepository>(ServiceLifetime.Singleton);
        _serviceCollection.ReplaceWithMock<IKnxClient>(ServiceLifetime.Singleton);
        // No test ever talks to a real broker.
        _serviceCollection.ReplaceWithMock<IMqttBrokerClient>(ServiceLifetime.Singleton);

        ServiceProvider = _serviceCollection.BuildServiceProvider();
    }

    public Mock<T> ConfigureMock<T>(Action<Mock<T>> configure) where T : class
    {
        ArgumentNullException.ThrowIfNull(configure);

        Mock<T> mock = ServiceProvider.GetRequiredService<Mock<T>>();
        configure(mock);
        return mock;
    }
}
