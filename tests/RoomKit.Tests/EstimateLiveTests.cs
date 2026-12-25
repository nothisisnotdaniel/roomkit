using System.Text.Json.Nodes;

namespace RoomKit.Tests;

/// <summary>AC-10: the C# estimate against the factory's current <c>job.py estimate</c> on this machine, so a rule
/// change in job.py shows up here. The factory's <c>factory/tools/*.py</c> and <c>job_parts/*.py</c> are copied into
/// each case's temp root (the factory itself is only read) and run there with a bounded wait
/// (<see cref="ScriptRun"/>); skipped without a factory root, on Windows or without <c>python3</c>.</summary>
public sealed class EstimateLiveTests
{
    [FactoryToolsFact]
    public void EveryCase_MatchesTodaysJobPy()
    {
        string tools = Path.Combine(FactoryToolsFactAttribute.Root()!, "factory", "tools");
        foreach (string name in EstimateParityTests.Required)
        {
            using EstimateParityTests.CaseCopy copy = new(name);
            string target = Path.Combine(copy.Root, "factory", "tools");
            CopyScripts(tools, target);
            CopyScripts(Path.Combine(tools, "job_parts"), Path.Combine(target, "job_parts"));

            (int code, string output, string error) = ScriptRun.Run(
                "python3",
                ["-B", Path.Combine(target, "job.py"), "estimate"],
                copy.Root,
                new Dictionary<string, string>
                {
                    ["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin",
                    ["PYTHONDONTWRITEBYTECODE"] = "1",
                    ["PYTHONIOENCODING"] = "utf-8",
                    ["FACTORY_RECORDS_DIR"] = Path.GetFullPath(copy.Records),
                    ["FACTORY_DEVELOP_DIR"] = copy.Develop,
                },
                "");

            Assert.True(code == 0, name + ": job.py estimate exited " + code + ": " + error);
            EstimateParityTests.AssertSame((JsonArray)JsonNode.Parse(output)!, copy.Rows());
        }
    }

    private static void CopyScripts(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from, "*.py"))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
    }
}
