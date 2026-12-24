using System.Net;
using Microsoft.Extensions.Logging;

namespace RoomKit.Tests;

/// <summary>The warning a refused request logs while no tailnet name is set (job 872 AC-1, AC-2, AC-6 to AC-8): once
/// per built app, a fixed text at level Warning in category <c>RoomKit.HostCheck</c>, never with the refused
/// <c>Host</c>, and nothing when <c>--TailnetHost</c> is set; the refusal itself is unchanged. Each test hosts
/// <see cref="CoreRoom"/> in memory through <see cref="CoreServerFactory"/> and waits on every response, never on a
/// delay. A core app sets the process-wide <see cref="RoomContext"/>, so these run in the core room collection.</summary>
[Collection(CoreRoomCollection.Name)]
public sealed class HostCheckTests : IDisposable
{
    private const string RefusedHost = "evil.example:8202";

    private const string TailnetHost = "mac.tail1.ts.net";

    public void Dispose()
    {
        RoomContext.Use(SampleRoom.Options, SampleRoom.Jobs);
    }

    [Fact]
    public void NotConfiguredWarning_NamesBothWaysToSetTheTailnetName()
    {
        Assert.Equal(
            "A request was refused and no tailnet name is set. To reach this server over Tailscale, run it with "
                + "--TailnetHost <mac>.<tailnet>.ts.net or install it with 'launch-agent.sh install --tailnet-host "
                + "<mac>.<tailnet>.ts.net'.",
            HostCheck.NotConfiguredWarning);
        Assert.Contains("--TailnetHost", HostCheck.NotConfiguredWarning, StringComparison.Ordinal);
        Assert.Contains("'launch-agent.sh install --tailnet-host", HostCheck.NotConfiguredWarning, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', HostCheck.NotConfiguredWarning);
    }

    [Fact]
    public async Task Refused_WithoutTailnetHost_LogsTheWarningOnce_WithoutTheHost()
    {
        await using CoreServerFactory factory = new();
        HttpClient client = await factory.Client();

        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await SendRefused(client);
            await AssertRefusal(response);
        }

        LogEntry[] warnings = [.. factory.Logs.Entries.Where(IsWarning)];
        LogEntry warning = Assert.Single(warnings);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal("RoomKit.HostCheck", warning.Category);
        AssertHostNeverLogged(factory.Logs);
    }

    [Fact]
    public async Task Refused_WithTailnetHost_LogsNothing()
    {
        await using CoreServerFactory factory = new(null, ["--TailnetHost=" + TailnetHost]);
        HttpClient client = await factory.Client();

        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await SendRefused(client);
            await AssertRefusal(response);
        }

        Assert.DoesNotContain(factory.Logs.Entries, IsWarning);
        AssertHostNeverLogged(factory.Logs);
    }

    [Fact]
    public async Task Allowed_WithoutTailnetHost_LogsNothing()
    {
        await using CoreServerFactory factory = new();
        HttpClient client = await factory.Client();

        using HttpResponseMessage response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(factory.Logs.Entries, IsWarning);
    }

    [Fact]
    public async Task TenConcurrentRefusals_LogTheWarningExactlyOnce()
    {
        await using CoreServerFactory factory = new();
        HttpClient client = await factory.Client();

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => SendRefused(client)));
        try
        {
            foreach (HttpResponseMessage response in responses)
            {
                await AssertRefusal(response);
            }
        }
        finally
        {
            foreach (HttpResponseMessage response in responses)
            {
                response.Dispose();
            }
        }

        Assert.Single(factory.Logs.Entries, IsWarning);
        AssertHostNeverLogged(factory.Logs);
    }

    [Fact]
    public async Task EachBuiltApp_LogsTheWarningForItself()
    {
        await using CoreServerFactory first = new();
        await using CoreServerFactory second = new();

        using HttpResponseMessage one = await SendRefused(await first.Client());
        using HttpResponseMessage two = await SendRefused(await second.Client());

        Assert.Single(first.Logs.Entries, IsWarning);
        Assert.Single(second.Logs.Entries, IsWarning);
    }

    private static bool IsWarning(LogEntry entry)
    {
        return string.Equals(entry.Message, HostCheck.NotConfiguredWarning, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> SendRefused(HttpClient client)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/health");
        request.Headers.Host = RefusedHost;
        return await client.SendAsync(request);
    }

    // AC-2, AC-8: the refusal keeps its status, body and headers.
    private static async Task AssertRefusal(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.MisdirectedRequest, response.StatusCode);
        Assert.Equal(HostCheck.RefusedBody, await response.Content.ReadAsStringAsync());
        Assert.Equal("{\"error\":\"bad_host\"}", HostCheck.RefusedBody);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
    }

    private static void AssertHostNeverLogged(LogCapture logs)
    {
        Assert.DoesNotContain(logs.Lines, line => line.Contains("evil.example", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            logs.Entries, entry => entry.Message.Contains("evil.example", StringComparison.OrdinalIgnoreCase));
    }
}
