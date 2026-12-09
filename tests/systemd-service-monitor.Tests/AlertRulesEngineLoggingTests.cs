#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;
using SystemdServiceMonitor.Services;
using Xunit;

/// <summary>
/// Verifies the structured lifecycle events <see cref="AlertRulesEngine"/> emits: rule loaded (3001),
/// rule matched (3002), rule suppressed by cooldown (3003), and rule evaluation failed (3004).
/// </summary>
public class AlertRulesEngineLoggingTests
{
    private const int RuleLoadedId = 3001;
    private const int RuleMatchedId = 3002;
    private const int RuleSuppressedByCooldownId = 3003;
    private const int RuleEvaluationFailedId = 3004;

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static (AlertRulesEngine Engine, RecordingLogger<AlertRulesEngine> Logger, ManualTimeProvider Clock) CreateEngine()
    {
        var logger = new RecordingLogger<AlertRulesEngine>();
        var clock = new ManualTimeProvider(Start);
        var engine = new AlertRulesEngine(
            logger,
            new InMemoryOnCallScheduleService(NullLogger<InMemoryOnCallScheduleService>.Instance),
            Options.Create(new AlertOptions()),
            Substitute.For<IHttpClientFactory>(),
            clock);

        return (engine, logger, clock);
    }

    private static AlertRule FailedRule(string name = "nginx-failed") => new()
    {
        Name = name,
        ServicePattern = "nginx*",
        Condition = AlertCondition.ServiceFailed,
        Severity = AlertSeverity.Critical,
    };

    private static ServiceStatus FailedNginx() => new()
    {
        UnitName = "nginx.service",
        State = ServiceState.Failed,
        HasFailed = true,
        FailureReason = "exit-code",
    };

    private static List<RecordingLogger<AlertRulesEngine>.Entry> Events(RecordingLogger<AlertRulesEngine> logger, int eventId)
        => logger.Entries.Where(e => e.EventId.Id == eventId).ToList();

    [Fact]
    public async Task AddRuleAsync_ShouldLogRuleLoaded_WithRuleNameAndPattern()
    {
        // Arrange
        var (engine, logger, _) = CreateEngine();
        var rule = FailedRule();

        // Act
        await engine.AddRuleAsync(rule);

        // Assert
        var loaded = Events(logger, RuleLoadedId).Should().ContainSingle().Subject;
        loaded.Level.Should().Be(LogLevel.Information);
        loaded.Message.Should().Contain("nginx-failed").And.Contain("nginx*");
    }

    [Fact]
    public async Task EvaluateServiceAsync_WhenRuleFires_ShouldLogRuleMatched_WithServiceRuleIdAndSeverity()
    {
        // Arrange
        var (engine, logger, _) = CreateEngine();
        var rule = FailedRule();
        await engine.AddRuleAsync(rule);

        // Act
        await engine.EvaluateServiceAsync(FailedNginx());

        // Assert
        var matched = Events(logger, RuleMatchedId).Should().ContainSingle().Subject;
        matched.Level.Should().Be(LogLevel.Information);
        matched.Message.Should().Contain("nginx.service")
            .And.Contain(rule.Id.ToString())
            .And.Contain("Critical");
        (await engine.GetActiveIncidentsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task EvaluateServiceAsync_WithinCooldown_ShouldLogSuppressedByCooldown_AndNotOpenSecondIncident()
    {
        // Arrange
        var (engine, logger, clock) = CreateEngine();
        await engine.AddRuleAsync(FailedRule());
        await engine.EvaluateServiceAsync(FailedNginx());
        clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        await engine.EvaluateServiceAsync(FailedNginx());

        // Assert
        var suppressed = Events(logger, RuleSuppressedByCooldownId).Should().ContainSingle().Subject;
        suppressed.Level.Should().Be(LogLevel.Debug);
        suppressed.Message.Should().Contain("nginx.service");
        Events(logger, RuleMatchedId).Should().HaveCount(2);
        (await engine.GetActiveIncidentsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task EvaluateServiceAsync_WhenOneRuleThrows_ShouldLogEvaluationFailed_AndStillEvaluateOtherRules()
    {
        // Arrange
        var (engine, logger, _) = CreateEngine();
        // A null pattern makes pattern matching throw for this rule only.
        var broken = FailedRule("broken-rule");
        broken.ServicePattern = null!;
        await engine.AddRuleAsync(broken);
        await engine.AddRuleAsync(FailedRule("healthy-rule"));

        // Act
        var act = () => engine.EvaluateServiceAsync(FailedNginx());

        // Assert
        await act.Should().NotThrowAsync();

        var failed = Events(logger, RuleEvaluationFailedId).Should().ContainSingle().Subject;
        failed.Level.Should().Be(LogLevel.Error);
        failed.Message.Should().Contain("broken-rule").And.Contain("nginx.service");

        var incidents = await engine.GetActiveIncidentsAsync();
        incidents.Should().ContainSingle(i => i.Summary.Contains("failed state"));
    }
}
