using System.Runtime.Versioning;

namespace RoomKit.Tests;

/// <summary><c>.github/scripts/old-prereleases.sh</c>, run with <c>/bin/sh</c> and a fixed tag list on stdin.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class OldPrereleasesScriptTests
{
    [UnixFact]
    public void Release_PrintsExactlyTheDevelopTagsAtOrBelowItInInputOrder()
    {
        const string Tags = "v0.3.1-develop.7\nv0.3.1\nv0.3.0\nv0.3.1-rc.1\nv0.3.2-develop.8\nv0.2.5-develop.1\n"
            + "v0.10.0-develop.2\nv1.0.0-develop.3\nv0.3.1-develop.0\nv0.3.1-develop.07\nv0.3.1-develop\n"
            + "0.3.1-develop.7\nv0.3.1-develop.7 \n v0.3.1-develop.7\nv0.3.1-develop.7x\nv00.3.1-develop.7\n"
            + "v0.3.1-develop.$(id)\n\nv0.0.1-develop.12";

        (int code, string output, _) = ScriptRun.GitHubScript("old-prereleases.sh", "0.3.1", Tags);

        Assert.Equal(0, code);
        Assert.Equal("v0.3.1-develop.7\nv0.2.5-develop.1\nv0.0.1-develop.12\n", output);
    }

    [UnixFact]
    public void Release_ComparesNumbersAndNotText()
    {
        (int code, string output, _) = ScriptRun.GitHubScript(
            "old-prereleases.sh", "0.10.0", "v0.9.9-develop.1\nv0.10.0-develop.2\nv0.10.1-develop.3\n");

        Assert.Equal(0, code);
        Assert.Equal("v0.9.9-develop.1\nv0.10.0-develop.2\n", output);
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("0.3")]
    [InlineData("v0.3.1")]
    [InlineData("0.3.1-rc.1")]
    [InlineData("0.3.01")]
    [InlineData("0.3.1\n0.3.2")]
    [InlineData("x")]
    public void ArgumentThatIsNoPlainVersion_ExitsOneAndPrintsNothing(string release)
    {
        (int code, string output, _) = ScriptRun.GitHubScript("old-prereleases.sh", release, "v0.0.1-develop.1\n");

        Assert.Equal(1, code);
        Assert.Equal("", output);
    }
}
