using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace HandlerGuard.Tests.Integration;

public class FoundationTests : IClassFixture<HandlerGuardFactory>
{
    private readonly HandlerGuardFactory _factory;

    public FoundationTests(HandlerGuardFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_endpoint_reports_ok_and_database_connectivity()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
        Assert.True(doc.RootElement.GetProperty("database").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("llmConfigured").GetBoolean());
    }

    [Fact]
    public async Task Unknown_api_route_returns_json_404_not_html()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task SignalR_hub_accepts_connections_and_greets_the_client()
    {
        var server = _factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "hubs/machine"), o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();
        var greeting = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<JsonElement>("connected", e => greeting.TrySetResult(e));

        await connection.StartAsync();
        var received = await greeting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await connection.DisposeAsync();

        Assert.False(string.IsNullOrEmpty(received.GetProperty("connectionId").GetString()));
    }

    [Fact]
    public void Migrations_create_the_database_file_on_startup()
    {
        _ = _factory.CreateClient();

        Assert.True(File.Exists(_factory.DatabasePath));
    }
}
