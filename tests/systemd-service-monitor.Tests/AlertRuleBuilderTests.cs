#nullable enable

using FluentAssertions;
using SystemdServiceMonitor.Models;
using Xunit;

namespace SystemdServiceMonitor.Tests;

/// <summary>
/// Tests for the <see cref="AlertRuleBuilder"/> fluent API.
/// </summary>
public class AlertRuleBuilderTests
{
    /// <summary>
    /// Tests that a rule built with only the required fields gets the documented defaults.
    /// </summary>
    [Fact]
    public void Build_RequiredFieldsOnly_AppliesDefaults()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceInactive);

        // Act
        var rule = builder.Build();

        // Assert
        rule.ServicePattern.Should().Be("nginx");
        rule.Condition.Should().Be(AlertCondition.ServiceInactive);
        rule.Name.Should().Be("nginx ServiceInactive");
        rule.Severity.Should().Be(AlertSeverity.Medium);
        rule.CooldownMinutes.Should().Be(15);
        rule.ConsecutiveEvaluationsRequired.Should().Be(1);
        rule.IsEnabled.Should().BeTrue();
        rule.EscalationPolicyId.Should().BeNull();
        rule.Tags.Should().BeEmpty();
        rule.Description.Should().BeEmpty();
        rule.Id.Should().NotBe(Guid.Empty);
    }

    /// <summary>
    /// Tests that every setter is carried through to the built rule.
    /// </summary>
    [Fact]
    public void Build_AllSettersUsed_CopiesValuesToRule()
    {
        // Arrange
        var policyId = Guid.NewGuid();

        // Act
        var rule = new AlertRuleBuilder()
            .ForService("api-*")
            .WhenState(AlertCondition.MemoryThresholdExceeded)
            .WithThreshold(512m)
            .WithSeverity(AlertSeverity.High)
            .Named("API memory")
            .WithDescription("Memory guard for API workers")
            .Cooldown(TimeSpan.FromMinutes(30))
            .RequireConsecutiveEvaluations(3)
            .WithEscalationPolicy(policyId)
            .WithTags("api", "memory")
            .WithTags("prod")
            .Disabled()
            .Build();

        // Assert
        rule.Name.Should().Be("API memory");
        rule.ServicePattern.Should().Be("api-*");
        rule.Condition.Should().Be(AlertCondition.MemoryThresholdExceeded);
        rule.Threshold.Should().Be(512m);
        rule.Severity.Should().Be(AlertSeverity.High);
        rule.Description.Should().Be("Memory guard for API workers");
        rule.CooldownMinutes.Should().Be(30);
        rule.ConsecutiveEvaluationsRequired.Should().Be(3);
        rule.EscalationPolicyId.Should().Be(policyId);
        rule.Tags.Should().Equal("api", "memory", "prod");
        rule.IsEnabled.Should().BeFalse();
    }

    /// <summary>
    /// Tests that the fluent example from the design notes produces a valid rule.
    /// </summary>
    [Fact]
    public void Build_FluentExample_ProducesRule()
    {
        // Arrange & Act
        var rule = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.CpuThresholdExceeded)
            .WithThreshold(90)
            .Cooldown(TimeSpan.FromMinutes(5))
            .Build();

        // Assert
        rule.Condition.Should().Be(AlertCondition.CpuThresholdExceeded);
        rule.Threshold.Should().Be(90m);
        rule.CooldownMinutes.Should().Be(5);
    }

    /// <summary>
    /// Tests that each builder call creates a distinct rule identifier.
    /// </summary>
    [Fact]
    public void Build_CalledTwice_ReturnsRulesWithDistinctIds()
    {
        // Arrange
        var builder = new AlertRuleBuilder().ForService("nginx").WhenState(AlertCondition.ServiceFailed);

        // Act
        var first = builder.Build();
        var second = builder.Build();

        // Assert
        first.Id.Should().NotBe(second.Id);
    }

    /// <summary>
    /// Tests that a missing service pattern is rejected.
    /// </summary>
    [Fact]
    public void Build_MissingServicePattern_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder().WhenState(AlertCondition.ServiceFailed);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*ServicePattern is required*");
    }

    /// <summary>
    /// Tests that a whitespace-only service pattern is rejected.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_BlankServicePattern_Throws(string pattern)
    {
        // Arrange
        var builder = new AlertRuleBuilder().ForService(pattern).WhenState(AlertCondition.ServiceFailed);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*ServicePattern is required*");
    }

    /// <summary>
    /// Tests that a service pattern containing inner whitespace is rejected.
    /// </summary>
    [Fact]
    public void Build_ServicePatternWithWhitespace_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder().ForService("my service").WhenState(AlertCondition.ServiceFailed);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*cannot contain whitespace*");
    }

    /// <summary>
    /// Tests that a missing condition is rejected, including the default enum value.
    /// </summary>
    [Fact]
    public void Build_MissingCondition_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder().ForService("nginx");

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Condition is required*");
    }

    /// <summary>
    /// Tests that an out-of-range enum cast is rejected.
    /// </summary>
    [Fact]
    public void Build_UndefinedCondition_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState((AlertCondition)999);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*is not a valid AlertCondition*");
    }

    /// <summary>
    /// Tests that quantitative conditions require a threshold.
    /// </summary>
    [Theory]
    [InlineData(AlertCondition.CpuThresholdExceeded)]
    [InlineData(AlertCondition.MemoryThresholdExceeded)]
    [InlineData(AlertCondition.RestartCountExceeded)]
    [InlineData(AlertCondition.UptimeBelowMinimum)]
    public void Build_QuantitativeConditionWithoutThreshold_Throws(AlertCondition condition)
    {
        // Arrange
        var builder = new AlertRuleBuilder().ForService("nginx").WhenState(condition);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*Threshold is required for condition {condition}*");
    }

    /// <summary>
    /// Tests that quantitative conditions reject zero or negative thresholds.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Build_QuantitativeConditionNonPositiveThreshold_Throws(decimal threshold)
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.CpuThresholdExceeded)
            .WithThreshold(threshold);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Threshold must be greater than 0*");
    }

    /// <summary>
    /// Tests that state-based conditions do not require a threshold.
    /// </summary>
    [Theory]
    [InlineData(AlertCondition.ServiceFailed)]
    [InlineData(AlertCondition.ServiceInactive)]
    [InlineData(AlertCondition.HealthCheckUnhealthy)]
    [InlineData(AlertCondition.AnyStateChange)]
    public void Build_StateConditionWithoutThreshold_Succeeds(AlertCondition condition)
    {
        // Arrange
        var builder = new AlertRuleBuilder().ForService("nginx").WhenState(condition);

        // Act
        var rule = builder.Build();

        // Assert
        rule.Condition.Should().Be(condition);
        rule.Threshold.Should().Be(0m);
    }

    /// <summary>
    /// Tests that an explicitly empty name is rejected rather than silently replaced by the derived name.
    /// </summary>
    [Fact]
    public void Build_BlankName_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .Named("  ");

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Name cannot be empty or whitespace*");
    }

    /// <summary>
    /// Tests that a negative cooldown is rejected.
    /// </summary>
    [Fact]
    public void Build_NegativeCooldown_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .Cooldown(TimeSpan.FromMinutes(-1));

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cooldown cannot be negative*");
    }

    /// <summary>
    /// Tests that a cooldown with a sub-minute remainder is rejected instead of being truncated.
    /// </summary>
    [Fact]
    public void Build_CooldownWithSecondsRemainder_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .Cooldown(TimeSpan.FromSeconds(90));

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cooldown must be a whole number of minutes*");
    }

    /// <summary>
    /// Tests that a cooldown longer than 24 hours is rejected.
    /// </summary>
    [Fact]
    public void Build_CooldownOverOneDay_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .Cooldown(TimeSpan.FromMinutes(1441));

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cooldown cannot exceed 1440 minutes*");
    }

    /// <summary>
    /// Tests that a zero cooldown is accepted.
    /// </summary>
    [Fact]
    public void Build_ZeroCooldown_Succeeds()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .Cooldown(TimeSpan.Zero);

        // Act
        var rule = builder.Build();

        // Assert
        rule.CooldownMinutes.Should().Be(0);
    }

    /// <summary>
    /// Tests that consecutive-evaluation counts outside 1..100 are rejected.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Build_ConsecutiveEvaluationsOutOfRange_Throws(int count)
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .RequireConsecutiveEvaluations(count);

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*ConsecutiveEvaluationsRequired must be between 1 and 100*");
    }

    /// <summary>
    /// Tests that blank tags are rejected.
    /// </summary>
    [Fact]
    public void Build_BlankTag_Throws()
    {
        // Arrange
        var builder = new AlertRuleBuilder()
            .ForService("nginx")
            .WhenState(AlertCondition.ServiceFailed)
            .WithTags("ok", " ");

        // Act
        var act = () => builder.Build();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Tags cannot contain*");
    }

    /// <summary>
    /// Tests that Build reports every problem at once, not only the first one.
    /// </summary>
    [Fact]
    public void Build_MultipleProblems_ReportsAllOfThem()
    {
        // Arrange
        var builder = new AlertRuleBuilder();

        // Act
        var act = () => builder.Build();

        // Assert
        var exception = act.Should().Throw<InvalidOperationException>().Which;
        exception.Message.Should().Contain("ServicePattern is required");
        exception.Message.Should().Contain("Condition is required");
    }

    /// <summary>
    /// Tests that null arguments are rejected at the call site.
    /// </summary>
    [Fact]
    public void Setters_NullArguments_ThrowArgumentNullException()
    {
        // Arrange
        var builder = new AlertRuleBuilder();

        // Act & Assert
        Action forService = () => builder.ForService(null!);
        Action named = () => builder.Named(null!);
        Action describe = () => builder.WithDescription(null!);
        Action tags = () => builder.WithTags(null!);

        forService.Should().Throw<ArgumentNullException>();
        named.Should().Throw<ArgumentNullException>();
        describe.Should().Throw<ArgumentNullException>();
        tags.Should().Throw<ArgumentNullException>();
    }
}
