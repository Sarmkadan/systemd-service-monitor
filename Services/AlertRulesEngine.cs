#nullable enable

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SystemdServiceMonitor.Configuration;
using SystemdServiceMonitor.Dtos;
using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// Thread-safe, in-process implementation of <see cref="IAlertRulesEngine"/>.
/// Evaluates alert rules against <see cref="ServiceStatus"/> snapshots, manages the complete
/// <see cref="AlertIncident"/> lifecycle, and drives multi-level <see cref="EscalationPolicy"/>
/// notification chains with on-call rotation support.
/// </summary>
/// <remarks>
/// Rules and incidents are held in memory.  For multi-instance deployments wire up a
/// persistent backend by implementing <see cref="IAlertRulesEngine"/> against a database
/// repository and replace this registration in <c>AlertExtensions.AddAlertRulesEngine</c>.
/// </remarks>
public sealed class AlertRulesEngine : IAlertRulesEngine
{
    private readonly ILogger<AlertRulesEngine> _logger;
    private readonly IOnCallScheduleService _onCallService;
    private readonly AlertOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _timeProvider;

    private readonly ConcurrentDictionary<Guid, AlertRule> _rules = new();
    private readonly ConcurrentDictionary<Guid, AlertIncident> _incidents = new();

    // Tracks the last time each rule+service pair opened an incident for cooldown enforcement.
    private readonly ConcurrentDictionary<string, DateTime> _cooldownTracker = new();

    // Tracks consecutive matching evaluation counts per rule+service for hysteresis support.
    private readonly ConcurrentDictionary<string, int> _consecutiveHits = new();

    // Constants for notification messages
    private const string InitialNotification = "Initial notification";
    private const string EscalationLevelPrefix = "Escalation level ";
    private const string LogTarget = "log";
    private const string AlertOpenedTemplate = "ALERT OPENED [{Severity}] {RuleName} on {ServiceName} — {Summary} (incident: {IncidentId})";
    private const string AlertNoEscalationPolicyTemplate = "ALERT [{Severity}] {ServiceName}: {Summary} — no escalation policy attached (incident {IncidentId})";
    private const string AlertNotificationTemplate = "ALERT NOTIFICATION [{Severity}] Incident {IncidentId} — {ServiceName}: {Summary}";

    // Constants for condition summary messages
    private const string UnknownReason = "unknown reason";
    private const string NoDetails = "no details";
    private const string ConditionClearedNote = "Condition cleared — auto-resolved by alert engine";
    private const string ServiceFailedSummaryFormat = "Service entered failed state: {0}";
    private const string ServiceInactiveSummary = "Service is inactive (expected running)";
    private const string CpuThresholdSummaryFormat = "CPU usage {0:F1}% exceeds threshold {1}%";
    private const string MemoryThresholdSummaryFormat = "Memory usage {0} MB exceeds threshold {1} MB";
    private const string HealthUnhealthySummaryFormat = "Health check unhealthy: {0}";
    private const string HealthDegradedSummaryFormat = "Health check degraded: {0}";
    private const string UptimeBelowMinimumSummaryFormat = "Uptime {0}s is below minimum {1}s";
    private const string AnyStateChangeSummaryFormat = "Service state observed: {0}/{1}";

    /// <summary>
    /// Event IDs and high-performance log delegates for the rule lifecycle. Event IDs 3001–3004 are reserved
    /// for this engine; 2001–2012 belong to <c>ServiceMonitorLog</c>.
    /// </summary>
    private static class AlertRuleLog
    {
        public static readonly EventId RuleLoaded = new(3001, nameof(RuleLoaded));
        public static readonly EventId RuleMatched = new(3002, nameof(RuleMatched));
        public static readonly EventId RuleSuppressedByCooldown = new(3003, nameof(RuleSuppressedByCooldown));
        public static readonly EventId RuleEvaluationFailed = new(3004, nameof(RuleEvaluationFailed));

        public static readonly Action<ILogger, string, Guid, AlertSeverity, string, Exception?> LogRuleLoaded =
            LoggerMessage.Define<string, Guid, AlertSeverity, string>(
                LogLevel.Information,
                RuleLoaded,
                "Alert rule loaded: {RuleName} ({RuleId}) — severity: {Severity}, pattern: {ServicePattern}");

        public static readonly Action<ILogger, string, Guid, AlertSeverity, string, Exception?> LogRuleMatched =
            LoggerMessage.Define<string, Guid, AlertSeverity, string>(
                LogLevel.Information,
                RuleMatched,
                "Alert rule matched on {ServiceName}: rule {RuleId} [{Severity}] {RuleName}");

        public static readonly Action<ILogger, string, Guid, string, double, Exception?> LogRuleSuppressedByCooldown =
            LoggerMessage.Define<string, Guid, string, double>(
                LogLevel.Debug,
                RuleSuppressedByCooldown,
                "Alert rule suppressed by cooldown on {ServiceName}: rule {RuleId} ({RuleName}), {RemainingSeconds:F0}s remaining");

        public static readonly Action<ILogger, string, Guid, string, Exception?> LogRuleEvaluationFailed =
            LoggerMessage.Define<string, Guid, string>(
                LogLevel.Error,
                RuleEvaluationFailed,
                "Alert rule evaluation failed on {ServiceName}: rule {RuleId} ({RuleName})");
    }

    /// <summary>
    /// Initializes a new instance of <see cref="AlertRulesEngine"/>.
    /// </summary>
    /// <param name="logger"><see cref="ILogger"/> instance.</param>
    /// <param name="onCallService"><see cref="IOnCallScheduleService"/> instance.</param>
    /// <param name="options"><see cref="AlertOptions"/> configuration.</param>
    /// <param name="httpClientFactory">Factory for the named webhook <c>HttpClient</c>.</param>
    /// <param name="timeProvider">
    /// Clock used for cooldowns and incident timestamps. Defaults to <see cref="TimeProvider.System"/>;
    /// tests inject a controllable clock.
    /// </param>
    public AlertRulesEngine(
        ILogger<AlertRulesEngine> logger,
        IOnCallScheduleService onCallService,
        IOptions<AlertOptions> options,
        IHttpClientFactory httpClientFactory,
        TimeProvider? timeProvider = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _onCallService = onCallService ?? throw new ArgumentNullException(nameof(onCallService));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    // -------------------------------------------------------------------------
    // Rule management
    // -------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<IEnumerable<AlertRule>> GetRulesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<AlertRule>>(_rules.Values.OrderBy(r => r.Name).ToList());

    /// <inheritdoc />
    public Task<AlertRule?> GetRuleByIdAsync(Guid ruleId, CancellationToken cancellationToken = default)
        => Task.FromResult(_rules.TryGetValue(ruleId, out var rule) ? rule : null);

    /// <inheritdoc />
    public Task<AlertRule> AddRuleAsync(AlertRule rule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _rules[rule.Id] = rule;
        AlertRuleLog.LogRuleLoaded(_logger, rule.Name, rule.Id, rule.Severity, rule.ServicePattern, null);
        return Task.FromResult(rule);
    }

    /// <inheritdoc />
    public Task<AlertRule?> UpdateRuleAsync(Guid ruleId, UpdateAlertRuleDto dto, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (!_rules.TryGetValue(ruleId, out var rule))
            return Task.FromResult<AlertRule?>(null);

        if (dto.Name is not null) rule.Name = dto.Name;
        if (dto.Description is not null) rule.Description = dto.Description;
        if (dto.ServicePattern is not null) rule.ServicePattern = dto.ServicePattern;
        if (dto.Condition.HasValue) rule.Condition = dto.Condition.Value;
        if (dto.Threshold.HasValue) rule.Threshold = dto.Threshold.Value;
        if (dto.Severity.HasValue) rule.Severity = dto.Severity.Value;
        if (dto.EscalationPolicyId.HasValue) rule.EscalationPolicyId = dto.EscalationPolicyId.Value;
        if (dto.IsEnabled.HasValue) rule.IsEnabled = dto.IsEnabled.Value;
        if (dto.CooldownMinutes.HasValue) rule.CooldownMinutes = dto.CooldownMinutes.Value;
        if (dto.ConsecutiveEvaluationsRequired.HasValue) rule.ConsecutiveEvaluationsRequired = dto.ConsecutiveEvaluationsRequired.Value;
        if (dto.Tags is not null) rule.Tags = dto.Tags;
        rule.UpdatedAt = UtcNow;

        _logger.LogInformation("Alert rule updated: {RuleName} ({RuleId})", rule.Name, ruleId);
        return Task.FromResult<AlertRule?>(rule);
    }

    /// <inheritdoc />
    public Task<bool> RemoveRuleAsync(Guid ruleId, CancellationToken cancellationToken = default)
    {
        var removed = _rules.TryRemove(ruleId, out var rule);
        if (removed)
            _logger.LogInformation("Alert rule removed: {RuleName} ({RuleId})", rule!.Name, ruleId);
        return Task.FromResult(removed);
    }

    // -------------------------------------------------------------------------
    // Evaluation
    // -------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task EvaluateServiceAsync(ServiceStatus status, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);

        if (!_options.Enabled) return;

        // Snapshot the rules so a concurrent add/remove cannot change the set mid-pass.
        foreach (var rule in _rules.Values.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!rule.IsEnabled) continue;

            // A failing rule is logged and skipped so the remaining rules still evaluate for this service.
            try
            {
                await EvaluateRuleAsync(rule, status, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AlertRuleLog.LogRuleEvaluationFailed(_logger, status.UnitName, rule.Id, rule.Name, ex);
            }
        }
    }

    private async Task EvaluateRuleAsync(AlertRule rule, ServiceStatus status, CancellationToken cancellationToken)
    {
        if (!MatchesServicePattern(rule.ServicePattern, status.UnitName)) return;

        var (conditionMet, observedValue, summary) = EvaluateCondition(rule, status);
        var hitKey = $"{rule.Id}:{status.UnitName}";

        if (!conditionMet)
        {
            _consecutiveHits[hitKey] = 0;
            await AutoResolveIncidentsAsync(rule.Id, status.UnitName, cancellationToken);
            return;
        }

        var hits = _consecutiveHits.AddOrUpdate(hitKey, 1, (_, n) => n + 1);
        if (hits < rule.ConsecutiveEvaluationsRequired)
        {
            _logger.LogDebug(
                "Rule {RuleName} matched {Hits}/{Required} consecutive evaluations for {ServiceName}",
                rule.Name, hits, rule.ConsecutiveEvaluationsRequired, status.UnitName);
            return;
        }

        _consecutiveHits[hitKey] = 0;
        AlertRuleLog.LogRuleMatched(_logger, status.UnitName, rule.Id, rule.Severity, rule.Name, null);

        if (_cooldownTracker.TryGetValue(hitKey, out var lastFired))
        {
            var cooldown = TimeSpan.FromMinutes(rule.CooldownMinutes);
            var elapsed = UtcNow - lastFired;
            if (elapsed < cooldown)
            {
                AlertRuleLog.LogRuleSuppressedByCooldown(
                    _logger, status.UnitName, rule.Id, rule.Name, (cooldown - elapsed).TotalSeconds, null);
                return;
            }
        }

        await OpenIncidentAsync(rule, status.UnitName, summary, observedValue, cancellationToken);
        _cooldownTracker[hitKey] = UtcNow;
    }

    // -------------------------------------------------------------------------
    // Incident queries
    // -------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<IEnumerable<AlertIncident>> GetActiveIncidentsAsync(CancellationToken cancellationToken = default)
    {
        var active = _incidents.Values
            .Where(i => i.State is AlertIncidentState.Open or AlertIncidentState.Acknowledged or AlertIncidentState.Escalated)
            .OrderByDescending(i => i.Severity)
            .ThenBy(i => i.CreatedAt)
            .ToList();

        return Task.FromResult<IEnumerable<AlertIncident>>(active);
    }

    /// <inheritdoc />
    public Task<IEnumerable<AlertIncident>> GetIncidentHistoryAsync(
        string? serviceName = null,
        int maxResults = 100,
        CancellationToken cancellationToken = default)
    {
        var query = _incidents.Values.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(serviceName))
            query = query.Where(i => i.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult<IEnumerable<AlertIncident>>(
            query.OrderByDescending(i => i.CreatedAt).Take(maxResults).ToList());
    }

    /// <inheritdoc />
    public Task<AlertIncident?> GetIncidentByIdAsync(Guid incidentId, CancellationToken cancellationToken = default)
        => Task.FromResult(_incidents.TryGetValue(incidentId, out var i) ? i : null);

    // -------------------------------------------------------------------------
    // Incident lifecycle
    // -------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> AcknowledgeIncidentAsync(Guid incidentId, string acknowledgedBy, CancellationToken cancellationToken = default)
    {
        if (!_incidents.TryGetValue(incidentId, out var incident) ||
            incident.State is AlertIncidentState.Resolved or AlertIncidentState.AutoResolved)
            return Task.FromResult(false);

        incident.State = AlertIncidentState.Acknowledged;
        incident.AcknowledgedBy = acknowledgedBy;
        incident.AcknowledgedAt = UtcNow;
        incident.UpdatedAt = UtcNow;

        _logger.LogInformation("Incident {IncidentId} acknowledged by {AcknowledgedBy} (service: {ServiceName})",
            incidentId, acknowledgedBy, incident.ServiceName);

        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> ResolveIncidentAsync(Guid incidentId, string resolvedBy, string notes = "", CancellationToken cancellationToken = default)
    {
        if (!_incidents.TryGetValue(incidentId, out var incident))
            return Task.FromResult(false);

        incident.State = AlertIncidentState.Resolved;
        incident.ResolvedBy = resolvedBy;
        incident.ResolvedAt = UtcNow;
        incident.ResolutionNotes = notes;
        incident.UpdatedAt = UtcNow;

        _logger.LogInformation("Incident {IncidentId} resolved by {ResolvedBy} (service: {ServiceName}): {Notes}",
            incidentId, resolvedBy, incident.ServiceName, notes);

        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> SilenceIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        if (!_incidents.TryGetValue(incidentId, out var incident))
            return Task.FromResult(false);

        incident.State = AlertIncidentState.Silenced;
        incident.UpdatedAt = UtcNow;
        _logger.LogInformation("Incident {IncidentId} silenced (service: {ServiceName})", incidentId, incident.ServiceName);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public async Task EscalateIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        if (!_incidents.TryGetValue(incidentId, out var incident))
        {
            _logger.LogWarning("EscalateIncident called for unknown incident {IncidentId}", incidentId);
            return;
        }

        if (incident.State is AlertIncidentState.Resolved or AlertIncidentState.AutoResolved or AlertIncidentState.Silenced)
            return;

        incident.CurrentEscalationLevel++;
        incident.State = AlertIncidentState.Escalated;
        incident.UpdatedAt = UtcNow;

        _logger.LogWarning(
            "Incident {IncidentId} escalated to level {Level} (service: {ServiceName}, severity: {Severity})",
            incidentId, incident.CurrentEscalationLevel, incident.ServiceName, incident.Severity);

        if (!_rules.TryGetValue(incident.AlertRuleId, out var rule))
            return;

        await NotifyEscalationAsync(incident, rule, incident.CurrentEscalationLevel, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // Summary
    // -------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<AlertSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var now = UtcNow;
        var allIncidents = _incidents.Values.ToList();

        return Task.FromResult(new AlertSummaryDto(
            TotalRules: _rules.Count,
            EnabledRules: _rules.Values.Count(r => r.IsEnabled),
            OpenIncidents: allIncidents.Count(i => i.State is AlertIncidentState.Open or AlertIncidentState.Escalated),
            CriticalIncidents: allIncidents.Count(i =>
                i.Severity == AlertSeverity.Critical &&
                i.State is AlertIncidentState.Open or AlertIncidentState.Escalated),
            AcknowledgedIncidents: allIncidents.Count(i => i.State == AlertIncidentState.Acknowledged),
            ResolvedLast24Hours: allIncidents.Count(i => i.ResolvedAt.HasValue && now - i.ResolvedAt.Value < TimeSpan.FromHours(24)),
            AsOf: now
        ));
    }

    // -------------------------------------------------------------------------
    // Private helpers
    // -------------------------------------------------------------------------

    private async Task OpenIncidentAsync(
        AlertRule rule,
        string serviceName,
        string summary,
        decimal? observedValue,
        CancellationToken cancellationToken)
    {
        var incident = new AlertIncident
        {
            AlertRuleId = rule.Id,
            ServiceName = serviceName,
            TriggerCondition = rule.Condition,
            Severity = rule.Severity,
            Summary = summary,
            ObservedValue = observedValue,
            CreatedAt = UtcNow
        };

        _incidents[incident.Id] = incident;

        _logger.LogWarning(
            AlertOpenedTemplate,
            rule.Severity, rule.Name, serviceName, summary, incident.Id);

        await NotifyEscalationAsync(incident, rule, 0, cancellationToken);
    }

    private async Task AutoResolveIncidentsAsync(Guid ruleId, string serviceName, CancellationToken cancellationToken)
    {
        if (!_options.AutoResolveOnConditionCleared) return;

        var toResolve = _incidents.Values
            .Where(i =>
                i.AlertRuleId == ruleId &&
                i.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase) &&
                i.State is AlertIncidentState.Open or AlertIncidentState.Escalated)
            .ToList();

        foreach (var incident in toResolve)
        {
            incident.State = AlertIncidentState.AutoResolved;
            incident.ResolvedAt = UtcNow;
            incident.ResolutionNotes = ConditionClearedNote;
            incident.UpdatedAt = UtcNow;

            _logger.LogInformation(
                "Incident {IncidentId} auto-resolved: condition cleared for {ServiceName}",
                incident.Id, serviceName);
        }

        await Task.CompletedTask;
    }

    private async Task NotifyEscalationAsync(
        AlertIncident incident,
        AlertRule rule,
        int levelIndex,
        CancellationToken cancellationToken)
    {
        var historyEntry = new EscalationHistory
        {
            LevelReached = levelIndex,
            LevelName = levelIndex == 0 ? InitialNotification : $"{EscalationLevelPrefix}{levelIndex}",
            OccurredAt = UtcNow
        };

        // Resolve the on-call responder if an escalation policy is attached.
        // A full persistent implementation would load the EscalationPolicy by rule.EscalationPolicyId
        // and resolve each EscalationLevel's OnCallScheduleId through IOnCallScheduleService.
        // The architecture is intentionally open for that extension without interface changes.
        if (rule.EscalationPolicyId is not null)
        {
            var channel = NotificationChannel.Log;
            var target = LogTarget;

            try
            {
                await DeliverNotificationAsync(channel, target, incident, cancellationToken);
                historyEntry.Channel = channel;
                historyEntry.NotificationTarget = target;
                historyEntry.NotificationDelivered = true;
            }
            catch (Exception ex)
            {
                historyEntry.NotificationDelivered = false;
                historyEntry.DeliveryError = ex.Message;
                _logger.LogError(ex, "Failed to deliver escalation notification for incident {IncidentId}", incident.Id);
            }
        }
        else
        {
            historyEntry.Channel = NotificationChannel.Log;
            historyEntry.NotificationTarget = LogTarget;
            historyEntry.NotificationDelivered = true;
            _logger.LogWarning(
                AlertNoEscalationPolicyTemplate,
                incident.Severity, incident.ServiceName, incident.Summary, incident.Id);
        }

        incident.EscalationHistory.Add(historyEntry);
        incident.UpdatedAt = UtcNow;
    }

    private async Task DeliverNotificationAsync(
        NotificationChannel channel,
        string target,
        AlertIncident incident,
        CancellationToken cancellationToken)
    {
        switch (channel)
        {
            case NotificationChannel.Webhook:
                await DeliverWebhookAsync(target, incident, cancellationToken);
                break;

            case NotificationChannel.Log:
            default:
                _logger.LogWarning(
                    AlertNotificationTemplate,
                    incident.Severity, incident.Id, incident.ServiceName, incident.Summary);
                break;
        }
    }

    private async Task DeliverWebhookAsync(string webhookUrl, AlertIncident incident, CancellationToken cancellationToken)
    {
        var payload = new
        {
            incidentId = incident.Id,
            severity = incident.Severity.ToString(),
            serviceName = incident.ServiceName,
            summary = incident.Summary,
            observedValue = incident.ObservedValue,
            createdAt = incident.CreatedAt,
            escalationLevel = incident.CurrentEscalationLevel
        };

        var json = JsonSerializer.Serialize(payload);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var client = _httpClientFactory.CreateClient(nameof(AlertRulesEngine));
        var response = await client.PostAsync(webhookUrl, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static bool MatchesServicePattern(string pattern, string serviceName)
    {
        if (pattern == "*") return true;

        if (pattern.EndsWith('*'))
            return serviceName.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase);

        return serviceName.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }

    private static (bool ConditionMet, decimal? ObservedValue, string Summary) EvaluateCondition(
        AlertRule rule, ServiceStatus status) => rule.Condition switch
    {
        AlertCondition.ServiceFailed =>
            (status.HasFailed || status.State == ServiceState.Failed,
             null,
             $"Service entered failed state: {(string.IsNullOrEmpty(status.FailureReason) ? UnknownReason : status.FailureReason)}"),

        AlertCondition.ServiceInactive =>
            (!status.IsRunning && status.State == ServiceState.Inactive,
             null,
             ServiceInactiveSummary),

        AlertCondition.CpuThresholdExceeded =>
            (status.CpuUsagePercent > rule.Threshold,
             status.CpuUsagePercent,
             string.Format(CpuThresholdSummaryFormat, status.CpuUsagePercent, rule.Threshold)),

        AlertCondition.MemoryThresholdExceeded =>
            (status.MemoryUsageMb > (long)rule.Threshold,
             status.MemoryUsageMb,
             string.Format(MemoryThresholdSummaryFormat, status.MemoryUsageMb, rule.Threshold)),

        AlertCondition.HealthCheckUnhealthy =>
            (status.HealthStatus == HealthStatus.Unhealthy,
             null,
             $"Health check unhealthy: {(string.IsNullOrEmpty(status.HealthMessage) ? NoDetails : status.HealthMessage)}"),

        AlertCondition.HealthCheckDegraded =>
            (status.HealthStatus >= HealthStatus.Degraded,
             null,
             $"Health check degraded: {(string.IsNullOrEmpty(status.HealthMessage) ? NoDetails : status.HealthMessage)}"),

        AlertCondition.UptimeBelowMinimum =>
            (status.IsRunning && status.UptimeSeconds < (long)rule.Threshold,
             status.UptimeSeconds,
             string.Format(UptimeBelowMinimumSummaryFormat, status.UptimeSeconds, rule.Threshold)),

        AlertCondition.AnyStateChange =>
            (true, null, string.Format(AnyStateChangeSummaryFormat, status.State, status.SubState)),

        _ => (false, null, string.Empty)
    };
}

// =============================================================================

/// <summary>
/// Thread-safe, in-memory implementation of <see cref="IOnCallScheduleService"/>.
/// Resolves the active on-call responder for a schedule at any given UTC moment,
/// giving priority to override entries over regular rotation shifts.
/// </summary>
/// <remarks>
/// Replace this with a persistent repository-backed implementation for production
/// environments where schedule data must survive process restarts.
/// </remarks>
public sealed class InMemoryOnCallScheduleService : IOnCallScheduleService
{
    private readonly ILogger<InMemoryOnCallScheduleService> _logger;
    private readonly ConcurrentDictionary<Guid, OnCallSchedule> _schedules = new();

    /// <summary>
    /// Initializes a new instance of <see cref="InMemoryOnCallScheduleService"/>.
    /// </summary>
    public InMemoryOnCallScheduleService(ILogger<InMemoryOnCallScheduleService> logger)
        => _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public Task<IEnumerable<OnCallSchedule>> GetSchedulesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<OnCallSchedule>>(_schedules.Values.OrderBy(s => s.Name).ToList());

    /// <inheritdoc />
    public Task<OnCallSchedule?> GetScheduleByIdAsync(Guid scheduleId, CancellationToken cancellationToken = default)
        => Task.FromResult(_schedules.TryGetValue(scheduleId, out var s) ? s : null);

    /// <inheritdoc />
    public Task<OnCallSchedule> CreateScheduleAsync(OnCallSchedule schedule, CancellationToken cancellationToken = default)
    {
        _schedules[schedule.Id] = schedule;
        _logger.LogInformation("On-call schedule created: {ScheduleName} ({ScheduleId})", schedule.Name, schedule.Id);
        return Task.FromResult(schedule);
    }

    /// <inheritdoc />
    public Task<OnCallSchedule?> UpdateScheduleAsync(OnCallSchedule schedule, CancellationToken cancellationToken = default)
    {
        if (!_schedules.ContainsKey(schedule.Id))
            return Task.FromResult<OnCallSchedule?>(null);

        _schedules[schedule.Id] = schedule;
        _logger.LogInformation("On-call schedule updated: {ScheduleName} ({ScheduleId})", schedule.Name, schedule.Id);
        return Task.FromResult<OnCallSchedule?>(schedule);
    }

    /// <inheritdoc />
    public Task<bool> DeleteScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var removed = _schedules.TryRemove(scheduleId, out var schedule);
        if (removed)
            _logger.LogInformation("On-call schedule deleted: {ScheduleName} ({ScheduleId})", schedule!.Name, scheduleId);
        return Task.FromResult(removed);
    }

    /// <inheritdoc />
    public Task<OnCallEntry?> GetCurrentOnCallAsync(
        Guid scheduleId,
        DateTime? atUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = atUtc ?? DateTime.UtcNow;

        if (!_schedules.TryGetValue(scheduleId, out var schedule))
            return Task.FromResult<OnCallEntry?>(null);

        // Override entries take priority; then fall back to the most recently started regular shift.
        var active = schedule.Entries
            .Where(e => e.ShiftStart <= now && e.ShiftEnd > now)
            .OrderByDescending(e => e.IsOverride)
            .ThenByDescending(e => e.ShiftStart)
            .FirstOrDefault();

        return Task.FromResult(active);
    }

    /// <inheritdoc />
    public Task<OnCallEntry> AddOverrideAsync(
        Guid scheduleId,
        OnCallEntry overrideEntry,
        CancellationToken cancellationToken = default)
    {
        if (!_schedules.TryGetValue(scheduleId, out var schedule))
            throw new InvalidOperationException($"On-call schedule {scheduleId} not found.");

        overrideEntry.IsOverride = true;
        schedule.Entries.Add(overrideEntry);

        _logger.LogInformation(
            "On-call override added to schedule {ScheduleId}: {ResponderName} [{ShiftStart} – {ShiftEnd}]",
            scheduleId, overrideEntry.ResponderName, overrideEntry.ShiftStart, overrideEntry.ShiftEnd);

        return Task.FromResult(overrideEntry);
    }
}
