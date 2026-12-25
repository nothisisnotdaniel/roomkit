using System.Runtime.CompilerServices;

namespace RoomKit.Tests;

/// <summary>Configures RoomKit with the sample app's values before any test runs. First it makes every file watcher
/// in the test process poll, so no test host waits on fseventsd on macOS.</summary>
internal static class ModuleSetup
{
    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "1");
        RoomContext.Use(SampleRoom.Options, SampleRoom.Jobs);
    }
}
