#nullable enable

namespace SystemdServiceMonitor.Models;

/// <summary>
/// Fluent builder for <see cref="AlertRule"/> instances consumed by the alert rules engine.
/// </summary>
/// <remarks>
/// <para>
/// Example:
/// <code>
/// var rule = new AlertRuleBuilder()
///     .ForService("nginx")
///     .WhenState(AlertCondition.ServiceFailed)
///     .WithSeverity(AlertSeverity.Critical)
///     .Cooldown(TimeSpan.FromMinutes(10))
///     .Build();
/// </code>
/// </para>
/// <para>
/// Setters only record values; all validation happens in <see cref="Build"/>, which reports
/// every problem at once. When <see cref="Named"/> is not called, the rule name is derived
/// from the service pattern and condition (for example <c>nginx ServiceFailed</c>).
/// </para>
/// </remarks>
public sealed class AlertRuleBuilder
{
    private const int MaxCooldownMinutes = 1440;
    private const int MaxConsecutiveEvaluations = 100;

    private string? _name;
    private string? _description;
    private string? _servicePattern;
    private AlertCondition? _condition;
    private decimal? _threshold;
    private AlertSeverity _severity = AlertSeverity.Medium;
    private Guid? _escalationPolicyId;
    private bool _isEnabled = true;
    private TimeSpan? _cooldown;
    private int? _consecutiveEvaluationsRequired;
    private readonly List<string> _tags = [];

    /// <summary>
    /// Sets the service unit name or glob pattern the rule applies to (for example <c>nginx</c> or <c>app-*</c>).
    /// Required.
    /// </summary>
    /// <param name="servicePattern">A unit name or trailing-wildcard pattern.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="servicePattern"/> is <c>null</c>.</exception>
    public AlertRuleBuilder ForService(string servicePattern)
    {
        ArgumentNullException.ThrowIfNull(servicePattern);
        _servicePattern = servicePattern;
        return this;
    }

    /// <summary>
    /// Sets the condition that opens an incident. Required.
    /// </summary>
    /// <param name="condition">The condition to evaluate against each service snapshot.</param>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder WhenState(AlertCondition condition)
    {
        _condition = condition;
        return this;
    }

    /// <summary>
    /// Sets the numeric threshold. Required for <see cref="AlertCondition.CpuThresholdExceeded"/>,
    /// <see cref="AlertCondition.MemoryThresholdExceeded"/>, <see cref="AlertCondition.RestartCountExceeded"/>
    /// and <see cref="AlertCondition.UptimeBelowMinimum"/>; ignored by state-based conditions.
    /// </summary>
    /// <param name="threshold">The threshold value; must be greater than zero for quantitative conditions.</param>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder WithThreshold(decimal threshold)
    {
        _threshold = threshold;
        return this;
    }

    /// <summary>
    /// Sets the severity applied to incidents opened by the rule. Defaults to <see cref="AlertSeverity.Medium"/>.
    /// </summary>
    /// <param name="severity">The severity level.</param>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder WithSeverity(AlertSeverity severity)
    {
        _severity = severity;
        return this;
    }

    /// <summary>
    /// Sets the display name of the rule. Optional; derived from pattern and condition when omitted.
    /// </summary>
    /// <param name="name">The rule name. Must not be empty or whitespace when provided.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <c>null</c>.</exception>
    public AlertRuleBuilder Named(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        _name = name;
        return this;
    }

    /// <summary>
    /// Sets an optional free-text description of the rule's purpose.
    /// </summary>
    /// <param name="description">The description.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is <c>null</c>.</exception>
    public AlertRuleBuilder WithDescription(string description)
    {
        ArgumentNullException.ThrowIfNull(description);
        _description = description;
        return this;
    }

    /// <summary>
    /// Sets the minimum time between incidents opened by this rule for the same service.
    /// Defaults to 15 minutes. Must be a whole number of minutes between zero and 24 hours.
    /// </summary>
    /// <param name="cooldown">The cooldown period.</param>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder Cooldown(TimeSpan cooldown)
    {
        _cooldown = cooldown;
        return this;
    }

    /// <summary>
    /// Sets how many consecutive matching evaluations are required before an incident opens.
    /// Defaults to 1. Must be between 1 and 100.
    /// </summary>
    /// <param name="count">The number of consecutive evaluations.</param>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder RequireConsecutiveEvaluations(int count)
    {
        _consecutiveEvaluationsRequired = count;
        return this;
    }

    /// <summary>
    /// Attaches an escalation policy to the rule. Without one, notifications are log-only.
    /// </summary>
    /// <param name="escalationPolicyId">The identifier of the escalation policy.</param>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder WithEscalationPolicy(Guid escalationPolicyId)
    {
        _escalationPolicyId = escalationPolicyId;
        return this;
    }

    /// <summary>
    /// Adds tags used for grouping and filtering rules. Tags are appended across calls.
    /// </summary>
    /// <param name="tags">Tags to add. None may be empty or whitespace.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tags"/> is <c>null</c>.</exception>
    public AlertRuleBuilder WithTags(params string[] tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        _tags.AddRange(tags);
        return this;
    }

    /// <summary>
    /// Creates the rule disabled, so the engine skips it until it is enabled.
    /// </summary>
    /// <returns>This builder, for chaining.</returns>
    public AlertRuleBuilder Disabled()
    {
        _isEnabled = false;
        return this;
    }

    /// <summary>
    /// Validates the collected values and creates the <see cref="AlertRule"/>.
    /// </summary>
    /// <returns>A new, fully populated <see cref="AlertRule"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when required fields are missing or any value is out of range. The message lists every problem.
    /// </exception>
    public AlertRule Build()
    {
        var errors = Validate();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"AlertRule is invalid. Problems:\n- {string.Join("\n- ", errors)}");
        }

        var servicePattern = _servicePattern!.Trim();
        var condition = _condition!.Value;
        var name = _name ?? $"{servicePattern} {condition}";

        var rule = new AlertRule
        {
            Name = name.Trim(),
            ServicePattern = servicePattern,
            Description = _description ?? string.Empty,
            Condition = condition,
            Threshold = _threshold ?? 0m,
            Severity = _severity,
            EscalationPolicyId = _escalationPolicyId,
            IsEnabled = _isEnabled,
            CooldownMinutes = _cooldown is { } cooldown ? (int)cooldown.TotalMinutes : 15,
            ConsecutiveEvaluationsRequired = _consecutiveEvaluationsRequired ?? 1,
            Tags = [.. _tags],
        };

        return rule;
    }

    private List<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(_servicePattern))
        {
            errors.Add("ServicePattern is required; call ForService(...).");
        }
        else if (_servicePattern.Any(c => char.IsWhiteSpace(c)))
        {
            errors.Add("ServicePattern cannot contain whitespace.");
        }

        if (_condition is null)
        {
            errors.Add("Condition is required; call WhenState(...).");
        }
        else if (!Enum.IsDefined(_condition.Value))
        {
            errors.Add($"Condition '{_condition.Value}' is not a valid AlertCondition.");
        }
        else if (RequiresThreshold(_condition.Value))
        {
            if (_threshold is null)
            {
                errors.Add($"Threshold is required for condition {_condition.Value}; call WithThreshold(...).");
            }
            else if (_threshold <= 0m)
            {
                errors.Add($"Threshold must be greater than 0 for condition {_condition.Value}.");
            }
        }

        if (!Enum.IsDefined(_severity))
        {
            errors.Add("Severity must be a valid AlertSeverity value.");
        }

        if (_name is not null && string.IsNullOrWhiteSpace(_name))
        {
            errors.Add("Name cannot be empty or whitespace.");
        }

        if (_cooldown is { } cooldown)
        {
            if (cooldown < TimeSpan.Zero)
            {
                errors.Add("Cooldown cannot be negative.");
            }
            else if (cooldown.Ticks % TimeSpan.TicksPerMinute != 0)
            {
                errors.Add("Cooldown must be a whole number of minutes.");
            }
            else if (cooldown > TimeSpan.FromMinutes(MaxCooldownMinutes))
            {
                errors.Add($"Cooldown cannot exceed {MaxCooldownMinutes} minutes (24 hours).");
            }
        }

        if (_consecutiveEvaluationsRequired is { } count &&
            (count < 1 || count > MaxConsecutiveEvaluations))
        {
            errors.Add($"ConsecutiveEvaluationsRequired must be between 1 and {MaxConsecutiveEvaluations}.");
        }

        if (_tags.Any(string.IsNullOrWhiteSpace))
        {
            errors.Add("Tags cannot contain null, empty, or whitespace entries.");
        }

        return errors;
    }

    private static bool RequiresThreshold(AlertCondition condition) => condition is
        AlertCondition.CpuThresholdExceeded or
        AlertCondition.MemoryThresholdExceeded or
        AlertCondition.RestartCountExceeded or
        AlertCondition.UptimeBelowMinimum;
}
