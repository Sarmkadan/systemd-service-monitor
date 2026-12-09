#nullable enable

using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;
using SystemdServiceMonitor.Services;

namespace SystemdServiceMonitor.Benchmarks;

/// <summary>
/// Measures <see cref="AlertRulesEngine.EvaluateServiceAsync"/> over a batch of service states
/// while the engine holds 10, 100 or 1000 alert rules.
/// </summary>
/// <remarks>
/// The rules are built so that no incident opens during measurement: every condition is
/// evaluated against healthy snapshots, and the cooldown is longer than the benchmark run.
/// The steady-state cost is therefore rule matching, condition evaluation and cooldown checks,
/// without incident allocation or notification I/O.
/// </remarks>
[MemoryDiagnoser]
public class AlertRulesEngineBenchmarks
{
    /// <summary>Number of service snapshots evaluated per benchmark invocation.</summary>
    private const int StateCount = 100;

    private static readonly AlertCondition[] Conditions =
    [
        AlertCondition.ServiceFailed,
        AlertCondition.ServiceInactive,
        AlertCondition.CpuThresholdExceeded,
        AlertCondition.MemoryThresholdExceeded,
        AlertCondition.HealthCheckUnhealthy,
        AlertCondition.HealthCheckDegraded,
        AlertCondition.UptimeBelowMinimum,
    ];

    private AlertRulesEngine _engine = null!;
    private ServiceStatus[] _states = null!;

    /// <summary>Number of alert rules loaded into the engine.</summary>
    [Params(10, 100, 1000)]
    public int RuleCount { get; set; }

    /// <summary>
    /// Creates a fresh engine with <see cref="RuleCount"/> rules and <see cref="StateCount"/>
    /// healthy service snapshots, and warms up the cooldown and consecutive-hit trackers.
    /// </summary>
    [GlobalSetup]
    public async Task Setup()
    {
        _engine = new AlertRulesEngine(
            NullLogger<AlertRulesEngine>.Instance,
            new InMemoryOnCallScheduleService(NullLogger<InMemoryOnCallScheduleService>.Instance),
            Options.Create(new AlertOptions()),
            new NoopHttpClientFactory(),
            TimeProvider.System);

        for (int i = 0; i < RuleCount; i++)
        {
            // Every 10th rule is a wildcard that matches all snapshots; the rest match one unit each.
            var pattern = i % 10 == 0 ? "svc-*" : $"svc-{i % StateCount:D3}.service";

            await _engine.AddRuleAsync(new AlertRule
            {
                Name = $"rule-{i}",
                ServicePattern = pattern,
                Condition = Conditions[i % Conditions.Length],
                Threshold = (i % Conditions.Length) switch
                {
                    2 => 90m,    // CPU threshold, above every generated CPU value
                    3 => 4096m,  // memory threshold, above every generated memory value
                    _ => 0m,
                },
                CooldownMinutes = 60,
            });
        }

        _states = new ServiceStatus[StateCount];
        for (int j = 0; j < StateCount; j++)
        {
            _states[j] = new ServiceStatus
            {
                UnitName = $"svc-{j:D3}.service",
                State = ServiceState.Active,
                SubState = ServiceSubState.Running,
                IsEnabled = true,
                IsRunning = true,
                ProcessId = 1000 + j,
                CpuUsagePercent = (j * 7) % 60,
                MemoryUsageMb = 128 + j * 16,
                UptimeSeconds = 3600,
                HealthStatus = HealthStatus.Healthy,
            };
        }

        // Warm-up pass: the first evaluation may open incidents; the benchmark measures steady state.
        await EvaluateBatchAsync();
    }

    /// <summary>
    /// Evaluates every service snapshot against the engine's rule set once.
    /// </summary>
    [Benchmark]
    public Task EvaluateBatch() => EvaluateBatchAsync();

    private async Task EvaluateBatchAsync()
    {
        foreach (var state in _states)
        {
            await _engine.EvaluateServiceAsync(state);
        }
    }

    /// <summary>
    /// Minimal <see cref="IHttpClientFactory"/> for benchmarks. No webhook escalation is configured,
    /// so no HTTP request is ever issued.
    /// </summary>
    private sealed class NoopHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
