# AlertRuleBuilder

Fluent builder that produces `AlertRule` objects for `IAlertRulesEngine.AddRuleAsync`.

**Namespace:** `SystemdServiceMonitor.Models`

## Example

```csharp
var rule = new AlertRuleBuilder()
    .ForService("nginx")
    .WhenState(AlertCondition.CpuThresholdExceeded)
    .WithThreshold(90)
    .WithSeverity(AlertSeverity.High)
    .Cooldown(TimeSpan.FromMinutes(10))
    .Build();

await engine.AddRuleAsync(rule);
```

## Methods

| Method | Required | Default | Notes |
|--------|----------|---------|-------|
| `ForService(string)` | yes | — | Unit name or trailing-wildcard pattern (`app-*`, `*`). No inner whitespace. |
| `WhenState(AlertCondition)` | yes | — | Sets `Condition`. |
| `WithThreshold(decimal)` | for CPU, memory, restart-count, uptime conditions | `0` | Must be > 0 for those conditions. |
| `WithSeverity(AlertSeverity)` | no | `Medium` | |
| `Named(string)` | no | `"{pattern} {condition}"` | Must not be blank when set. |
| `WithDescription(string)` | no | empty | |
| `Cooldown(TimeSpan)` | no | 15 min | Whole minutes, 0–1440. |
| `RequireConsecutiveEvaluations(int)` | no | 1 | 1–100. |
| `WithEscalationPolicy(Guid)` | no | none | Without a policy, notifications are log-only. |
| `WithTags(params string[])` | no | none | Appends across calls; no blank entries. |
| `Disabled()` | no | enabled | Rule is skipped by the engine until enabled. |
| `Build()` | — | — | Returns a new `AlertRule` with a fresh `Id`. |

## Errors

`Build()` throws `InvalidOperationException` listing every problem at once when a required field is missing or a value is out of range. Setters only record values and throw `ArgumentNullException` for null arguments.

## Related

- [AlertRule](AlertRule.md)
- [AlertRulesEngine](AlertRulesEngine.md)
