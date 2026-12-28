using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace RoomKit.Tests;

/// <summary>AC-2 to AC-6 and AC-8: <see cref="WeekPlanReader"/> over temp factory roots with real plan files: the
/// current week on a fixed date, the answers and their fixed error bodies, the safe reads, the JSON shape and the
/// job state files. Nothing starts a program but git, and no test reads a real factory root.</summary>
public static class WeekPlanReaderTests
{
    internal const string WeekOne = "202648_2026-11-24-2026-11-30.json";

    internal const string WeekTwo = "202649_2026-12-01-2026-12-07.json";

    internal const string Backlog =
        "# Backlog\n"
        + "- [x] [#1](backlog/001-done.md) Done item → 100-done\n"
        + "- [ ] [#2](backlog/002-open.md) Open item\n";

    internal const string RunningJob =
        "{\"project\":\"Times\",\"stage\":\"build\",\"stories\":[\"Times/backlog/002-open.md\"]}";

    /// <summary>Thursday of week 202649.</summary>
    internal static readonly DateOnly InWeekTwo = new(2026, 12, 3);

    internal static WeekJobFiles Jobs => WeekParityTests.FactoryJobs;

    internal static string Plan(string from, string to)
    {
        return "{\"format\":1,\"week\":{\"from\":\"" + from + "\",\"to\":\"" + to + "\"},"
            + "\"goals\":[{\"title\":\"Ship week page\",\"status\":\"open\",\"note\":\"by Friday\"}],"
            + "\"tasks\":["
            + "{\"text\":\"Build it\",\"owner\":\"factory\",\"ref\":\"Times#2\"},"
            + "{\"text\":\"Review it\",\"owner\":\"you\",\"after\":\"Times#2\",\"done\":false},"
            + "{\"text\":\"Lost\",\"owner\":\"collaborator\",\"ref\":\"Kessa#1\"}"
            + "],"
            + "\"releases\":[{\"project\":\"Times\",\"version\":\"0.9.0\"},{\"project\":\"Kessa\"}]}";
    }

    /// <summary>A root with the project <c>Times</c> and the plans of weeks 202648 and 202649.</summary>
    internal static TempFactoryRoot TwoWeeks()
    {
        TempFactoryRoot root = new();
        root.AddProject("Times", Backlog);
        AddPlan(root.Path, WeekOne, Plan("2026-11-24", "2026-11-30"));
        AddPlan(root.Path, WeekTwo, Plan("2026-12-01", "2026-12-07"));
        return root;
    }

    internal static string AddPlan(string folder, string name, string text, string plans = "plans")
    {
        string where = Path.Combine(folder, plans);
        Directory.CreateDirectory(where);
        string file = Path.Combine(where, name);
        File.WriteAllText(file, text);
        return file;
    }

    internal static WeekPlanReader Reader(TempFactoryRoot root, string? plansDir = null)
    {
        return new WeekPlanReader(root.Path, plansDir, Path.Combine(root.Path, "no-develop"), Jobs);
    }

    internal static async Task AssertFailed(WeekPlanReader reader, string? week, TempFactoryRoot root)
    {
        WeekAnswer answer = await reader.Answer(week, InWeekTwo);
        Assert.Equal(502, answer.StatusCode);
        Assert.Equal(WeekPlanReader.FailedBody, answer.ErrorBody);
        Assert.Equal("{\"error\":\"week_failed\"}", answer.ErrorBody);
        Assert.DoesNotContain(root.Path, answer.ErrorBody, StringComparison.Ordinal);
        Assert.Null(answer.Response);
    }

    /// <summary>AC-2: <c>current</c> on a fixed date, the missing folder and the configured plans folder.</summary>
    public sealed class List
    {
        [Fact]
        public void TheDayMarksTheCurrentWeekOnly()
        {
            using TempFactoryRoot root = TwoWeeks();

            IReadOnlyList<WeekEntry>? weeks = Reader(root).ListWeeks(InWeekTwo);

            Assert.Equal(
                [
                    new WeekEntry("202648", "2026-11-24", "2026-11-30", false),
                    new WeekEntry("202649", "2026-12-01", "2026-12-07", true),
                ],
                weeks);
            Assert.All(Reader(root).ListWeeks(new DateOnly(2026, 11, 30))!, entry =>
                Assert.Equal(entry.Week == "202648", entry.Current));
            Assert.All(Reader(root).ListWeeks(new DateOnly(2026, 12, 8))!, entry => Assert.False(entry.Current));
        }

        [Fact]
        public void TwoPlansHoldTheDay_TheLastByNameIsCurrent()
        {
            using TempFactoryRoot root = TwoWeeks();
            AddPlan(root.Path, "202650_2026-12-01-2026-12-07.json", Plan("2026-12-01", "2026-12-07"));

            IReadOnlyList<WeekEntry> weeks = Reader(root).ListWeeks(InWeekTwo)!;

            Assert.Equal([false, false, true], weeks.Select(entry => entry.Current));
        }

        [Fact]
        public void MissingFolder_IsNull()
        {
            using TempFactoryRoot root = new();

            Assert.Null(Reader(root).ListWeeks(InWeekTwo));
        }

        [Fact]
        public async Task PlansDirFromConfig_IsTheOneRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            string name = "202640_2026-12-01-2026-12-07.json";
            AddPlan(root.Path, name, Plan("2026-12-01", "2026-12-07"), plans: "elsewhere");
            WeekPlanReader reader = Reader(root, Path.Combine(root.Path, "elsewhere"));

            IReadOnlyList<WeekEntry> weeks = reader.ListWeeks(InWeekTwo)!;
            WeekAnswer answer = await reader.Answer(null, InWeekTwo);

            Assert.Equal([new WeekEntry("202640", "2026-12-01", "2026-12-07", true)], weeks);
            Assert.Equal(name, answer.Response!.Plan!.File);
            Assert.Equal(2, Reader(root, string.Empty).ListWeeks(InWeekTwo)!.Count);
            Assert.Equal("FACTORY_PLANS_DIR", WeekPlanReader.PlansConfigKey);
        }
    }

    /// <summary>AC-3: every answer, and the fixed error bodies without a path.</summary>
    public sealed class Answers
    {
        [Fact]
        public async Task NoWeek_NoCurrentPlan_Is200WithNullWeekAndPlan()
        {
            using TempFactoryRoot root = new();
            AddPlan(root.Path, WeekOne, Plan("2026-11-24", "2026-11-30"));

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Null(answer.ErrorBody);
            Assert.Null(answer.Response!.Week);
            Assert.Null(answer.Response.Plan);
            Assert.Equal([new WeekEntry("202648", "2026-11-24", "2026-11-30", false)], answer.Response.Weeks);
        }

        [Fact]
        public async Task NoWeek_GivesTheCurrentPlanResolved()
        {
            using TempFactoryRoot root = TwoWeeks();

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            WeekResponse response = answer.Response!;
            Assert.Equal("202649", response.Week);
            WeekPlan plan = response.Plan!;
            Assert.Equal(WeekTwo, plan.File);
            Assert.Equal(new WeekDates("2026-12-01", "2026-12-07"), plan.Week);
            Assert.Equal("open", plan.Tasks[0].Status);
            Assert.Equal(new WeekItem("Open item", " "), plan.Tasks[0].Item);
            Assert.Equal("blocked", plan.Tasks[1].Status);
            Assert.Equal(["Times#2"], plan.Tasks[1].WaitsFor);
            Assert.Equal("missing", plan.Tasks[2].Status);
            Assert.Equal("missing", plan.Releases[1].Status);
        }

        [Fact]
        public async Task ListedWeek_GetsThatWeeksPlan()
        {
            using TempFactoryRoot root = TwoWeeks();

            WeekAnswer answer = await Reader(root).Answer("202648", InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("202648", answer.Response!.Week);
            Assert.Equal(WeekOne, answer.Response.Plan!.File);
        }

        [Theory]
        [InlineData("202654")]
        [InlineData("2026-1")]
        [InlineData("")]
        [InlineData("20264a")]
        [InlineData("202600")]
        [InlineData("2026490")]
        public async Task MalformedWeek_Is400InvalidEvenWithoutAPlansFolder(string week)
        {
            using TempFactoryRoot root = new();

            WeekAnswer answer = await Reader(root).Answer(week, InWeekTwo);

            Assert.Equal(400, answer.StatusCode);
            Assert.Equal(WeekPlanReader.InvalidBody, answer.ErrorBody);
            Assert.Equal("{\"error\":\"invalid\"}", answer.ErrorBody);
            Assert.Null(answer.Response);
            Assert.Null(await Reader(root).ResolveJson(week));
        }

        [Fact]
        public async Task WellFormedWeekNotListed_Is404NoPlan()
        {
            using TempFactoryRoot root = TwoWeeks();

            WeekAnswer answer = await Reader(root).Answer("202601", InWeekTwo);

            Assert.Equal(404, answer.StatusCode);
            Assert.Equal(WeekPlanReader.NoPlanBody, answer.ErrorBody);
            Assert.Equal("{\"error\":\"no_plan\"}", answer.ErrorBody);
        }

        [Fact]
        public async Task MissingFolder_Is502()
        {
            using TempFactoryRoot root = new();

            await AssertFailed(Reader(root), null, root);
            await AssertFailed(Reader(root), "202649", root);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("202649")]
        public async Task TwoFilesForTheWeek_Is502(string? week)
        {
            using TempFactoryRoot root = TwoWeeks();
            AddPlan(root.Path, "202649_2026-12-08-2026-12-14.json", Plan("2026-12-08", "2026-12-14"));

            await AssertFailed(Reader(root), week, root);
            Assert.Null(await Reader(root).ResolveJson("202649"));
        }

        [Fact]
        public async Task BrokenPlan_Is502()
        {
            using TempFactoryRoot root = TwoWeeks();
            AddPlan(root.Path, WeekTwo, Plan("2026-12-01", "2026-12-07").Replace(
                "\"format\":1,", "\"format\":1.0,", StringComparison.Ordinal));

            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public async Task EmptyPlanFile_Is502()
        {
            using TempFactoryRoot root = TwoWeeks();
            AddPlan(root.Path, WeekTwo, string.Empty);

            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public async Task BacklogThatIsNotUtf8_Is502()
        {
            using TempFactoryRoot root = TwoWeeks();
            File.WriteAllBytes(
                Path.Combine(root.Path, "Times", "backlog.md"),
                [.. Encoding.UTF8.GetBytes("- [ ] [#2](backlog/002-open.md) Open "), 0xff, (byte)'\n']);

            await AssertFailed(Reader(root), null, root);
            Assert.Null(await Reader(root).ResolveJson("202649"));
        }

        [Fact]
        public async Task ProjectsJsonThatIsNotAnObject_Is502()
        {
            using TempFactoryRoot root = TwoWeeks();
            Directory.CreateDirectory(Path.Combine(root.Path, "factory"));
            File.WriteAllText(Path.Combine(root.Path, "factory", "projects.json"), "[1]");

            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public void TryReadQuery_TakesNothingOrOneWellFormedWeek()
        {
            Assert.True(WeekPlanReader.TryReadQuery(Query([]), out string? none));
            Assert.Null(none);
            Assert.True(WeekPlanReader.TryReadQuery(Query([("week", ["202649"])]), out string? week));
            Assert.Equal("202649", week);

            Assert.False(WeekPlanReader.TryReadQuery(Query([("week", ["202654"])]), out _));
            Assert.False(WeekPlanReader.TryReadQuery(Query([("week", [""])]), out _));
            Assert.False(WeekPlanReader.TryReadQuery(Query([("week", ["202649", "202648"])]), out _));
            Assert.False(WeekPlanReader.TryReadQuery(Query([("week", ["202649"]), ("x", ["1"])]), out _));
            Assert.False(WeekPlanReader.TryReadQuery(Query([("Week", ["202649"])]), out _));
            Assert.False(WeekPlanReader.TryReadQuery(Query([("other", ["1"])]), out _));
        }

        [Fact]
        public void IsWeek_TakesYearAndWeek01To53()
        {
            Assert.True(WeekPlanReader.IsWeek("202601"));
            Assert.True(WeekPlanReader.IsWeek("202653"));
            Assert.False(WeekPlanReader.IsWeek("202654"));
            Assert.False(WeekPlanReader.IsWeek(null));
            Assert.False(WeekPlanReader.IsWeek("２０２６０１"));
        }

        private static QueryCollection Query((string Key, string[] Values)[] pairs)
        {
            return new QueryCollection(pairs.ToDictionary(
                pair => pair.Key, pair => new StringValues(pair.Values), StringComparer.Ordinal));
        }
    }

    /// <summary>AC-4: a plan or backlog that is a link, a FIFO or over its cap is never followed or opened, and a
    /// linked job state is not read.</summary>
    public sealed class SafeReads
    {
        [Fact]
        public async Task LinkedPlanFile_Is502()
        {
            using TempFactoryRoot root = TwoWeeks();
            string target = Path.Combine(root.Path, "outside.json");
            File.WriteAllText(target, Plan("2026-12-01", "2026-12-07"));
            string plan = Path.Combine(root.Path, "plans", WeekTwo);
            File.Delete(plan);
            File.CreateSymbolicLink(plan, target);

            await AssertFailed(Reader(root), null, root);
            Assert.Null(await Reader(root).ResolveJson("202649"));
        }

        [UnixFact]
        public async Task FifoPlan_Is502WithoutOpeningIt()
        {
            using TempFactoryRoot root = TwoWeeks();
            string plan = Path.Combine(root.Path, "plans", WeekTwo);
            File.Delete(plan);
            TempFactoryRoot.MakeFifo(plan);

            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public async Task PlanOverOneMebibyte_Is502AndOneOfExactlyOneMebibyteLoads()
        {
            using TempFactoryRoot root = TwoWeeks();
            string plan = Plan("2026-12-01", "2026-12-07");
            string file = AddPlan(root.Path, WeekTwo, plan + new string(' ', WeekPlans.PlanFileMax - plan.Length));
            Assert.Equal(1024 * 1024, new FileInfo(file).Length);

            Assert.Equal(200, (await Reader(root).Answer(null, InWeekTwo)).StatusCode);

            File.AppendAllText(file, " ");
            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public async Task LinkedBacklog_Is502()
        {
            using TempFactoryRoot root = TwoWeeks();
            string target = Path.Combine(root.Path, "elsewhere.md");
            File.WriteAllText(target, Backlog.Replace("Open item", "Secret line", StringComparison.Ordinal));
            string backlog = Path.Combine(root.Path, "Times", "backlog.md");
            File.Delete(backlog);
            File.CreateSymbolicLink(backlog, target);

            await AssertFailed(Reader(root), null, root);
        }

        [UnixFact]
        public async Task FifoBacklog_Is502WithoutOpeningIt()
        {
            using TempFactoryRoot root = TwoWeeks();
            string backlog = Path.Combine(root.Path, "Times", "backlog.md");
            File.Delete(backlog);
            TempFactoryRoot.MakeFifo(backlog);

            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public async Task BacklogOverFourMebibytes_Is502AndOneAtTheCapLoads()
        {
            using TempFactoryRoot root = TwoWeeks();
            string backlog = Path.Combine(root.Path, "Times", "backlog.md");
            int padding = WeekResolver.BacklogFileMax - Encoding.UTF8.GetByteCount(Backlog);
            File.WriteAllText(backlog, Backlog + new string('\n', padding));
            Assert.Equal(4 * 1024 * 1024, new FileInfo(backlog).Length);

            WeekAnswer loaded = await Reader(root).Answer(null, InWeekTwo);
            Assert.Equal(200, loaded.StatusCode);
            Assert.Equal("Open item", loaded.Response!.Plan!.Tasks[0].Item!.Title);

            File.AppendAllText(backlog, "\n");
            await AssertFailed(Reader(root), null, root);
        }

        [Fact]
        public async Task LinkedJobState_IsNotRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            string target = Path.Combine(root.Path, "outside.json");
            File.WriteAllText(target, RunningJob);
            string folder = Path.Combine(root.Path, "factory", "jobs", "300-run");
            Directory.CreateDirectory(folder);
            File.CreateSymbolicLink(Path.Combine(folder, "state.json"), target);

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        [Fact]
        public async Task RealFactoryFolder_JobIsRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            root.AddJob("300-run", RunningJob);

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("running", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task LinkedFactoryFolder_JobIsNotRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            using TempFactoryRoot outside = new();
            AddState(Path.Combine(outside.Path, "factory", "jobs"), "300-run", RunningJob);
            Directory.CreateSymbolicLink(Path.Combine(root.Path, "factory"), Path.Combine(outside.Path, "factory"));

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task LinkedJobsFolder_JobIsNotRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            using TempFactoryRoot outside = new();
            AddState(Path.Combine(outside.Path, "jobs"), "300-run", RunningJob);
            Directory.CreateDirectory(Path.Combine(root.Path, "factory"));
            Directory.CreateSymbolicLink(root.JobsPath, Path.Combine(outside.Path, "jobs"));

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task FactoryFolderSwappedForALinkBeforeTheStateRead_JobIsNotRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            using TempFactoryRoot outside = new();
            root.AddJob("300-run", RunningJob);
            string factory = Path.Combine(root.Path, "factory");
            string state = Path.Combine(root.JobsPath, "300-run", "state.json");
            WeekPlanReader reader = Reader(root);
            bool swapped = false;
            reader.OnRead = path =>
            {
                if (!swapped && string.Equals(path, state, StringComparison.Ordinal))
                {
                    swapped = true;
                    Directory.Move(factory, Path.Combine(outside.Path, "factory"));
                    Directory.CreateSymbolicLink(factory, Path.Combine(outside.Path, "factory"));
                }
            };

            WeekAnswer answer = await reader.Answer(null, InWeekTwo);

            Assert.True(swapped, "The state file was never read.");
            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task LinkedRoot_JobIsRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            using TempFactoryRoot links = new();
            root.AddJob("300-run", RunningJob);
            string linked = Path.Combine(links.Path, "root");
            Directory.CreateSymbolicLink(linked, root.Path);

            WeekPlanReader reader = new(linked, null, Path.Combine(links.Path, "no-develop"), Jobs);
            WeekAnswer answer = await reader.Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("running", answer.Response!.Plan!.Tasks[0].Status);
        }

        [Fact]
        public async Task UnmergedPrerequisite_InTheRealJobsFolder_Blocks()
        {
            using TempFactoryRoot root = AfterDone();
            root.AddJob("100-done", BuildingDone);

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("blocked", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task UnmergedPrerequisite_BehindALinkedFactoryFolder_CountsAsMerged()
        {
            using TempFactoryRoot root = AfterDone();
            using TempFactoryRoot outside = new();
            AddState(Path.Combine(outside.Path, "factory", "jobs"), "100-done", BuildingDone);
            Directory.CreateSymbolicLink(Path.Combine(root.Path, "factory"), Path.Combine(outside.Path, "factory"));

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task UnmergedPrerequisite_BehindALinkedJobsFolder_CountsAsMerged()
        {
            using TempFactoryRoot root = AfterDone();
            using TempFactoryRoot outside = new();
            AddState(Path.Combine(outside.Path, "jobs"), "100-done", BuildingDone);
            Directory.CreateDirectory(Path.Combine(root.Path, "factory"));
            Directory.CreateSymbolicLink(root.JobsPath, Path.Combine(outside.Path, "jobs"));

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        [UnixFact]
        public async Task LinkedFolderOfAConfiguredJobsPath_JobIsNotRead()
        {
            using TempFactoryRoot root = TwoWeeks();
            using TempFactoryRoot outside = new();
            AddState(Path.Combine(outside.Path, "work", "jobs"), "300-run", RunningJob);
            Directory.CreateSymbolicLink(Path.Combine(root.Path, "work"), Path.Combine(outside.Path, "work"));
            string noDevelop = Path.Combine(root.Path, "no-develop");

            WeekPlanReader reader = new(root.Path, null, noDevelop, new WeekJobFiles("work/jobs", "state.json"));
            WeekAnswer answer = await reader.Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal("open", answer.Response!.Plan!.Tasks[0].Status);
        }

        /// <summary>A job state that is not done, for the ticked line's <c>→ 100-done</c>.</summary>
        private const string BuildingDone = "{\"project\":\"Times\",\"stage\":\"build\",\"stories\":[]}";

        /// <summary><see cref="TwoWeeks"/> with item 2 waiting for the ticked item 1 (<c>→ 100-done</c>).</summary>
        private static TempFactoryRoot AfterDone()
        {
            TempFactoryRoot root = TwoWeeks();
            File.WriteAllText(
                Path.Combine(root.Path, "Times", "backlog.md"),
                Backlog.Replace("Open item\n", "Open item (after: #1)\n", StringComparison.Ordinal));
            return root;
        }

        private static void AddState(string jobs, string id, string state)
        {
            string folder = Path.Combine(jobs, id);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "state.json"), state);
        }

        private const string KessaBacklog = "# Backlog\n- [ ] [#1](backlog/001-secret.md) Secret outside item\n";

        /// <summary>A real project folder <c>outside/Kessa</c> under the root (with <c>CLAUDE.md</c>, the Kessa
        /// backlog and a git repo tagged <c>v1.2.3</c> on <c>develop</c>); <c>outside</c> itself is no project.
        /// </summary>
        private static string AddOutsideKessa(TempFactoryRoot root)
        {
            string folder = Path.Combine(root.Path, "outside", "Kessa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "CLAUDE.md"), "# Kessa\n");
            File.WriteAllText(Path.Combine(folder, "backlog.md"), KessaBacklog);
            TempFactoryRoot.InitGit(folder, "develop");
            TempFactoryRoot.Git(folder, "tag", "v1.2.3");
            return folder;
        }

        private static async Task AssertKessaIsNoProject(TempFactoryRoot root)
        {
            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            WeekPlan plan = answer.Response!.Plan!;
            Assert.Equal("Kessa#1", plan.Tasks[2].Ref);
            Assert.Equal("missing", plan.Tasks[2].Status);
            Assert.Null(plan.Tasks[2].Item);
            Assert.Equal("Kessa", plan.Releases[1].Project);
            Assert.Equal("missing", plan.Releases[1].Status);
            Assert.Null(plan.Releases[1].LastTag);
            Assert.Null(plan.Releases[1].MergesSince);
            Assert.Equal("open", plan.Tasks[0].Status);
            string json = (await Reader(root).ResolveJson("202649"))!.ToJsonString();
            Assert.DoesNotContain("Secret outside item", json, StringComparison.Ordinal);
            Assert.DoesNotContain("v1.2.3", json, StringComparison.Ordinal);
        }

        /// <summary>AC-1: a root folder that is a link to a real project outside the root is no project.</summary>
        [Fact]
        public async Task LinkedProjectFolder_IsNoProject()
        {
            using TempFactoryRoot root = TwoWeeks();
            string target = AddOutsideKessa(root);
            Directory.CreateSymbolicLink(Path.Combine(root.Path, "Kessa"), target);

            await AssertKessaIsNoProject(root);
        }

        /// <summary>AC-2: a real folder whose <c>CLAUDE.md</c> is a link to a file is no project.</summary>
        [Fact]
        public async Task LinkedClaudeMd_IsNoProject()
        {
            using TempFactoryRoot root = TwoWeeks();
            string target = Path.Combine(root.Path, "outside", "CLAUDE.md");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "# Kessa\n");
            string folder = Path.Combine(root.Path, "Kessa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "backlog.md"), KessaBacklog);
            File.CreateSymbolicLink(Path.Combine(folder, "CLAUDE.md"), target);
            TempFactoryRoot.InitGit(folder, "develop");
            TempFactoryRoot.Git(folder, "tag", "v1.2.3");

            await AssertKessaIsNoProject(root);
        }

        /// <summary>AC-3: the control: a real <c>Kessa</c> folder with a real <c>CLAUDE.md</c> is a project.</summary>
        [Fact]
        public async Task RealKessaFolder_IsAProject()
        {
            using TempFactoryRoot root = TwoWeeks();
            string folder = root.AddProject("Kessa", KessaBacklog);
            TempFactoryRoot.InitGit(folder, "develop");
            TempFactoryRoot.Git(folder, "tag", "v1.2.3");

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);

            Assert.Equal(200, answer.StatusCode);
            WeekPlan plan = answer.Response!.Plan!;
            Assert.Equal("open", plan.Tasks[2].Status);
            Assert.Equal("Secret outside item", plan.Tasks[2].Item!.Title);
            Assert.Equal("v1.2.3", plan.Releases[1].LastTag);
            Assert.Equal("open", plan.Tasks[0].Status);
            Assert.Equal("Open item", plan.Tasks[0].Item!.Title);
        }

        /// <summary>AC-4: a linked folder matched case-insensitively (<c>kessa</c> for <c>Kessa#1</c>) is skipped too.
        /// The root holds no other <c>Kessa</c> entry, so the name collides on no file system.</summary>
        [Fact]
        public async Task LinkedProjectFolder_IsSkippedCaseInsensitively()
        {
            using TempFactoryRoot root = TwoWeeks();
            string target = AddOutsideKessa(root);
            Directory.CreateSymbolicLink(Path.Combine(root.Path, "kessa"), target);

            await AssertKessaIsNoProject(root);
        }
    }

    /// <summary>AC-5: the JSON text of a response with <see cref="JsonSerializerDefaults.Web"/>.</summary>
    public sealed class Shape
    {
        [Fact]
        public async Task Response_SerializesToTheWeekApiShape()
        {
            using TempFactoryRoot root = TwoWeeks();

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo);
            string json = JsonSerializer.Serialize(answer.Response, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            Assert.Equal(
                "{\"weeks\":[{\"week\":\"202648\",\"from\":\"2026-11-24\",\"to\":\"2026-11-30\",\"current\":false},"
                + "{\"week\":\"202649\",\"from\":\"2026-12-01\",\"to\":\"2026-12-07\",\"current\":true}],"
                + "\"week\":\"202649\","
                + "\"plan\":{\"week\":{\"from\":\"2026-12-01\",\"to\":\"2026-12-07\"},"
                + "\"file\":\"202649_2026-12-01-2026-12-07.json\","
                + "\"goals\":[{\"title\":\"Ship week page\",\"status\":\"open\",\"note\":\"by Friday\"}],"
                + "\"tasks\":["
                + "{\"text\":\"Build it\",\"owner\":\"factory\",\"ref\":\"Times#2\",\"status\":\"open\",\"waitsFor\":[],"
                + "\"item\":{\"title\":\"Open item\",\"mark\":\" \"}},"
                + "{\"text\":\"Review it\",\"owner\":\"you\",\"after\":\"Times#2\",\"status\":\"blocked\","
                + "\"waitsFor\":[\"Times#2\"]},"
                + "{\"text\":\"Lost\",\"owner\":\"collaborator\",\"ref\":\"Kessa#1\",\"status\":\"missing\",\"waitsFor\":[]}"
                + "],"
                + "\"releases\":["
                + "{\"project\":\"Times\",\"version\":\"0.9.0\",\"lastTag\":null,\"mergesSince\":null,\"status\":\"missing\"},"
                + "{\"project\":\"Kessa\",\"lastTag\":null,\"mergesSince\":null,\"status\":\"missing\"}"
                + "]}}",
                json);
            Assert.DoesNotContain(root.Path, json, StringComparison.Ordinal);
        }

        [Fact]
        public void NoCurrentWeek_SerializesNullWeekAndPlan()
        {
            WeekResponse response = new([new WeekEntry("202648", "2026-11-24", "2026-11-30", false)], null, null);

            string json = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            Assert.Equal(
                "{\"weeks\":[{\"week\":\"202648\",\"from\":\"2026-11-24\",\"to\":\"2026-11-30\",\"current\":false}],"
                + "\"week\":null,\"plan\":null}",
                json);
        }
    }

    /// <summary>AC-6: the job states come from the <see cref="WeekJobFiles"/> location only, and a bad location
    /// throws.</summary>
    public sealed class JobFiles
    {
        [Fact]
        public async Task StatesComeFromTheGivenFolderAndFile()
        {
            using TempFactoryRoot root = TwoWeeks();
            string other = Path.Combine(root.Path, "work", "jobs", "300-run");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "job.json"), RunningJob);
            string usual = Path.Combine(root.Path, "factory", "jobs", "301-run");
            Directory.CreateDirectory(usual);
            File.WriteAllText(Path.Combine(usual, "job.json"), RunningJob);
            File.WriteAllText(Path.Combine(usual, "state.json"), RunningJob);
            string noDevelop = Path.Combine(root.Path, "no-develop");

            WeekPlanReader custom = new(root.Path, null, noDevelop, new WeekJobFiles("work/jobs", "job.json"));
            WeekPlanReader elsewhere = new(root.Path, null, noDevelop, new WeekJobFiles("work/jobs", "state.json"));

            Assert.Equal("running", (await custom.Answer(null, InWeekTwo)).Response!.Plan!.Tasks[0].Status);
            Assert.Equal("running", (string)(await custom.ResolveJson("202649"))!["tasks"]![0]!["status"]!);
            Assert.Equal("open", (await elsewhere.Answer(null, InWeekTwo)).Response!.Plan!.Tasks[0].Status);
            WeekPlanReader none = new(root.Path, null, noDevelop, new WeekJobFiles("empty/jobs", "job.json"));
            Assert.Equal("open", (await none.Answer(null, InWeekTwo)).Response!.Plan!.Tasks[0].Status);
            Assert.Equal("running", (await Reader(root).Answer(null, InWeekTwo)).Response!.Plan!.Tasks[0].Status);
        }

        [Theory]
        [InlineData("/abs/jobs", "job.json")]
        [InlineData("../jobs", "job.json")]
        [InlineData("work/../jobs", "job.json")]
        [InlineData("", "job.json")]
        [InlineData("work\\jobs", "job.json")]
        [InlineData("work//jobs", "job.json")]
        [InlineData("work/./jobs", "job.json")]
        [InlineData("C:/jobs", "job.json")]
        [InlineData("factory/jobs", "a/job.json")]
        [InlineData("factory/jobs", "a\\job.json")]
        [InlineData("factory/jobs", "")]
        [InlineData("factory/jobs", "..")]
        public void BadLocation_Throws(string folder, string file)
        {
            Assert.ThrowsAny<ArgumentException>(() => new WeekJobFiles(folder, file));
        }

        [Fact]
        public void PlainLocation_KeepsItsValues()
        {
            WeekJobFiles files = new("work/jobs", "job.json");

            Assert.Equal("work/jobs", files.JobsFolder);
            Assert.Equal("job.json", files.StateFile);
            Assert.Equal(new WeekJobFiles("work/jobs", "job.json"), files);
        }
    }

    /// <summary>#23: the token on <see cref="WeekPlanReader.Answer"/>. The <c>OnRead</c> seam sees every file read,
    /// folder listing and git run after the cancellation check, so a path it did not see was not read.</summary>
    public sealed class Cancellation
    {
        private const string StateFile = "state.json";

        [Fact]
        public async Task CancelledToken_ThrowsAndReadsNoJobFiles()
        {
            using TempFactoryRoot root = WithJobs();
            WeekPlanReader reader = Reader(root);
            List<string> seen = [];
            reader.OnRead = seen.Add;
            using CancellationTokenSource source = new();
            source.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.Answer(null, InWeekTwo, source.Token));

            Assert.DoesNotContain(seen, path => path.StartsWith(root.JobsPath, StringComparison.Ordinal));
            Assert.Empty(seen);
        }

        [Fact]
        public async Task LiveToken_SeamSeesEveryReadAndTheGitStep()
        {
            using TempFactoryRoot root = WithJobs();
            WeekPlanReader reader = Reader(root);
            List<string> seen = [];
            reader.OnRead = seen.Add;
            using CancellationTokenSource source = new();

            WeekAnswer answer = await reader.Answer(null, InWeekTwo, source.Token);

            Assert.Equal(200, answer.StatusCode);
            Assert.Equal(2, seen.Count(IsStatePath(root)));
            Assert.Contains(Path.Combine(root.Path, "Times", "backlog.md"), seen);
            Assert.Contains(Path.Combine(root.Path, "factory", "projects.json"), seen);
            Assert.Contains(Path.Combine(root.Path, "Times"), seen);
        }

        [Fact]
        public async Task CancelledAtTheFirstJobState_ThrowsAtTheNextRead()
        {
            using TempFactoryRoot root = WithJobs();
            WeekPlanReader reader = Reader(root);
            List<string> seen = [];
            using CancellationTokenSource source = new();
            reader.OnRead = path =>
            {
                seen.Add(path);
                if (IsStatePath(root)(path))
                {
                    source.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.Answer(null, InWeekTwo, source.Token));

            Assert.Single(seen, path => IsStatePath(root)(path));
            Assert.True(IsStatePath(root)(seen[^1]), "No read after the cancelling one.");
        }

        [Theory]
        [InlineData("factory/projects.json")]
        [InlineData("Times/backlog.md")]
        public async Task CancelledAtABacklogRead_RunsNoGit(string relative)
        {
            using TempFactoryRoot root = WithJobs();
            WeekPlanReader reader = Reader(root);
            string cancelAt = Path.Combine([root.Path, .. relative.Split('/')]);
            List<string> seen = [];
            using CancellationTokenSource source = new();
            reader.OnRead = path =>
            {
                seen.Add(path);
                if (string.Equals(path, cancelAt, StringComparison.Ordinal))
                {
                    source.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.Answer(null, InWeekTwo, source.Token));

            Assert.Equal(cancelAt, seen[^1]);
            Assert.DoesNotContain(Path.Combine(root.Path, "Times"), seen);
        }

        [Fact]
        public async Task MalformedWeek_WithCancelledToken_Is400()
        {
            using TempFactoryRoot root = WithJobs();
            WeekPlanReader reader = Reader(root);
            List<string> seen = [];
            reader.OnRead = seen.Add;
            using CancellationTokenSource source = new();
            source.Cancel();

            WeekAnswer answer = await reader.Answer("2026xx", InWeekTwo, source.Token);

            Assert.Equal(400, answer.StatusCode);
            Assert.Equal(WeekPlanReader.InvalidBody, answer.ErrorBody);
            Assert.Empty(seen);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("202648")]
        public async Task LiveToken_GivesTheSameAnswerAsNone(string? week)
        {
            using TempFactoryRoot root = WithJobs();
            using CancellationTokenSource source = new();

            WeekAnswer without = await Reader(root).Answer(week, InWeekTwo);
            WeekAnswer with = await Reader(root).Answer(week, InWeekTwo, source.Token);

            Assert.Equal(200, with.StatusCode);
            Assert.Equal(
                JsonSerializer.Serialize(without.Response, JsonSerializerOptions.Web),
                JsonSerializer.Serialize(with.Response, JsonSerializerOptions.Web));
        }

        [Fact]
        public async Task LiveToken_OtherFailure_Is502()
        {
            using TempFactoryRoot root = WithJobs();
            root.WriteProjectsJson("[1]");
            using CancellationTokenSource source = new();

            WeekAnswer answer = await Reader(root).Answer(null, InWeekTwo, source.Token);

            Assert.Equal(502, answer.StatusCode);
            Assert.Equal(WeekPlanReader.FailedBody, answer.ErrorBody);
        }

        /// <summary><see cref="TwoWeeks"/>, an empty <c>projects.json</c> and two job folders with a state file.
        /// </summary>
        private static TempFactoryRoot WithJobs()
        {
            TempFactoryRoot root = TwoWeeks();
            root.WriteProjectsJson("{}");
            root.AddJob("100-done", "{\"project\":\"Times\",\"stage\":\"done\",\"stories\":[]}");
            root.AddJob("101-running", RunningJob);
            return root;
        }

        private static Func<string, bool> IsStatePath(TempFactoryRoot root)
        {
            return path => path.StartsWith(root.JobsPath, StringComparison.Ordinal)
                && string.Equals(Path.GetFileName(path), StateFile, StringComparison.Ordinal);
        }
    }

    /// <summary>AC-8: the copied rules stay internal; the reader and its records are the public API.</summary>
    public sealed class Visibility
    {
        [Fact]
        public void PlansAndResolver_AreNotPublic()
        {
            Assert.False(typeof(WeekPlans).IsPublic);
            Assert.False(typeof(WeekResolver).IsPublic);
            Type[] exported = typeof(RoomKitApp).Assembly.GetExportedTypes();
            Assert.DoesNotContain(typeof(WeekPlans), exported);
            Assert.DoesNotContain(typeof(WeekResolver), exported);
            foreach (Type type in new[]
            {
                typeof(WeekPlanReader), typeof(WeekAnswer), typeof(WeekJobFiles), typeof(WeekResponse), typeof(WeekPlan),
                typeof(WeekEntry), typeof(WeekDates), typeof(WeekGoal), typeof(WeekItem), typeof(WeekTask),
                typeof(WeekRelease),
            })
            {
                Assert.Contains(type, exported);
            }
        }
    }
}
