using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary><c>authFetch</c> in <c>token.js</c> on a refused address (job 872 AC-3, AC-9): a <c>421
/// {"error":"bad_host"}</c> shows the fixed text in one <c>p#host-refused</c> at the top of <c>body</c> and rejects
/// with <c>Error("bad_host")</c>, leaving the token view and the stored token alone; any other answer behaves as
/// before. Runs <c>Shared/HostRefusedHarness.js</c> with <c>node</c>: it loads the real <c>token.js</c> into a
/// <c>node:vm</c> context with a stub document, localStorage and a scripted fetch (no network) and waits on the
/// promise each call returns, never on a timer. The harness is copied into this test's own temp folder (deleted on
/// dispose) and node must exit, and its output be read, within <see cref="NodeExitTimeout"/>.</summary>
public sealed class HostRefusedScriptTests : IDisposable
{
    private const string BadHostText =
        "This server doesn't accept this address yet. Set its tailnet name on the server, restart it, then reload.";

    private static readonly TimeSpan NodeExitTimeout = TimeSpan.FromSeconds(60);

    private readonly string folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "roomkit-host-refused-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void BadHost_ShowsTheFixedTextOnce_AtTheTopOfBody()
    {
        using JsonDocument result = Run();
        JsonElement badHost = result.RootElement.GetProperty("badHost");

        Assert.Equal(BadHostText, badHost.GetProperty("badHostText").GetString());
        Assert.Equal(BadHostText, badHost.GetProperty("text").GetString());
        Assert.False(badHost.GetProperty("hidden").GetBoolean());
        Assert.Equal(1, badHost.GetProperty("count").GetInt32());
        Assert.True(badHost.GetProperty("first").GetBoolean());
        Assert.Equal("p", badHost.GetProperty("tag").GetString());
        Assert.Equal("error", badHost.GetProperty("className").GetString());
        Assert.Equal("alert", badHost.GetProperty("role").GetString());
        Assert.Equal(3, badHost.GetProperty("requests").GetInt32());
    }

    [Fact]
    public void BadHost_RejectsWithBadHost_AndKeepsTheTokenAndTheViews()
    {
        using JsonDocument result = Run();
        JsonElement badHost = result.RootElement.GetProperty("badHost");

        foreach (JsonElement call in badHost.GetProperty("calls").EnumerateArray())
        {
            Assert.Equal("bad_host", call.GetProperty("rejected").GetString());
        }

        Assert.Equal(3, badHost.GetProperty("calls").GetArrayLength());
        Assert.True(badHost.GetProperty("tokenViewHidden").GetBoolean());
        Assert.True(badHost.GetProperty("tokenRefusedHidden").GetBoolean());
        Assert.Equal("secret-token", badHost.GetProperty("stored").GetString());
    }

    [Theory]
    [InlineData("otherMisdirected", 421, "{\"error\":\"other\"}")]
    [InlineData("notJson", 421, "misdirected")]
    [InlineData("ok", 200, "{\"version\":\"1.0.0\"}")]
    public void OtherAnswers_AreReturnedAsToday_WithoutTheText(string name, int status, string body)
    {
        using JsonDocument result = Run();
        JsonElement page = result.RootElement.GetProperty(name);
        JsonElement call = page.GetProperty("calls")[0];

        Assert.Equal(status, call.GetProperty("status").GetInt32());
        Assert.Equal(body, call.GetProperty("body").GetString());
        Assert.Equal(0, page.GetProperty("count").GetInt32());
        Assert.True(page.GetProperty("tokenViewHidden").GetBoolean());
        Assert.Equal("secret-token", page.GetProperty("stored").GetString());
    }

    [Fact]
    public void Unauthorized_StillForgetsTheToken_AndShowsTheTokenView()
    {
        using JsonDocument result = Run();
        JsonElement page = result.RootElement.GetProperty("unauthorized");

        Assert.Equal("unauthorized", page.GetProperty("calls")[0].GetProperty("rejected").GetString());
        Assert.Equal(0, page.GetProperty("count").GetInt32());
        Assert.False(page.GetProperty("tokenViewHidden").GetBoolean());
        Assert.False(page.GetProperty("tokenRefusedHidden").GetBoolean());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("stored").ValueKind);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private JsonDocument Run()
    {
        string harness = Path.Combine(folder, "HostRefusedHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "HostRefusedHarness.js"), harness, overwrite: true);
        string file = Path.Combine(folder, "scenario.json");
        string wwwroot = Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "wwwroot");
        File.WriteAllText(file, JsonSerializer.Serialize(new Dictionary<string, string> { ["wwwroot"] = wwwroot }));

        ProcessStartInfo start = new("node")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(harness);
        start.ArgumentList.Add(file);

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception error)
        {
            Assert.Fail("HostRefusedScriptTests needs node on PATH: " + error.Message);
            throw;
        }

        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(NodeExitTimeout))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("the host-refused harness did not exit within " + NodeExitTimeout);
            }

            process.WaitForExit();
            Assert.True(
                Task.WaitAll([output, errors], NodeExitTimeout),
                "the host-refused harness output was not read within " + NodeExitTimeout);
            Assert.True(process.ExitCode == 0, "the host-refused harness failed: " + errors.Result);
            return JsonDocument.Parse(output.Result);
        }
    }
}
