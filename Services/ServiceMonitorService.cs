#nullable enable

using Microsoft.Extensions.Logging;
using SystemdServiceMonitor.Data.Repositories;
using SystemdServiceMonitor.Enums;
using SystemdServiceMonitor.Models;
using SystemdServiceMonitor.Integration;
using Tmds.DBus;
using System.Diagnostics;
using System.Linq;

namespace SystemdServiceMonitor.Services;

/// <summary>
/// Implementation of systemd service monitoring.
/// </summary>
public class ServiceMonitorService : IServiceMonitorService
{
    private readonly ILogger<ServiceMonitorService> _logger;
    private readonly ISystemdConnectionService _connectionService;
    private readonly IServiceRepository _serviceRepository;
    private readonly ISystemdUnitClient? _unitClient;
    private readonly Dictionary<string, CancellationTokenSource> _monitoringTokens = [];
    private readonly SemaphoreSlim _monitoringLock = new(1, 1);

    /// <param name="logger">The logger.</param>
    /// <param name="connectionService">The systemd D-Bus connection service.</param>
    /// <param name="serviceRepository">The repository that holds service records.</param>
    /// <param name="unitClient">
    /// Optional systemd D-Bus client. When null, refresh talks to systemd over the connection managed by
    /// <paramref name="connectionService"/>; tests inject a fake here.
    /// </param>
    public ServiceMonitorService(
        ILogger<ServiceMonitorService> logger,
        ISystemdConnectionService connectionService,
        IServiceRepository serviceRepository,
        ISystemdUnitClient? unitClient = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(connectionService);
        ArgumentNullException.ThrowIfNull(serviceRepository);

        _logger = logger;
        _connectionService = connectionService;
        _serviceRepository = serviceRepository;
        _unitClient = unitClient;
    }

    private async Task<IReadOnlyList<ServiceInfo>> FetchAsync(string operationName, Func<CancellationToken, Task<IEnumerable<ServiceInfo>>> fetch, CancellationToken ct)
    {
        _logger.LogDebug("Entering {OperationName}", operationName);
        try
        {
            var result = await fetch(ct);
            var list = result.ToList();
            _logger.LogInformation("Retrieved {Count} {OperationName}", list.Count, operationName);
            return list;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve {OperationName}", operationName);
            throw;
        }
    }

    public async Task<IEnumerable<ServiceInfo>> GetAllServicesAsync(CancellationToken ct = default)
    {
        return await FetchAsync(nameof(GetAllServicesAsync), ct => _serviceRepository.GetAllAsync(ct), ct);
    }

    public async Task<ServiceInfo?> GetServiceByNameAsync(string unitName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitName);

        _logger.LogDebug("Entering GetServiceByNameAsync for {UnitName}", unitName);
        try
        {
            var service = await _serviceRepository.GetByUnitNameAsync(unitName, ct);
            if (service is null)
            {
                _logger.LogWarning("Service not found: {ServiceName}", unitName);
            }
            else
            {
                _logger.LogInformation("Service found: {ServiceName}", unitName);
            }
            return service;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve service: {ServiceName}", unitName);
            throw;
        }
    }

    public async Task<IEnumerable<ServiceInfo>> GetActiveServicesAsync(CancellationToken ct = default)
    {
        return await FetchAsync(nameof(GetActiveServicesAsync), ct => _serviceRepository.GetActiveServicesAsync(ct), ct);
    }

    public async Task<IEnumerable<ServiceInfo>> GetFailedServicesAsync(CancellationToken ct = default)
    {
        return await FetchAsync(nameof(GetFailedServicesAsync), ct => _serviceRepository.GetFailedServicesAsync(ct), ct);
    }

    public async Task RefreshServiceListAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Refreshing service list from systemd");

        var unitClient = _unitClient ?? await CreateDBusUnitClientAsync(ct);

        _logger.LogDebug("Establishing D-Bus connection for service list refresh");

        var units = await unitClient.ListUnitsAsync(ct);
        var serviceInfos = new List<ServiceInfo>();

        foreach (var unit in units)
        {
            if (!unit.Name.EndsWith(".service")) continue; // Only interested in services

            var serviceInfo = new ServiceInfo
            {
                UnitName = unit.Name,
                Description = unit.Description,
                LoadState = Enum.TryParse<ServiceLoadState>(unit.LoadState, true, out var loadState) ? loadState : ServiceLoadState.Unknown,
                State = Enum.TryParse<ServiceState>(unit.ActiveState, true, out var activeState) ? activeState : ServiceState.Unknown,
                SubState = Enum.TryParse<ServiceSubState>(unit.SubState, true, out var subState) ? subState : ServiceSubState.Unknown,
            };

            try
            {
                var unitProperties = await unitClient.GetUnitPropertiesAsync(unit.Name, ct);

                if (unitProperties.TryGetValue("MainPID", out object? mainPidVal) && mainPidVal is uint pidUint)
                    serviceInfo.MainProcessId = (int)pidUint;

                if (unitProperties.TryGetValue("NRestarts", out object? nRestartsVal) && nRestartsVal is uint restartsUint)
                    serviceInfo.RestartCount = (int)restartsUint;

                if (unitProperties.TryGetValue("ActiveEnterTimestamp", out object? tsVal) && tsVal is ulong tsMicro)
                {
                    var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                    var activeAt = epoch.AddTicks((long)tsMicro * 10);
                    serviceInfo.UptimeSeconds = (long)(DateTime.UtcNow - activeAt).TotalSeconds;
                }

                if (unitProperties.TryGetValue("MemoryCurrentBytes", out object? memVal) && memVal is ulong memBytes)
                    serviceInfo.MemoryUsageMb = (long)(memBytes / (1024.0 * 1024.0));

                serviceInfos.Add(serviceInfo);
                _logger.LogDebug("Processed unit {UnitName}", unit.Name);
            }
            catch (Exception unitEx)
            {
                _logger.LogWarning(unitEx, "Failed to get properties for unit {UnitName}. Skipping detailed info.", unit.Name);
            }
        }

        foreach (var service in serviceInfos)
        {
            await _serviceRepository.UpdateAsync(service, ct);
        }

        _logger.LogInformation("Service list refresh completed. Found {ServiceCount} services.", serviceInfos.Count);
        _logger.LogDebug("Updated {ServiceCount} service records in repository", serviceInfos.Count);
    }

    private async Task<ISystemdUnitClient> CreateDBusUnitClientAsync(CancellationToken ct)
    {
        if (!_connectionService.IsConnected)
        {
            _logger.LogWarning("D-Bus connection not established, attempting to connect.");
            await _connectionService.ConnectAsync(ct);
        }

        return new DBusSystemdUnitClient(_connectionService.DBusConnectionManager);
    }

    public async Task<ServiceStatus?> GetServiceStatusAsync(string unitName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitName);

        _logger.LogDebug("Entering GetServiceStatusAsync for {UnitName}", unitName);
        var service = await _serviceRepository.GetByUnitNameAsync(unitName, ct);
        if (service is null)
        {
            ServiceMonitorLog.ServiceStatusNotFound(_logger, unitName);
            return null;
        }

        var status = new ServiceStatus
        {
            ServiceInfoId = service.Id,
            UnitName = service.UnitName,
            State = service.State,
            SubState = service.SubState,
            IsEnabled = service.AutoStart,
            IsRunning = service.State == ServiceState.Active,
            ProcessId = service.MainProcessId,
            CpuUsagePercent = (decimal)service.CpuUsagePercent,
            MemoryUsageMb = service.MemoryUsageMb,
            HasFailed = service.State == ServiceState.Failed,
            FailureReason = service.Result,
            UptimeSeconds = service.UptimeSeconds,
            HealthStatus = HealthStatus.Healthy
        };

        ServiceMonitorLog.ServiceStatusRetrieved(_logger, unitName, service.State, service.SubState);

        return status;
    }

    public async Task StartMonitoringAsync(string unitName, int intervalMs = 5000, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitName);

        _logger.LogDebug("Entering StartMonitoringAsync for {UnitName}", unitName);
        await _monitoringLock.WaitAsync(ct);
        try
        {
            if (_monitoringTokens.ContainsKey(unitName))
            {
                ServiceMonitorLog.MonitoringAlreadyActive(_logger, unitName);
                return;
            }

            // Linked to the caller's token: cancelling ct or calling StopMonitoringAsync both stop the loop.
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _monitoringTokens[unitName] = cts;

            ServiceMonitorLog.MonitoringStarted(_logger, unitName, intervalMs);

            // No token on Task.Run: the body must always run so the cleanup below is guaranteed.
            _ = Task.Run(async () =>
            {
                var monitoringStartTime = DateTime.UtcNow;
                ServiceMonitorLog.MonitoringTaskStarted(_logger, unitName, monitoringStartTime);

                // Last state seen by this loop; a transition is logged when the next observed state differs.
                ServiceState? previousState = null;
                long cycle = 0;

                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        cycle++;
                        var cycleStart = Stopwatch.GetTimestamp();

                        var status = await GetServiceStatusAsync(unitName, cts.Token);
                        if (status is not null)
                        {
                            if (previousState is { } prior && prior != status.State)
                            {
                                ServiceMonitorLog.ServiceStateChanged(_logger, unitName, prior, status.State, status.SubState);
                            }
                            previousState = status.State;
                        }

                        ServiceMonitorLog.PollCycleCompleted(_logger, cycle, unitName, Stopwatch.GetElapsedTime(cycleStart).TotalMilliseconds);
                        await Task.Delay(intervalMs, cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        ServiceMonitorLog.MonitoringTaskCancelled(_logger, unitName);
                        break;
                    }
                    catch (Exception ex)
                    {
                        ServiceMonitorLog.MonitoringCycleFailed(_logger, ex, unitName);
                    }
                }

                await RemoveMonitoringEntryAsync(unitName, cts);

                ServiceMonitorLog.MonitoringTaskCompleted(_logger, unitName, (DateTime.UtcNow - monitoringStartTime).TotalMilliseconds);
            });
        }
        finally
        {
            _monitoringLock.Release();
        }
    }

    /// <summary>
    /// Removes the monitoring entry for a unit once its loop has exited on its own (caller cancellation),
    /// so the unit can be started again. Leaves the entry alone if it was replaced by a newer monitor.
    /// </summary>
    private async Task RemoveMonitoringEntryAsync(string unitName, CancellationTokenSource cts)
    {
        await _monitoringLock.WaitAsync();
        try
        {
            if (_monitoringTokens.TryGetValue(unitName, out var current) && ReferenceEquals(current, cts))
            {
                _monitoringTokens.Remove(unitName);
            }
        }
        finally
        {
            _monitoringLock.Release();
        }
    }

    public async Task StopMonitoringAsync(string unitName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitName);

        _logger.LogDebug("Entering StopMonitoringAsync for {UnitName}", unitName);
        await _monitoringLock.WaitAsync();
        try
        {
            if (_monitoringTokens.TryGetValue(unitName, out var cts))
            {
                var wasMonitoring = _monitoringTokens.ContainsKey(unitName);
                cts.Cancel();
                _monitoringTokens.Remove(unitName);
                ServiceMonitorLog.MonitoringStopped(_logger, unitName);
                if (!wasMonitoring)
                {
                    _logger.LogWarning("Service {ServiceName} was not being monitored but stop was requested", unitName);
                }
            }
            else
            {
                ServiceMonitorLog.MonitoringStopIgnored(_logger, unitName);
            }
        }
        finally
        {
            _monitoringLock.Release();
        }
    }

    public IEnumerable<string> GetMonitoredServices()
    {
        _logger.LogDebug("Retrieving list of monitored services");
        return _monitoringTokens.Keys.ToList();
    }

    public async Task<ServiceStatistics> GetStatisticsAsync(CancellationToken ct = default)
    {
        _logger.LogDebug("Entering GetStatisticsAsync");
        try
        {
            var allServices = await _serviceRepository.GetAllAsync(ct);
            var activeServices = await _serviceRepository.GetActiveServicesAsync(ct);
            var failedServices = await _serviceRepository.GetFailedServicesAsync(ct);

            double totalCpu = 0;
            long totalMemory = 0;
            int monitoredCount = 0;

            foreach (var service in allServices)
            {
                if (service.CpuUsagePercent > 0 || service.MemoryUsageMb > 0)
                {
                    totalCpu += service.CpuUsagePercent;
                    totalMemory += service.MemoryUsageMb;
                    monitoredCount++;
                }
            }

            var stats = new ServiceStatistics
            {
                TotalServices = allServices.Count(),
                ActiveServices = activeServices.Count(),
                FailedServices = failedServices.Count(),
                InactiveServices = allServices.Count() - activeServices.Count(),
                MonitoredServices = _monitoringTokens.Count,
                AverageCpuUsage = monitoredCount > 0 ? (decimal)(totalCpu / monitoredCount) : 0,
                AverageMemoryUsage = monitoredCount > 0 ? totalMemory / monitoredCount : 0,
                TotalRestarts = allServices.Sum(s => s.RestartCount),
                LastRefreshTime = DateTime.UtcNow
            };

            _logger.LogInformation("Statistics computed: Total={Total}, Active={Active}, Failed={Failed}, AvgCpu={AvgCpu}, AvgMem={AvgMem}",
                stats.TotalServices, stats.ActiveServices, stats.FailedServices,
                stats.AverageCpuUsage, stats.AverageMemoryUsage);

            return stats;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to compute service statistics");
            throw;
        }
    }
}
