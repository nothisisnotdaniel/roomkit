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

    /// <summary>The top-level <c>let</c>/<c>const</c> names of the real <c>token.js</c>, in source order. A change to
    /// <c>token.js</c> that adds one has to add its name here.</summary>
    private static readonly string[] ExpectedLexicals = ["TokenTexts", "tokenSaved", "memoryToken"];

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

        Assert.Empty(LexicalFailures(result.RootElement));
    }

    [Fact]
    public void RealTokenJs_ListsExactlyTheExpectedTopLevelLetConst_AndNoneHoldsAToken()
    {
        using JsonDocument result = Run();

        foreach (string name in Scenarios)
        {
            JsonElement checks = result.RootElement.GetProperty(name).GetProperty("checks");
            string[] lexicals =
                [.. checks.GetProperty("lexicals").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];
            Assert.Equal(ExpectedLexicals, lexicals);
            Assert.Equal(0, checks.GetProperty("lexicalsWithToken").GetArrayLength());
        }
    }

    [Fact]
    public void InjectedTopLevelLet_ThatKeepsTheToken_IsReportedInEveryScenario()
    {
        string wwwroot = WriteTokenJs(
            "let leakedToken = \"\";",
            "const realStore = storeToken;",
            "storeToken = function (token) { leakedToken = token; realStore(token); };");

        using JsonDocument result = Run(wwwroot);
        List<string> failures = LexicalFailures(result.RootElement);

        foreach (string name in Scenarios)
        {
            JsonElement checks = result.RootElement.GetProperty(name).GetProperty("checks");
            Assert.Contains("leakedToken",
                checks.GetProperty("lexicalsWithToken").EnumerateArray().Select(item => item.GetString()));
            Assert.Contains(name + ": leakedToken holds a token", failures);
        }
    }

    [Fact]
    public void InjectedTopLevelConst_WithoutAToken_IsReportedAsAnUnexpectedName()
    {
        string wwwroot = WriteTokenJs("const extraSetting = 1;");

        using JsonDocument result = Run(wwwroot);
        List<string> failures = LexicalFailures(result.RootElement);

        foreach (string name in Scenarios)
        {
            Assert.Contains(name + ": unexpected name extraSetting", failures);
            Assert.Equal(0,
                result.RootElement.GetProperty(name).GetProperty("checks").GetProperty("lexicalsWithToken")
                    .GetArrayLength());
        }

        Assert.DoesNotContain(failures, failure => failure.EndsWith(" holds a token", StringComparison.Ordinal));
    }

    [Fact]
    public void InjectedTopLevelLet_WhoseNameTheScanCannotRead_FailsClosed()
    {
        string wwwroot = WriteTokenJs("let { leakedPart } = { leakedPart: \"x\" };");

        using JsonDocument result = Run(wwwroot);
        List<string> failures = LexicalFailures(result.RootElement);

        foreach (string name in Scenarios)
        {
            Assert.Contains(failures, failure => failure.StartsWith(name + ": unexpected name <unreadable line ",
                StringComparison.Ordinal));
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

        Assert.Contains("memoryToken = token", source, StringComparison.Ordinal);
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

    /// <summary>The top-level <c>let</c>/<c>const</c> check of every scenario: one failure, naming the scenario,
    /// for each name not on <see cref="ExpectedLexicals"/>, each name whose value holds a token and each name the
    /// harness could not read. Empty when the check passes.</summary>
    private static List<string> LexicalFailures(JsonElement root)
    {
        List<string> failures = [];
        foreach (string scenario in Scenarios)
        {
            JsonElement checks = root.GetProperty(scenario).GetProperty("checks");
            foreach (JsonElement lexical in checks.GetProperty("lexicals").EnumerateArray())
            {
                string name = lexical.GetProperty("name").GetString()!;
                if (!ExpectedLexicals.Contains(name, StringComparer.Ordinal))
                {
                    failures.Add(scenario + ": unexpected name " + name);
                }
                else if (string.Equals(lexical.GetProperty("type").GetString(), "unreadable", StringComparison.Ordinal))
                {
                    failures.Add(scenario + ": " + name + " could not be read");
                }
            }

            foreach (JsonElement name in checks.GetProperty("lexicalsWithToken").EnumerateArray())
            {
                failures.Add(scenario + ": " + name.GetString() + " holds a token");
            }
        }

        return failures;
    }

    /// <summary>Writes the real <c>token.js</c> with <paramref name="lines"/> appended to <c>www/token.js</c> in this
    /// test's temp folder (never the repo) and returns that <c>www</c> folder.</summary>
    private string WriteTokenJs(params string[] lines)
    {
        string source = File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "wwwroot", "token.js"));
        string wwwroot = Directory.CreateDirectory(Path.Combine(folder, "www")).FullName;
        File.WriteAllText(Path.Combine(wwwroot, "token.js"), source + "\n" + string.Join("\n", lines) + "\n");
        return wwwroot;
    }

    /// <summary>Copies the harness into the temp folder, writes the scenario next to it, runs node on
    /// <paramref name="wwwroot"/> (default: the repo's <c>wwwroot</c>) and returns the JSON it printed; fails the
    /// test with node's stderr when node is missing, does not exit in time, its output is not read in time or it
    /// fails.</summary>
    private JsonDocument Run(string? wwwroot = null)
    {
        string harness = Path.Combine(folder, "TokenHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "TokenHarness.js"), harness);
        string file = Path.Combine(folder, "scenario.json");
        wwwroot ??= Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "wwwroot");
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
