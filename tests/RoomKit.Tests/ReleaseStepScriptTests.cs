using System.Runtime.Versioning;

namespace RoomKit.Tests;

/// <summary>The <c>run:</c> blocks of <c>release.yml</c>'s event check, version, release and prune steps, run with
/// <c>/bin/bash -e</c> (as GitHub does), a fake <c>git</c> and <c>gh</c> first on <c>PATH</c>, copies of the scripts and
/// its own temp folder (deleted on dispose). The fake <c>gh</c> logs every call as <c>&lt;argument&gt;</c>s, one line
/// per call, prints a fixed listing and can fail the listing or the delete that names one text. Its refs API POST
/// exits <c>$FAKE_CREATE_EXIT</c>, and its tag read prints <c>$FAKE_REF</c> and exits <c>$FAKE_REF_EXIT</c>.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class ReleaseStepScriptTests : IDisposable
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherSha = "1123456789abcdef0123456789abcdef01234567";
    private const string Versions = "/users/someone/packages/nuget/RoomKit/versions";
    private const string Tags = "v0.3.1-develop.7\nv0.3.1-rc.1\nv0.3.2-develop.8\nv0.2.5-develop.1\nv0.3.1-develop.x\n";
    private const string Packages = "11 0.3.1-develop.7\n12 0.3.1\n13 0.3.0\n14 0.3.1-rc.1\n15 0.3.2-develop.8\n"
        + "16 0.2.5-develop.1\n17 0.3.1-develop.x\n18 v0.3.1-develop.7\n19\n20 *\n";
    private const string ListTags =
        "<release><list><--limit><1000><--json><tagName,isPrerelease><--jq><.[] | select(.isPrerelease) | .tagName>";
    private const string ListVersions = "<api><--paginate><" + Versions + "><--jq><.[] | [.id, .name] | @tsv>";

    private readonly string folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "roomkit-release-step-" + Guid.NewGuid().ToString("N"))).FullName;

    private readonly Dictionary<string, string> environment = new(StringComparer.Ordinal);

    public ReleaseStepScriptTests()
    {
        string scripts = Directory.CreateDirectory(Path.Combine(folder, ".github", "scripts")).FullName;
        foreach (string file in Directory.GetFiles(Path.Combine(RepoCopy.RepoFolder(), ".github", "scripts"), "*.sh"))
        {
            File.Copy(file, Path.Combine(scripts, Path.GetFileName(file)));
        }

        string bin = Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName;
        Fake(
            bin,
            "git",
            "case \"$1\" in\n"
            + "  rev-parse) printf '%s\\n' \"$FAKE_HEAD\" ;;\n"
            + "  merge-base) exit \"$FAKE_MERGE_BASE\" ;;\n"
            + "  tag)\n"
            + "    if [ \"$3\" = 'v*' ]; then printf '%s' \"$FAKE_TAGS\"; exit 0; fi\n"
            + "    printf '%s' \"$FAKE_TAGS\" | grep -Fx -e \"$3\"\n"
            + "    exit \"$FAKE_TAG_EXIT\" ;;\n"
            + "  *) exit 99 ;;\n"
            + "esac\n");
        Fake(
            bin,
            "gh",
            "{ for argument in \"$@\"; do printf '<%s>' \"$argument\"; done; echo; } >> \"$FAKE_DIR/calls\"\n"
            + "case \" $* \" in\n"
            + "  *' POST '*)\n"
            + "    exit \"$FAKE_CREATE_EXIT\" ;;\n"
            + "  */git/ref/tags/*)\n"
            + "    printf '%s\\n' \"$FAKE_REF\"\n"
            + "    exit \"$FAKE_REF_EXIT\" ;;\n"
            + "  *' list '* | *' --paginate '*)\n"
            + "    printf '%s' \"$FAKE_LIST\"\n"
            + "    exit \"$FAKE_LIST_EXIT\" ;;\n"
            + "  *' delete '* | *' DELETE '*)\n"
            + "    case \"$*\" in *\"$FAKE_FAIL\"*) exit 1 ;; esac ;;\n"
            + "esac\n");
        environment["PATH"] = bin + ":/usr/bin:/bin";
        environment["FAKE_DIR"] = folder;
        environment["FAKE_HEAD"] = Sha;
        environment["FAKE_MERGE_BASE"] = "0";
        environment["FAKE_TAGS"] = "v0.2.0\nv0.3.0\n";
        environment["FAKE_TAG_EXIT"] = "0";
        environment["FAKE_LIST"] = "";
        environment["FAKE_LIST_EXIT"] = "0";
        environment["FAKE_FAIL"] = "no such text";
        environment["FAKE_CREATE_EXIT"] = "0";
        environment["FAKE_REF"] = "";
        environment["FAKE_REF_EXIT"] = "0";
        environment["GITHUB_OUTPUT"] = Path.Combine(folder, "output");
        environment["GITHUB_REPOSITORY"] = "someone/roomkit";
        environment["GITHUB_REPOSITORY_OWNER"] = "someone";
        environment["GH_TOKEN"] = "dummy-token";
    }

    [UnixFact]
    public void CheckTheEvent_PushToDevelop_IsAccepted()
    {
        Push();

        Assert.Equal((0, ""), CheckTheEvent());
    }

    [UnixFact]
    public void CheckTheEvent_PushToAnotherRef_IsRefused()
    {
        Push();
        environment["GITHUB_REF"] = "refs/heads/main";

        Assert.Equal((1, "Prereleases are made only for pushes to develop\n"), CheckTheEvent());
    }

    [UnixFact]
    public void CheckTheEvent_PushWithAnUpperCaseSha_IsRefused()
    {
        Push();
        environment["GITHUB_SHA"] = environment["FAKE_HEAD"] = Sha.ToUpperInvariant();

        Assert.Equal((1, "The pushed commit is not a lowercase hex commit id\n"), CheckTheEvent());
    }

    [UnixFact]
    public void CheckTheEvent_PushWithAShortSha_IsRefused()
    {
        Push();
        environment["GITHUB_SHA"] = environment["FAKE_HEAD"] = Sha[..39];

        Assert.Equal((1, "The pushed commit is not 40 characters long\n"), CheckTheEvent());
    }

    [UnixFact]
    public void CheckTheEvent_PushWithAnotherHead_IsRefused()
    {
        Push();
        environment["FAKE_HEAD"] = OtherSha;

        Assert.Equal((1, "The checked-out commit is not the pushed commit\n"), CheckTheEvent());
    }

    [UnixTheory]
    [InlineData("workflow_dispatch")]
    [InlineData("")]
    public void CheckTheEvent_AnotherEvent_IsRefused(string name)
    {
        Push();
        environment["GITHUB_EVENT_NAME"] = name;

        Assert.Equal((1, "Only a push to develop or a merged release pull request makes a release\n"), CheckTheEvent());
    }

    [UnixTheory]
    [InlineData("", "", "")]
    [InlineData("PR_MERGED", "false", "Pull request is not merged; nothing to release")]
    [InlineData("PR_HEAD_REF", "main", "Release pull requests must come from develop")]
    [InlineData("PR_HEAD_REPO", "other/roomkit", "Release pull requests must come from this repository")]
    [InlineData("MERGE_SHA", "", "The merge commit is not a lowercase hex commit id")]
    [InlineData("MERGE_SHA", "0123", "The merge commit is not 40 characters long")]
    [InlineData("MERGE_SHA", OtherSha, "The checked-out commit is not the merge commit")]
    [InlineData("FAKE_MERGE_BASE", "1", "The merge commit is not on main")]
    public void CheckTheEvent_PullRequest_KeepsItsChecks(string name, string value, string refusal)
    {
        PullRequest();
        if (name.Length > 0)
        {
            environment[name] = value;
        }

        Assert.Equal(refusal.Length == 0 ? (0, "") : (1, refusal + "\n"), CheckTheEvent());
    }

    [UnixFact]
    public void Version_Push_IsTheDevelopVersionAndThePushedCommit()
    {
        Push();

        Assert.Equal(0, Run("version", "Version").Code);
        Assert.Equal("RELEASE_VERSION=0.3.1-develop.7\nRELEASE_TARGET=" + Sha + "\n", Output());
    }

    [UnixFact]
    public void Version_PushWithABadRunNumber_FailsWithNoOutput()
    {
        Push();
        environment["GITHUB_RUN_NUMBER"] = "07";

        Assert.Equal(1, Run("version", "Version").Code);
        Assert.Equal("", Output());
    }

    [UnixFact]
    public void Version_PushWhoseTagAlreadyExists_IsRefusedWithNoOutput()
    {
        Push();
        environment["FAKE_TAGS"] += "v0.3.1-develop.7\n";

        (int code, _, string error) = Run("version", "Version");

        Assert.Equal((1, "The tag v0.3.1-develop.7 already exists\n"), (code, error));
        Assert.Equal("", Output());
    }

    [UnixTheory]
    [InlineData("v0.3.1-develop.70\n")]
    [InlineData("v0.3.1-develop.6\n")]
    public void Version_PushWithASimilarTag_IsAccepted(string tag)
    {
        Push();
        environment["FAKE_TAGS"] += tag;

        Assert.Equal(0, Run("version", "Version").Code);
        Assert.Equal("RELEASE_VERSION=0.3.1-develop.7\nRELEASE_TARGET=" + Sha + "\n", Output());
    }

    [UnixFact]
    public void Version_PushWhoseTagCheckFails_FailsWithNoOutput()
    {
        Push();
        environment["FAKE_TAG_EXIT"] = "1";

        Assert.Equal(1, Run("version", "Version").Code);
        Assert.Equal("", Output());
    }

    [UnixFact]
    public void Version_PullRequest_IsTheTitleVersionAndTheMergeCommit()
    {
        PullRequest();
        environment["GITHUB_SHA"] = OtherSha;

        Assert.Equal(0, Run("version", "Version").Code);
        Assert.Equal("RELEASE_VERSION=0.4.0\nRELEASE_TARGET=" + Sha + "\n", Output());
    }

    [UnixFact]
    public void Version_PullRequestWithADevelopTitle_FailsWithNoOutput()
    {
        PullRequest();
        environment["PR_TITLE"] = "release v0.4.0-develop.7";

        Assert.Equal(1, Run("version", "Version").Code);
        Assert.Equal("", Output());
    }

    [UnixTheory]
    [InlineData("0.3.1-develop.7", "<--prerelease>")]
    [InlineData("0.3.1", "")]
    public void CreateGitHubRelease_PassesPrereleaseOnlyForAPrerelease(string version, string flag)
    {
        environment["RELEASE_VERSION"] = version;
        environment["RELEASE_TARGET"] = Sha;

        Assert.Equal(0, Run("release", "Create GitHub release").Code);
        Assert.Equal([CreateTag(version), CreateRelease(version, flag)], Calls());
    }

    [UnixFact]
    public void CreateGitHubRelease_TagPushedOnAnotherCommitAfterTheVersionJob_IsRefused()
    {
        Push();
        Assert.Equal(0, Run("version", "Version").Code);
        foreach (string line in Output().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = line.Split('=', 2);
            environment[pair[0]] = pair[1];
        }

        environment["FAKE_CREATE_EXIT"] = "1";
        environment["FAKE_REF"] = "commit " + OtherSha;

        (int code, _, string error) = Run("release", "Create GitHub release");

        Assert.Equal((1, "The tag v0.3.1-develop.7 is on " + OtherSha + ", not on " + Sha + "\n"), (code, error));
        Assert.Equal([CreateTag("0.3.1-develop.7"), ReadTag("0.3.1-develop.7")], Calls());
    }

    [UnixFact]
    public void CreateGitHubRelease_TagAlreadyOnTheTarget_GoesOnToTheRelease()
    {
        environment["RELEASE_VERSION"] = "0.3.1";
        environment["RELEASE_TARGET"] = Sha;
        environment["FAKE_CREATE_EXIT"] = "1";
        environment["FAKE_REF"] = "commit " + Sha;

        Assert.Equal(0, Run("release", "Create GitHub release").Code);
        Assert.Equal([CreateTag("0.3.1"), ReadTag("0.3.1"), CreateRelease("0.3.1", "")], Calls());
    }

    [UnixFact]
    public void CreateGitHubRelease_FailedCreateAndFailedRead_StopsBeforeTheRelease()
    {
        environment["RELEASE_VERSION"] = "0.3.1";
        environment["RELEASE_TARGET"] = Sha;
        environment["FAKE_CREATE_EXIT"] = "1";
        environment["FAKE_REF"] = "commit " + Sha;
        environment["FAKE_REF_EXIT"] = "1";

        Assert.NotEqual(0, Run("release", "Create GitHub release").Code);
        Assert.Equal([CreateTag("0.3.1"), ReadTag("0.3.1")], Calls());
    }

    [UnixFact]
    public void CreateGitHubRelease_AnnotatedTag_IsRefusedWithItsObjectSha()
    {
        environment["RELEASE_VERSION"] = "0.3.1";
        environment["RELEASE_TARGET"] = Sha;
        environment["FAKE_CREATE_EXIT"] = "1";
        environment["FAKE_REF"] = "tag " + Sha;

        (int code, _, string error) = Run("release", "Create GitHub release");

        Assert.Equal((1, "The tag v0.3.1 is on " + Sha + ", not on " + Sha + "\n"), (code, error));
        Assert.Equal([CreateTag("0.3.1"), ReadTag("0.3.1")], Calls());
    }

    [UnixFact]
    public void Prune_AfterARelease_DeletesExactlyTheOldPrereleases()
    {
        Assert.Equal(0, Prune("0.3.1", Tags).Code);
        Assert.Equal([ListTags, DeleteTag("v0.3.1-develop.7"), DeleteTag("v0.2.5-develop.1")], Calls());
    }

    [UnixFact]
    public void Prune_FailedDelete_WarnsAndDeletesTheRest()
    {
        environment["FAKE_FAIL"] = "v0.3.1-develop.7";

        (int code, string output, _) = Prune("0.3.1", Tags);

        Assert.Equal(0, code);
        Assert.Contains("::warning::Could not delete prerelease v0.3.1-develop.7\n", output, StringComparison.Ordinal);
        Assert.Equal([ListTags, DeleteTag("v0.3.1-develop.7"), DeleteTag("v0.2.5-develop.1")], Calls());
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("v0.3.1-develop.7\nv0.2.5-develop.1\n")]
    public void Prune_FailedListing_ExitsNonZeroAndDeletesNothing(string printed)
    {
        environment["FAKE_LIST_EXIT"] = "1";

        Assert.NotEqual(0, Prune("0.3.1", printed).Code);
        Assert.Equal([ListTags], Calls());
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("v0.3.1-rc.1\nv0.3.2-develop.8\n")]
    public void Prune_NothingOld_DeletesNothing(string tags)
    {
        Assert.Equal(0, Prune("0.3.1", tags).Code);
        Assert.Equal([ListTags], Calls());
    }

    [UnixTheory]
    [InlineData("0.3.1-develop.7")]
    [InlineData("0.3.1-rc.1")]
    public void BothPrunes_AfterAPrerelease_CallNoGh(string version)
    {
        Assert.Equal(0, Prune(version, Tags).Code);
        Assert.Equal(0, PrunePackages(version, Packages).Code);
        Assert.Empty(Calls());
    }

    [UnixTheory]
    [InlineData(" ")]
    [InlineData("\t")]
    public void PrunePackages_AfterARelease_DeletesExactlyTheOldPrereleaseVersions(string separator)
    {
        string listing = Packages.Replace(" ", separator, StringComparison.Ordinal);

        Assert.Equal(0, PrunePackages("0.3.1", listing).Code);
        Assert.Equal([ListVersions, DeleteVersion("11"), DeleteVersion("16")], Calls());
    }

    [UnixFact]
    public void PrunePackages_FailedDelete_WarnsAndDeletesTheRest()
    {
        environment["FAKE_FAIL"] = "/11";

        (int code, string output, _) = PrunePackages("0.3.1", Packages);

        Assert.Equal(0, code);
        Assert.Contains("::warning::Could not delete package version 0.3.1-develop.7\n", output, StringComparison.Ordinal);
        Assert.Equal([ListVersions, DeleteVersion("11"), DeleteVersion("16")], Calls());
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("11 0.3.1-develop.7\n16 0.2.5-develop.1\n")]
    public void PrunePackages_FailedListing_ExitsNonZeroAndDeletesNothing(string printed)
    {
        environment["FAKE_LIST_EXIT"] = "1";

        Assert.NotEqual(0, PrunePackages("0.3.1", printed).Code);
        Assert.Equal([ListVersions], Calls());
    }

    [UnixTheory]
    [InlineData("1x")]
    [InlineData("../../../user")]
    [InlineData("-1")]
    [InlineData("1/2")]
    [InlineData("\u0661")]
    public void PrunePackages_IdThatIsNotAllDigits_IsNeverUsed(string id)
    {
        Assert.Equal(0, PrunePackages("0.3.1", id + " 0.3.1-develop.7\n16 0.2.5-develop.1\n").Code);
        Assert.Equal([ListVersions, DeleteVersion("16")], Calls());
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("13 0.3.0\n15 0.3.2-develop.8\n19\n")]
    public void PrunePackages_NothingOld_DeletesNothing(string listing)
    {
        Assert.Equal(0, PrunePackages("0.3.1", listing).Code);
        Assert.Equal([ListVersions], Calls());
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string CreateTag(string version) =>
        "<api><--method><POST><repos/someone/roomkit/git/refs><-f><ref=refs/tags/v" + version + "><-f><sha=" + Sha + ">";

    private static string ReadTag(string version) =>
        "<api><repos/someone/roomkit/git/ref/tags/v" + version + "><--jq><.object.type + \" \" + .object.sha>";

    private static string CreateRelease(string version, string flag) =>
        "<release><create><v" + version + "><dist/RoomKit." + version + ".nupkg><dist/SHA256SUMS><--title><RoomKit "
            + version + "><--generate-notes><--target><" + Sha + "><--verify-tag>" + flag;

    private static string DeleteTag(string tag) => "<release><delete><" + tag + "><--cleanup-tag><--yes>";

    private static string DeleteVersion(string id) => "<api><--method><DELETE><" + Versions + "/" + id + ">";

    private static void Fake(string bin, string name, string body)
    {
        string file = Path.Combine(bin, name);
        File.WriteAllText(file, "#!/bin/sh\n" + body);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private void Push()
    {
        environment["GITHUB_EVENT_NAME"] = "push";
        environment["GITHUB_REF"] = "refs/heads/develop";
        environment["GITHUB_SHA"] = Sha;
        environment["GITHUB_RUN_NUMBER"] = "7";
    }

    private void PullRequest()
    {
        environment["GITHUB_EVENT_NAME"] = "pull_request";
        environment["PR_TITLE"] = "release v0.4.0";
        environment["PR_MERGED"] = "true";
        environment["PR_HEAD_REF"] = "develop";
        environment["PR_HEAD_REPO"] = "someone/roomkit";
        environment["MERGE_SHA"] = Sha;
    }

    private (int Code, string Error) CheckTheEvent()
    {
        (int code, _, string error) = Run("version", "Check the event");
        return (code, error);
    }

    private (int Code, string Output, string Error) Prune(string version, string tags)
    {
        environment["RELEASE_VERSION"] = version;
        environment["FAKE_LIST"] = tags;
        return Run("prune", "Prune old prereleases");
    }

    private (int Code, string Output, string Error) PrunePackages(string version, string packages)
    {
        environment["RELEASE_VERSION"] = version;
        environment["FAKE_LIST"] = packages;
        return Run("prune-packages", "Prune old prerelease packages");
    }

    private string Output()
    {
        string file = Path.Combine(folder, "output");
        return File.Exists(file) ? File.ReadAllText(file) : "";
    }

    private string[] Calls()
    {
        string file = Path.Combine(folder, "calls");
        return File.Exists(file) ? File.ReadAllLines(file) : [];
    }

    private (int Code, string Output, string Error) Run(string job, string step)
    {
        string script = Path.Combine(folder, "step.sh");
        File.WriteAllText(script, StepScript(job, step));
        return ScriptRun.Run("/bin/bash", ["-e", script], folder, environment, "");
    }

    /// <summary>The <c>run: |</c> block of step <paramref name="step"/> in job <paramref name="job"/>, with its
    /// ten-space YAML indent removed.</summary>
    private static string StepScript(string job, string step)
    {
        string[] lines = File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), ".github", "workflows", "release.yml"))
            .Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int start = Array.IndexOf(lines, "  " + job + ":");
        Assert.True(start >= 0, "missing job " + job);
        int name = Array.IndexOf(lines, "      - name: " + step, start);
        Assert.True(name > start, "missing step " + step);
        int run = Array.IndexOf(lines, "        run: |", name);
        Assert.True(run > name, "missing run: | in step " + step);
        IEnumerable<string> body = lines.Skip(run + 1)
            .TakeWhile(line => line.Length == 0 || line.StartsWith("          ", StringComparison.Ordinal))
            .Select(line => line.Length == 0 ? line : line[10..]);
        return string.Join("\n", body).TrimEnd('\n') + "\n";
    }
}
