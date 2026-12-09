#nullable enable

using Microsoft.Extensions.Logging;
using SystemdServiceMonitor.Enums;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// Compile-time generated log methods for <see cref="ServiceMonitorService"/>. Templates use named placeholders
/// and no string interpolation, and the generator avoids boxing and per-call allocations on the polling path.
/// </summary>
internal static partial class ServiceMonitorLog
{
    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Started monitoring service: {ServiceName} (interval: {IntervalMs}ms)")]
    public static partial void MonitoringStarted(ILogger logger, string serviceName, int intervalMs);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "Service is already being monitored: {ServiceName}")]
    public static partial void MonitoringAlreadyActive(ILogger logger, string serviceName);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Information,
        Message = "Stopped monitoring service: {ServiceName}")]
    public static partial void MonitoringStopped(ILogger logger, string serviceName);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Warning,
        Message = "Attempted to stop monitoring for unknown service: {ServiceName}")]
    public static partial void MonitoringStopIgnored(ILogger logger, string serviceName);

    [LoggerMessage(EventId = 2005, Level = LogLevel.Debug,
        Message = "Monitoring task started for {ServiceName} at {StartTimeUtc}")]
    public static partial void MonitoringTaskStarted(ILogger logger, string serviceName, DateTime startTimeUtc);

    [LoggerMessage(EventId = 2006, Level = LogLevel.Debug,
        Message = "Poll cycle {Cycle} for {ServiceName} completed in {ElapsedMs}ms")]
    public static partial void PollCycleCompleted(ILogger logger, long cycle, string serviceName, double elapsedMs);

    [LoggerMessage(EventId = 2007, Level = LogLevel.Information,
        Message = "Service {ServiceName} state changed from {PreviousState} to {CurrentState} (sub-state: {SubState})")]
    public static partial void ServiceStateChanged(ILogger logger, string serviceName, ServiceState previousState, ServiceState currentState, ServiceSubState subState);

    [LoggerMessage(EventId = 2008, Level = LogLevel.Information,
        Message = "Monitoring task cancelled for service: {ServiceName}")]
    public static partial void MonitoringTaskCancelled(ILogger logger, string serviceName);

    [LoggerMessage(EventId = 2009, Level = LogLevel.Error,
        Message = "Error during monitoring of {ServiceName}")]
    public static partial void MonitoringCycleFailed(ILogger logger, Exception exception, string serviceName);

    [LoggerMessage(EventId = 2010, Level = LogLevel.Information,
        Message = "Monitoring task completed for service: {ServiceName} (duration: {DurationMs}ms)")]
    public static partial void MonitoringTaskCompleted(ILogger logger, string serviceName, double durationMs);

    [LoggerMessage(EventId = 2011, Level = LogLevel.Debug,
        Message = "Retrieved status for service {UnitName}: State={State}, SubState={SubState}")]
    public static partial void ServiceStatusRetrieved(ILogger logger, string unitName, ServiceState state, ServiceSubState subState);

    [LoggerMessage(EventId = 2012, Level = LogLevel.Warning,
        Message = "Service not found when retrieving status: {UnitName}")]
    public static partial void ServiceStatusNotFound(ILogger logger, string unitName);
}
