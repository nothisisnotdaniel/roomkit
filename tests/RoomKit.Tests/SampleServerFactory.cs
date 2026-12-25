using System.Net.Http.Headers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace RoomKit.Tests;

/// <summary>Hosts the sample app in memory (no real port) like <c>ServerFactory</c>, with the factory module: <c>FactoryRoot</c> is the given
/// temp root, the token file sits in its own temp folder (deleted on dispose), pushes go to <see cref="Push"/>, the
/// update check to <see cref="Update"/>, job.py to <see cref="JobPy"/>, and the clock is <see cref="Time"/>, whose
/// timers never fire. Clients send <c>Host: 127.0.0.1:8201</c>. The public service hook registers <see cref="JobPy"/>
/// first, then sets a given <paramref name="badge"/>, then runs <paramref name="addServices"/>, so a job.py runner that
/// one registers is the last registration and the watcher gets it. A given <paramref name="jobs"/> is the module's job
/// format instead of <see cref="SampleRoom.Jobs"/> (it becomes the process-wide one, so such a test runs alone).
/// A given <paramref name="estimateStateFile"/> turns the backlog estimates on.</summary>
internal sealed class SampleServerFactory : IAsyncDisposable
{
    private readonly TempTokenFolder tokenFolder = new();

    private readonly WebApplication app;

    public SampleServerFactory(string factoryRoot, string environment = "Production", Action<RoomRoutes>? map = null,
        IPushBadgeSource? badge = null, Action<RoomServices>? addServices = null, IJobFormat? jobs = null,
        string? estimateStateFile = null)
    {
        TokenFile = Path.Combine(tokenFolder.Path, "SampleRoom", AccessToken.FileName);
        StringWriter error = new();
        app = RoomKitApp.Create(
            // Environment and application name come in as arguments, as the host reads them before it builds (so in
            // Development it loads the static web assets manifest of this test assembly itself).
            [
                "--FactoryRoot=" + factoryRoot,
                "--" + AccessToken.ConfigKey + "=" + TokenFile,
                "--environment=" + environment,
                "--applicationName=" + typeof(SampleServerFactory).Assembly.GetName().Name,
            ],
            error,
            SampleRoom.Options,
            map ?? SampleRoom.Map,
            null,
            new FactoryModule(jobs ?? SampleRoom.Jobs) { EstimateStateFile = estimateStateFile },
            services =>
            {
                services.Services.AddSingleton<IJobPyRunner>(JobPy);
                if (badge is not null)
                {
                    services.SetPushBadge(badge);
                }

                addServices?.Invoke(services);
            },
            builder =>
            {
                builder.WebHost.UseTestServer();
                builder.Services.AddSingleton<TimeProvider>(Time);
                builder.Services.AddSingleton(new PushTransport(Push));
                builder.Services.AddSingleton(new UpdateTransport(Update));
                builder.Services.AddSingleton(new RunningVersion(AppVersion.Dev));
                builder.Services.AddSingleton<ILoggerProvider>(Logs);
            }) ?? throw new InvalidOperationException("The sample app did not build: " + error);
    }

    public FakeTime Time { get; } = new();

    public FakePushHandler Push { get; } = new();

    public FakeUpdateHandler Update { get; } = new();

    public LogCapture Logs { get; } = new();

    /// <summary>The fake job.py: no test runs python.</summary>
    public FakeJobPy JobPy { get; } = new();

    public string TokenFile { get; }

    public IServiceProvider Services => app.Services;

    public async Task<HttpClient> Client()
    {
        await app.StartAsync();
        HttpClient client = app.GetTestClient();
        client.BaseAddress = new Uri("http://127.0.0.1:8201/");
        return client;
    }

    public async Task<HttpClient> TokenClient()
    {
        HttpClient client = await Client();
        TokenFileRead read = AccessToken.Read(TokenFile);
        Assert.Equal(TokenFileState.Valid, read.State);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", read.Token);
        return client;
    }

    /// <summary>Stops the started app, bounded by <see cref="FakeUpdateHandler.WaitLimit"/>: each hosted service's
    /// stop runs, so the <c>ClaimWatcher</c>'s first scan (real git in a root or project that has a <c>.git</c>)
    /// has ended and no process keeps the temp root open when the test deletes it (Windows refuses that).</summary>
    public async Task Stop()
    {
        using CancellationTokenSource limit = new(FakeUpdateHandler.WaitLimit);
        await app.StopAsync(limit.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        tokenFolder.Dispose();
    }
}
