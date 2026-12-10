#nullable enable

using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using SystemdServiceMonitor.Controllers;
using SystemdServiceMonitor.Exceptions;
using SystemdServiceMonitor.Filters;
using SystemdServiceMonitor.Services;
using Tmds.DBus;

namespace SystemdServiceMonitor.Tests;

/// <summary>
/// Tests for the error mapping applied to <see cref="ServicesController"/> control actions.
/// Requests run through a real host so that <c>ApiExceptionFilter</c> is part of the pipeline.
/// </summary>
public class ServicesControllerTests
{
    private const string UnitName = "nginx.service";
    private const string AccessDeniedError = "org.freedesktop.DBus.Error.AccessDenied";
    private const string InteractiveAuthorizationRequiredError = "org.freedesktop.DBus.Error.InteractiveAuthorizationRequired";
    private const string NoSuchUnitError = "org.freedesktop.systemd1.NoSuchUnit";
    private const string SecretDetail = "polkit detail: uid=1000 pid=4242";

    private static readonly string[] ControlActions = ["start", "stop", "restart", "reload", "enable", "disable"];

    private readonly FakeServiceControlService _control = new();

    /// <summary>
    /// Data for every control action paired with each D-Bus permission error name.
    /// </summary>
    public static TheoryData<string, string> PermissionDeniedCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var action in ControlActions)
        {
            data.Add(action, AccessDeniedError);
            data.Add(action, InteractiveAuthorizationRequiredError);
        }
        return data;
    }

    /// <summary>
    /// Data for every control action.
    /// </summary>
    public static TheoryData<string> AllControlActions()
    {
        var data = new TheoryData<string>();
        foreach (var action in ControlActions)
        {
            data.Add(action);
        }
        return data;
    }

    /// <summary>
    /// Tests that a polkit denial surfaces as 403 for every control action.
    /// </summary>
    [Theory]
    [MemberData(nameof(PermissionDeniedCases))]
    public async Task ControlAction_WhenPermissionDenied_ShouldReturnForbidden(string action, string errorName)
    {
        // Arrange
        _control.Fail(WrapDBusError(errorName));
        using var host = await StartHostAsync();
        var client = host.GetTestClient();

        // Act
        var response = await PostControlAsync(client, action, UnitName);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// Tests that a missing unit surfaces as 404 for every control action.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllControlActions))]
    public async Task ControlAction_WhenUnitDoesNotExist_ShouldReturnNotFound(string action)
    {
        // Arrange
        _control.Fail(WrapDBusError(NoSuchUnitError));
        using var host = await StartHostAsync();
        var client = host.GetTestClient();

        // Act
        var response = await PostControlAsync(client, action, UnitName);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Tests that an unrecognised D-Bus failure stays a 500 and does not echo the raw error text.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllControlActions))]
    public async Task ControlAction_WhenUnknownDBusError_ShouldReturnInternalServerErrorWithoutRawDetails(string action)
    {
        // Arrange
        _control.Fail(WrapDBusError("org.freedesktop.DBus.Error.Failed"));
        using var host = await StartHostAsync();
        var client = host.GetTestClient();

        // Act
        var response = await PostControlAsync(client, action, UnitName);
        var body = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        body.Should().NotContain(SecretDetail);
    }

    /// <summary>
    /// Tests that a malformed service name is rejected with 400 before any D-Bus call is made.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllControlActions))]
    public async Task ControlAction_WhenServiceNameInvalid_ShouldReturnBadRequestWithoutCallingControlService(string action)
    {
        // Arrange
        using var host = await StartHostAsync();
        var client = host.GetTestClient();

        // Act
        var response = await PostControlAsync(client, action, "bad name");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _control.Calls.Should().BeEmpty();
    }

    /// <summary>
    /// Tests that a successful control call still returns 200 with the unit name passed through.
    /// </summary>
    [Fact]
    public async Task StartService_WhenSucceeds_ShouldReturnOkAndCallControlServiceWithUnitName()
    {
        // Arrange
        using var host = await StartHostAsync();
        var client = host.GetTestClient();

        // Act
        var response = await PostControlAsync(client, "start", UnitName);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _control.Calls.Should().ContainSingle().Which.Should().Be(UnitName);
    }

    private static ServiceOperationException WrapDBusError(string errorName) =>
        new(UnitName, "Start", SecretDetail, new DBusException(errorName, SecretDetail));

    private static Task<HttpResponseMessage> PostControlAsync(HttpClient client, string action, string serviceName) =>
        client.PostAsync($"/api/services/{Uri.EscapeDataString(serviceName)}/{action}", content: null);

    private async Task<IHost> StartHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Environment.EnvironmentName = Environments.Production;
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IServiceControlService>(_control);
        builder.Services.AddSingleton(Substitute.For<IServiceMonitorService>());
        builder.Services
            .AddControllers(options => options.Filters.Add<ApiExceptionFilter>())
            .AddApplicationPart(typeof(ServicesController).Assembly);

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}
