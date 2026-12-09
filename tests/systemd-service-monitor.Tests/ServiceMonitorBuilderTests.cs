#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Services;
using SystemdServiceMonitor.Utilities;

namespace SystemdServiceMonitor.Tests;

public class ServiceMonitorBuilderTests
{
    [Fact]
    public void Build_ShouldReturnConfiguration_WhenServiceAndIntervalSet()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder()
            .WithPollInterval(TimeSpan.FromSeconds(10))
            .WatchService("nginx.service");

        // Act
        var config = builder.Build();

        // Assert
        config.PollInterval.Should().Be(TimeSpan.FromSeconds(10));
        config.WatchedServices.Should().Equal("nginx.service");
        config.HealthChecker.Should().BeNull();
        config.AlertEngine.Should().BeNull();
    }

    [Fact]
    public void Build_ShouldThrowInvalidOperationException_WhenNoServiceWatched()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder().WithPollInterval(TimeSpan.FromSeconds(5));

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>().WithMessage("*at least one service*");
    }

    [Fact]
    public void Build_ShouldThrowInvalidOperationException_WhenIntervalNotSet()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder().WatchService("nginx.service");

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>().WithMessage("*poll interval*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void WithPollInterval_ShouldThrowArgumentOutOfRangeException_WhenIntervalNotPositive(int seconds)
    {
        // Arrange
        var builder = new ServiceMonitorBuilder();

        // Act
        var act = () => builder.WithPollInterval(TimeSpan.FromSeconds(seconds));

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>().And.ParamName.Should().Be("interval");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WatchService_ShouldThrowArgumentException_WhenUnitNameBlank(string? unitName)
    {
        // Arrange
        var builder = new ServiceMonitorBuilder();

        // Act
        var act = () => builder.WatchService(unitName!);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void WatchServices_ShouldAddAllUnits_InOrder()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder()
            .WithPollInterval(TimeSpan.FromSeconds(5))
            .WatchService("a.service");

        // Act
        var config = builder
            .WatchServices(new[] { "b.service", "c.service" })
            .Build();

        // Assert
        config.WatchedServices.Should().Equal("a.service", "b.service", "c.service");
    }

    [Fact]
    public void WatchServices_ShouldThrowArgumentNullException_WhenCollectionNull()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder();

        // Act
        var act = () => builder.WatchServices(null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void WatchServices_ShouldThrowArgumentException_WhenAnyUnitNameBlank()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder();

        // Act
        var act = () => builder.WatchServices(new[] { "a.service", " " });

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void WatchService_ShouldIgnoreDuplicates_WhenSameUnitAddedTwice()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder()
            .WithPollInterval(TimeSpan.FromSeconds(5))
            .WatchService("nginx.service")
            .WatchServices(new[] { "nginx.service", "redis.service" });

        // Act
        var config = builder.Build();

        // Assert
        config.WatchedServices.Should().Equal("nginx.service", "redis.service");
    }

    [Fact]
    public void UseHealthChecker_ShouldIncludeChecker_InBuiltConfiguration()
    {
        // Arrange
        var checker = Substitute.For<IServiceHealthChecker>();
        var builder = new ServiceMonitorBuilder()
            .WithPollInterval(TimeSpan.FromSeconds(5))
            .WatchService("nginx.service");

        // Act
        var config = builder.UseHealthChecker(checker).Build();

        // Assert
        config.HealthChecker.Should().BeSameAs(checker);
    }

    [Fact]
    public void UseHealthChecker_ShouldThrowArgumentNullException_WhenNull()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder();

        // Act
        var act = () => builder.UseHealthChecker(null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void UseAlertEngine_ShouldIncludeEngine_InBuiltConfiguration()
    {
        // Arrange
        var engine = CreateAlertEngine();
        var builder = new ServiceMonitorBuilder()
            .WithPollInterval(TimeSpan.FromSeconds(5))
            .WatchService("nginx.service");

        // Act
        var config = builder.UseAlertEngine(engine).Build();

        // Assert
        config.AlertEngine.Should().BeSameAs(engine);
    }

    [Fact]
    public void UseAlertEngine_ShouldThrowArgumentNullException_WhenNull()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder();

        // Act
        var act = () => builder.UseAlertEngine(null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Build_ShouldReturnIndependentSnapshot_WhenBuilderModifiedAfterwards()
    {
        // Arrange
        var builder = new ServiceMonitorBuilder()
            .WithPollInterval(TimeSpan.FromSeconds(5))
            .WatchService("nginx.service");
        var first = builder.Build();

        // Act
        builder.WatchService("redis.service").WithPollInterval(TimeSpan.FromSeconds(30));
        var second = builder.Build();

        // Assert
        first.WatchedServices.Should().Equal("nginx.service");
        first.PollInterval.Should().Be(TimeSpan.FromSeconds(5));
        second.WatchedServices.Should().Equal("nginx.service", "redis.service");
        second.PollInterval.Should().Be(TimeSpan.FromSeconds(30));
    }

    private static AlertRulesEngine CreateAlertEngine()
    {
        return new AlertRulesEngine(
            NullLogger<AlertRulesEngine>.Instance,
            Substitute.For<IOnCallScheduleService>(),
            Options.Create(new AlertOptions()),
            Substitute.For<IHttpClientFactory>());
    }
}
