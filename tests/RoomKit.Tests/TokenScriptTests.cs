using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary>The token store in <c>token.js</c> (job 871): when localStorage throws (private mode), the token is kept
/// in a module variable for the open page, <c>readToken</c> falls back to it and <c>forgetToken</c> (and so a
/// <c>401</c>) clears it; with a working localStorage the token goes there only (AC-1, AC-3, AC-5 to AC-8). Runs
/// <c>Shared/TokenHarness.js</c> with <c>node</c>: it loads the real <c>token.js</c> into a fresh <c>node:vm</c>
/// context per scenario with stub globals, a localStorage stub and a faked <c>fetch</c>, and waits on the promise
/// <c>authFetch</c> returned, never on a timer. The harness is copied into this test's own temp folder (deleted on
/// dispose); node's exit and the read of its output are each bounded by <see cref="NodeExitTimeout"/> (AC-9).</summary>
public sealed class TokenScriptTests : IDisposable
{
    private static readonly TimeSpan NodeExitTimeout = TimeSpan.FromSeconds(60);

    private static readonly string[] Scenarios =
        ["throwing", "setOnlyThrows", "working", "firstSetThrows", "authFetch"];

    private readonly string folder =
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "roomkit-token-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void ThrowingStorage_StoreThenRead_ReturnsTheToken_AndForgetClearsIt()
    {
        using JsonDocument result = Run();
        JsonElement throwing = result.RootElement.GetProperty("throwing");

        Assert.Equal("t0", throwing.GetProperty("read").GetString());
        Assert.True(throwing.GetProperty("has").GetBoolean());
        Assert.Equal("", throwing.GetProperty("afterForget").GetString());
    }

    [Fact]
    public void SetItemAloneThrows_StoreThenRead_ReturnsTheToken_AndForgetClearsIt()
    {
        using JsonDocument result = Run();
        JsonElement setOnly = result.RootElement.GetProperty("setOnlyThrows");

        Assert.Equal("t1", setOnly.GetProperty("read").GetString());
        Assert.True(setOnly.GetProperty("has").GetBoolean());
        Assert.Equal("", setOnly.GetProperty("afterForget").GetString());
    }

    [Fact]
    public void WorkingStorage_WritesUnderTokenKey_AndForgetRemovesTheKey()
    {
        using JsonDocument result = Run();
        JsonElement working = result.RootElement.GetProperty("working");

        Assert.Equal("t2", working.GetProperty("stored").GetString());
        Assert.Equal("t2", working.GetProperty("read").GetString());
        Assert.False(working.GetProperty("keyAfterForget").GetBoolean());
        Assert.Equal("", working.GetProperty("afterForget").GetString());
    }

    [Fact]
    public void SuccessfulStore_DropsATokenKeptInMemoryByAnEarlierFailedStore()
    {
        using JsonDocument result = Run();
        JsonElement firstSet = result.RootElement.GetProperty("firstSetThrows");

        Assert.Equal("first", firstSet.GetProperty("firstRead").GetString());
        Assert.Equal("second", firstSet.GetProperty("secondRead").GetString());
        Assert.Equal("", firstSet.GetProperty("afterStorageCleared").GetString());
    }

    [Fact]
    public void AuthFetch_WithThrowingStorage_SendsTheMemoryToken_AndA401ClearsIt()
    {
        using JsonDocument result = Run();
        JsonElement page = result.RootElement.GetProperty("authFetch");

        Assert.Equal(200, page.GetProperty("status").GetInt32());
        JsonElement first = page.GetProperty("requests").EnumerateArray().First();
        Assert.Equal("/api/projects", first.GetProperty("url").GetString());
        Assert.Equal("Bearer t3", first.GetProperty("authorization").GetString());
        Assert.False(page.GetProperty("shownAfterOk").GetBoolean());

        Assert.Equal(2, page.GetProperty("requests").GetArrayLength());
        Assert.Equal("unauthorized", page.GetProperty("refusedError").GetString());
        Assert.True(page.GetProperty("shownAfterRefused").GetBoolean());
        Assert.Equal("", page.GetProperty("readAfterRefused").GetString());
    }

    [Fact]
    public void Token_IsWrittenNowhereButLocalStorageAndTheModuleVariable()
    {
        using JsonDocument result = Run();

        foreach (string name in Scenarios)
        {
            JsonElement checks = result.RootElement.GetProperty(name).GetProperty("checks");
            Assert.True(checks.GetProperty("globalsWithToken").GetArrayLength() == 0,
                name + ": a global holds a token");
            Assert.True(checks.GetProperty("writes").GetArrayLength() == 0,
                name + ": a token reached another store: " + checks.GetProperty("writes").GetRawText());
            Assert.True(checks.GetProperty("otherKeys").GetArrayLength() == 0, name + ": localStorage saw another key");
            Assert.True(checks.GetProperty("urls").GetArrayLength() == 0, name + ": a URL holds a token");
            foreach (JsonElement global in checks.GetProperty("newGlobals").EnumerateArray())
            {
                Assert.True(global.GetProperty("type").GetString() == "function",
                    name + ": new global " + global.GetProperty("name").GetString());
            }
        }
    }

    [Fact]
    public void Source_NamesNoOtherStore_AndStoreTokenKeepsTheTokenInMemoryOnFailure()
    {
        string source = File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "wwwroot", "token.js"));

        foreach (string store in new[] { "sessionStorage", "document.cookie", "indexedDB" })
        {
            Assert.DoesNotContain(store, source, StringComparison.Ordinal);
        }

        Assert.Contains("  } catch {\n    memoryToken = token;\n  }", source, StringComparison.Ordinal);
        Assert.Contains("token is kept in memoryToken instead", source, StringComparison.Ordinal);
        Assert.DoesNotContain("the token works until the page is closed only.", source, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Copies the harness into the temp folder, writes the scenario next to it, runs node and returns the
    /// JSON it printed; fails the test with node's stderr when node is missing, does not exit in time, its output is
    /// not read in time or it fails.</summary>
    private JsonDocument Run()
    {
        string harness = Path.Combine(folder, "TokenHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "TokenHarness.js"), harness);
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
            Assert.Fail("TokenScriptTests needs node on PATH: " + error.Message);
            throw;
        }

        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(NodeExitTimeout))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("the token harness did not exit within " + NodeExitTimeout);
            }

            if (!Task.WaitAll([output, errors], NodeExitTimeout))
            {
                Assert.Fail("the token harness output was not read within " + NodeExitTimeout);
            }

            Assert.True(process.ExitCode == 0, "the token harness failed: " + errors.Result);
            return JsonDocument.Parse(output.Result);
        }
    }
}
