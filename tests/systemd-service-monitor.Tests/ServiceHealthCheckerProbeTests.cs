#nullable enable

using System.ComponentModel;
using FluentAssertions;
using SystemdServiceMonitor.Exceptions;
using SystemdServiceMonitor.Utilities;
using Xunit;

namespace SystemdServiceMonitor.Tests;

/// <summary>
/// Tests for the live systemctl probe in <see cref="ServiceHealthChecker"/>, using a fake process runner.
/// </summary>
public class ServiceHealthCheckerProbeTests
{
    /// <summary>
    /// Tests that a successful <c>systemctl is-active</c> run yields a healthy result.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_ExitZero_ReturnsHealthy()
    {
        // Arrange
        var runner = FakeProcessRunner.Exiting(0, "active\n");

        // Act
        var result = await ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner);

        // Assert
        result.IsHealthy.Should().BeTrue();
        result.Reason.Should().BeNull();
        result.UnitName.Should().Be("nginx.service");
    }

    /// <summary>
    /// Tests that the probe runs <c>systemctl is-active &lt;unit&gt;</c> with the given timeout.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_ValidUnit_RunsSystemctlIsActiveWithTimeout()
    {
        // Arrange
        var runner = FakeProcessRunner.Exiting(0, "active");
        var timeout = TimeSpan.FromSeconds(2);

        // Act
        await ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner, timeout);

        // Assert
        runner.Calls.Should().ContainSingle();
        var call = runner.Calls[0];
        call.FileName.Should().Be("systemctl");
        call.Arguments.Should().Equal("is-active", "nginx.service");
        call.Timeout.Should().Be(timeout);
    }

    /// <summary>
    /// Tests that a non-zero exit code yields an unhealthy result whose reason includes the exit code and state.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_NonZeroExit_ReturnsUnhealthyWithReason()
    {
        // Arrange
        var runner = FakeProcessRunner.Exiting(3, "inactive\n");

        // Act
        var result = await ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner);

        // Assert
        result.IsHealthy.Should().BeFalse();
        result.Reason.Should().Contain("exited with code 3").And.Contain("inactive");
        result.Reason.Should().Contain("nginx.service");
    }

    /// <summary>
    /// Tests that a non-zero exit with no output is reported as "no output" in the reason.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_NonZeroExitWithoutOutput_ReasonSaysNoOutput()
    {
        // Arrange
        var runner = FakeProcessRunner.Exiting(4, stdout: "   ");

        // Act
        var result = await ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner);

        // Assert
        result.IsHealthy.Should().BeFalse();
        result.Reason.Should().Contain("exited with code 4").And.Contain("no output");
    }

    /// <summary>
    /// Tests that a missing systemctl executable yields an unhealthy result instead of throwing.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_SystemctlMissing_ReturnsUnhealthyWithReason()
    {
        // Arrange
        var runner = FakeProcessRunner.Failing(new Win32Exception(2, "No such file or directory"));

        // Act
        var result = await ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner);

        // Assert
        result.IsHealthy.Should().BeFalse();
        result.Reason.Should().Contain("could not launch 'systemctl'");
    }

    /// <summary>
    /// Tests that an InvalidOperationException during process start yields an unhealthy result.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_ProcessStartInvalid_ReturnsUnhealthyWithReason()
    {
        // Arrange
        var runner = FakeProcessRunner.Failing(new InvalidOperationException("bad start info"));

        // Act
        var result = await ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner);

        // Assert
        result.IsHealthy.Should().BeFalse();
        result.Reason.Should().Contain("could not start 'systemctl'");
    }

    /// <summary>
    /// Tests that a timed-out systemctl run yields an unhealthy result that mentions the timeout.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_Timeout_ReturnsUnhealthyWithReason()
    {
        // Arrange
        var runner = FakeProcessRunner.Failing(new TimeoutException("took too long"));

        // Act
        var result = await ServiceHealthChecker.ProbeUnitHealthAsync(
            "nginx.service", runner, TimeSpan.FromSeconds(3));

        // Assert
        result.IsHealthy.Should().BeFalse();
        result.Reason.Should().Contain("did not finish within 3 seconds");
    }

    /// <summary>
    /// Tests that cancellation is not swallowed into an unhealthy result but propagates to the caller.
    /// </summary>
    [Fact]
    public async Task ProbeUnitHealthAsync_Cancelled_PropagatesOperationCanceledException()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var runner = FakeProcessRunner.Exiting(0);

        // Act
        var act = () => ServiceHealthChecker.ProbeUnitHealthAsync("nginx.service", runner, cancellationToken: cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>
    /// Tests that a null or whitespace unit name is rejected before any process is launched.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ProbeUnitHealthAsync_BlankUnitName_ThrowsArgumentException(string? unitName)
    {
        // Arrange
        var runner = FakeProcessRunner.Exiting(0);

        // Act
        var act = () => ServiceHealthChecker.ProbeUnitHealthAsync(unitName!, runner);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
        runner.Calls.Should().BeEmpty();
    }

    /// <summary>
    /// Tests that HealthCheckException exposes the service name and preserves the inner exception.
    /// </summary>
    [Fact]
    public void HealthCheckException_WithInnerException_ExposesServiceNameAndInner()
    {
        // Arrange
        var inner = new Win32Exception(2);

        // Act
        var exception = new HealthCheckException("nginx.service", "could not launch 'systemctl'", inner);

        // Assert
        exception.ServiceName.Should().Be("nginx.service");
        exception.InnerException.Should().BeSameAs(inner);
        exception.Message.Should().Contain("nginx.service").And.Contain("could not launch");
        exception.Should().BeAssignableTo<ServiceMonitorException>();
    }
}
