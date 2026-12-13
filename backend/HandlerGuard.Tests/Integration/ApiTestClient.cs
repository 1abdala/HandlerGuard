using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HandlerGuard.Tests.Integration;

/// <summary>Thin JSON helper over HttpClient for integration tests.</summary>
public sealed class ApiTestClient
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly HttpClient _http;

    public ApiTestClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<JsonElement> GetAsync(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await _http.GetAsync(url);
        return await ReadAsync(response, expected);
    }

    public async Task<JsonElement> PostAsync(string url, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await _http.PostAsJsonAsync(url, body ?? new { }, Json);
        return await ReadAsync(response, expected);
    }

    public async Task<JsonElement> Snapshot() => await GetAsync("/api/machine/snapshot");

    public async Task<string> StateAsync() => (await Snapshot()).GetProperty("state").GetString()!;

    /// <summary>Polls the snapshot until <paramref name="done"/> returns true.</summary>
    public async Task<JsonElement> WaitForAsync(Func<JsonElement, bool> done, TimeSpan timeout, string because)
    {
        var deadline = DateTime.UtcNow + timeout;
        JsonElement snap;
        do
        {
            snap = await Snapshot();
            if (done(snap))
            {
                return snap;
            }

            await Task.Delay(50);
        }
        while (DateTime.UtcNow < deadline);

        throw new Xunit.Sdk.XunitException($"Timed out waiting for {because}. Last state={snap.GetProperty("state").GetString()} simTime={snap.GetProperty("simTime").GetDouble():F1}");
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
}
