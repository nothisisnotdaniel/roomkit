using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace RoomKit.Tests;

/// <summary>Guards the test process and the app against native file watchers, whose start waits on fseventsd on
/// macOS: every test host polls (set by <see cref="ModuleSetup"/>), and the app's file config sources never reload on
/// change, not even when a caller's argument asks for it. Building a core app or calling <c>RoomKitApp.Create</c> sets
/// the process-wide <see cref="RoomContext"/>, so these run in the core room collection and put the sample context
/// back after each test.</summary>
[Collection(CoreRoomCollection.Name)]
public sealed class FileWatchTests : IDisposable
{
    private const string ReloadOnArgument = "--hostBuilder:reloadConfigOnChange=true";

    public void Dispose()
    {
        RoomContext.Use(SampleRoom.Options, SampleRoom.Jobs);
    }

    [Fact]
    public async Task TestHostContentRootPolls()
    {
        using TempFactoryRoot root = new();
        await using SampleServerFactory factory = new(root.Path);

        IWebHostEnvironment environment = factory.Services.GetRequiredService<IWebHostEnvironment>();
        PhysicalFileProvider provider = Assert.IsType<PhysicalFileProvider>(environment.ContentRootFileProvider);
        Assert.True(provider.UsePollingFileWatcher);
    }

    [Fact]
    public void NewPhysicalFileProviderPolls()
    {
        using TempTokenFolder folder = new();
        using PhysicalFileProvider provider = new(folder.Path);

        Assert.True(provider.UsePollingFileWatcher);
    }

    [Fact]
    public async Task SampleAppConfigDoesNotReload()
    {
        using TempFactoryRoot root = new();
        await using SampleServerFactory factory = new(root.Path);

        AssertNoReload(factory.Services);
    }

    [Fact]
    public async Task CoreAppConfigDoesNotReload()
    {
        await using CoreServerFactory factory = new();

        AssertNoReload(factory.Services);
    }

    /// <summary>A bare switch (no <c>=</c>) as the caller's last argument takes the next argument as its value, so it
    /// must not swallow the app's reload-off argument.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("--Bare")]
    [InlineData("/bare")]
    public async Task CallerArgumentDoesNotTurnReloadOn(string? trailing)
    {
        using TempFactoryRoot root = new();
        using TempTokenFolder tokenFolder = new();
        string tokenFile = Path.Combine(tokenFolder.Path, "SampleRoom", AccessToken.FileName);
        StringWriter error = new();
        WebApplication app = RoomKitApp.Create(
            [
                "--FactoryRoot=" + root.Path,
                "--" + AccessToken.ConfigKey + "=" + tokenFile,
                "--environment=Production",
                "--applicationName=" + typeof(FileWatchTests).Assembly.GetName().Name,
                ReloadOnArgument,
                .. (trailing is null ? Array.Empty<string>() : [trailing]),
            ],
            error,
            SampleRoom.Options,
            SampleRoom.Map,
            null,
            new FactoryModule(SampleRoom.Jobs),
            null,
            builder => builder.WebHost.UseTestServer()) ?? throw new InvalidOperationException(
                "The sample app did not build: " + error);
        await using (app)
        {
            AssertNoReload(app.Services);
        }
    }

    private static void AssertNoReload(IServiceProvider services)
    {
        IConfigurationRoot config = Assert.IsAssignableFrom<IConfigurationRoot>(
            services.GetRequiredService<IConfiguration>());
        FileConfigurationProvider[] files = [.. config.Providers.OfType<FileConfigurationProvider>()];
        Assert.Contains(files, file => string.Equals(file.Source.Path, "appsettings.json", StringComparison.Ordinal));
        Assert.All(files, file => Assert.False(file.Source.ReloadOnChange, file.Source.Path));
    }
}
