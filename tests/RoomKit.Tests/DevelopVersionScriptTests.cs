using System.Runtime.Versioning;

namespace RoomKit.Tests;

/// <summary><c>.github/scripts/develop-version.sh</c>, run with <c>/bin/sh</c> and a fixed tag list on stdin.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class DevelopVersionScriptTests
{
    [UnixTheory]
    [InlineData("v0.2.0\nv0.3.0\n", "0.3.1-develop.7")]
    [InlineData("v0.3.0\nv0.2.0", "0.3.1-develop.7")]
    [InlineData("", "0.0.1-develop.7")]
    [InlineData("v0.3.0\nv0.9.1-develop.4\nv9.0.0-rc-develop\n", "0.3.1-develop.7")]
    [InlineData("v0.3.0\nv1.2\n9.9.9\nv01.2.3\nv2.0.0+build\nv2.0.0 x\nvx.y.z\n\n", "0.3.1-develop.7")]
    [InlineData("v0.10.0\nv0.9.0\n", "0.10.1-develop.7")]
    [InlineData("v0.9.0\nv0.10.0\n", "0.10.1-develop.7")]
    [InlineData("v1.0.0\nv0.99.99\n", "1.0.1-develop.7")]
    [InlineData("v0.3.0\nv0.4.0-rc.1\n", "0.4.1-develop.7")]
    [InlineData("v0.3.0\nv9999999999.0.0\n", "0.3.1-develop.7")]
    public void Tags_GiveTheNextPatchAfterTheHighestRelease(string tags, string version)
    {
        (int code, string output, _) = ScriptRun.GitHubScript("develop-version.sh", "7", tags);

        Assert.Equal(0, code);
        Assert.Equal(version + "\n", output);
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("07")]
    [InlineData("x")]
    [InlineData("-1")]
    [InlineData("7\n8")]
    public void BadRunNumber_ExitsOneAndPrintsNothing(string run)
    {
        (int code, string output, _) = ScriptRun.GitHubScript("develop-version.sh", run, "v0.3.0\n");

        Assert.Equal(1, code);
        Assert.Equal("", output);
    }
}
