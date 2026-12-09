#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SystemdServiceMonitor.Extensions;

namespace SystemdServiceMonitor.Tests;

/// <summary>
/// Tests for <see cref="AlertExtensions"/> argument validation.
/// </summary>
public class AlertExtensionsTests
{
    [Fact]
    public void AddAlertRulesEngine_ShouldThrowArgumentNullException_WhenServicesIsNull()
    {
        // Arrange
        IServiceCollection services = null!;
        var configuration = new ConfigurationBuilder().Build();

        // Act
        var act = () => services.AddAlertRulesEngine(configuration);

        // Assert
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("services");
    }

    [Fact]
    public void AddAlertRulesEngine_ShouldThrowArgumentNullException_WhenConfigurationIsNull()
    {
        // Arrange
        var services = new ServiceCollection();
        IConfiguration configuration = null!;

        // Act
        var act = () => services.AddAlertRulesEngine(configuration);

        // Assert
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("configuration");
    }

    [Fact]
    public void AddAlertRulesEngine_ShouldReportServicesFirst_WhenBothArgumentsAreNull()
    {
        // Arrange
        IServiceCollection services = null!;
        IConfiguration configuration = null!;

        // Act
        var act = () => services.AddAlertRulesEngine(configuration);

        // Assert
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("services");
    }

    [Fact]
    public void AddAlertRulesEngine_ShouldReturnSameCollection_WhenArgumentsAreValid()
    {
        // Arrange
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        // Act
        var result = services.AddAlertRulesEngine(configuration);

        // Assert
        result.Should().BeSameAs(services);
    }
}
