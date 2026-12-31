using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FabrCore.Core;
using FabrCore.Sdk;
using FabrCore.Services;
using FabrCore.Services.Memory.EvalConsole;
using FabrCore.WorkAgent.EvalConsole;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
string? Get(string key) => Array.IndexOf(args, "--" + key) is int i && i >= 0 ? args[i + 1] : null;
var output = Get("output") ?? Path.Combine("artifacts", "workagent-evals", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-ffff"));
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
var timer = Stopwatch.StartNew();
var report = new Report();
var exit = 1;
try
{
    if (args.FirstOrDefault() == "compare")
    {
        Report Read(string key) => JsonSerializer.Deserialize<Report>(File.ReadAllText(Get(key)!), json)!;
        var a = Read("baseline");
        var b = Read("candidate");
        if (!a.Complete || !b.Complete || a.Status is not ("passed" or "failed") || b.Status is not ("passed" or "failed")
            || (a.Version,a.Hash,a.Mode,a.Iterations,a.DurationSeconds) != (b.Version,b.Hash,b.Mode,b.Iterations,b.DurationSeconds)
            || !a.Checks.Select(c => c.Id).Order().SequenceEqual(b.Checks.Select(c => c.Id).Order()) || a.Checks.Count == 0)
            throw new InvalidDataException("Incomplete or incompatible reports.");
        var passed = a.Checks.Where(c => c.Passed).Select(c => c.Id).ToHashSet();
        Console.WriteLine($"Configuration {a.Configuration} -> {b.Configuration}");
        foreach (var item in b.Checks.Where(c => !c.Passed && passed.Contains(c.Id))) Console.WriteLine($"Regression {item.Id}");
        return b.Checks.All(c => c.Passed) ? 0 : 2;
    }
    var config = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json").AddJsonFile("appsettings.local.json", true).AddEnvironmentVariables().Build();
    if (args.FirstOrDefault() == "child") return await Recovery.Child(config, args[1], args[2], args[3], int.Parse(args[4]));
    if (args.FirstOrDefault() != "run") throw new ArgumentException("Use run or compare.");
    if (File.Exists(Path.Combine(output, "report.json")))
    {
        Console.Error.WriteLine("A report already exists. Choose a fresh output directory.");
        return 1;
    }
    Directory.CreateDirectory(output);
    report.Mode = Get("mode") ?? "scripted";
    report.Iterations = int.Parse(Get("iterations") ?? "1");
    if (report.Iterations is < 1 or > 1000) throw new ArgumentOutOfRangeException("iterations");
    var corpus = File.ReadAllBytes(Get("manifest") ?? Path.Combine(AppContext.BaseDirectory,
        report.Mode == "workflows" ? "corpus-workflows.json" : "corpus.json"));
    report.Hash = Convert.ToHexString(SHA256.HashData(corpus));
    var cases = JsonSerializer.Deserialize<Scenario[]>(corpus, json)!;
    if (cases.Length == 0 || cases.Any(x => x.Id is "lifecycle" or "schedule" || string.IsNullOrWhiteSpace(x.Id))
        || cases.Select(x => x.Id).Distinct().Count() != cases.Length)
        throw new InvalidDataException("Expected distinct scenarios.");
    var decisions = Get("decisions") ?? "auto";
    var taskworking = Get("taskworking") ?? "auto";
    if (taskworking is not ("auto" or "required" or "off") || decisions is not ("auto" or "required" or "off"))
        throw new ArgumentException("Choose auto, required or off for each model role.");
    report.Configuration = $"decisions={decisions}, taskworking={taskworking}";
    using var logs = LoggerFactory.Create(_ => { });
    MeasuredClients? live = null;
    DecisionEvaluation? scoring = null;
    if (report.Mode is "harness" or "workflows")
    {
        if (report.Mode == "workflows") WorkflowRun.Validate(cases, config);
        var path = Get("models") ?? config["Eval:ModelConfigurationPath"];
        var models = JsonSerializer.Deserialize<FabrCoreConfiguration>(File.ReadAllText(path!), json)!;
        scoring = DecisionEvaluation.Configure(models, decisions);
        if (taskworking == "off") models.ModelConfigurations.RemoveAll(m => m.Name == "taskworking");
        if (taskworking == "required" && !models.ModelConfigurations.Exists(m => m.Name == "taskworking"))
            throw new ArgumentException("Missing taskworking model.");
        report.Configuration += ", models=" + string.Join(",", models.ModelConfigurations
            .Where(m => m.Name is "default" or "taskworking" or "decisions" or "decision")
            .Select(m => m.Name + "=" + m.Model));
        live = new MeasuredClients(new FabrCoreChatClientService(config, logs, new LocalModelResolver(models)), scoring);
    }
    else if (report.Mode is not ("scripted" or "recovery" or "soak")) throw new ArgumentException("Unknown mode.");
    var duration = report.Mode == "soak" ? int.Parse(Get("duration-seconds") ?? "3600") : 0;
    if (report.Mode == "soak" && duration < 1) throw new ArgumentOutOfRangeException("duration-seconds");
    report.Configuration += $", duration={duration}";
    report.DurationSeconds = duration;
    cancel.CancelAfter(TimeSpan.FromSeconds(int.Parse(Get("timeout-seconds") ?? ((900 + duration * 2) * report.Iterations).ToString())));
    for (int iteration = 1; iteration <= report.Iterations; iteration++)
    {
        if (report.Mode is "recovery" or "soak")
        {
            var checks = await Recovery.Run(output, cases.First(c => !c.Steer).Goal, duration, cancel.Token);
            report.Checks.AddRange(checks.Select(c => c with { Id = iteration + "/" + c.Id }));
            continue;
        }
        var suite = report.Mode == "scripted" ? cases.Append(new Scenario("lifecycle", "", ""))
            .Append(new Scenario("schedule", "", "")).ToArray() : cases;
        foreach (var scenario in suite)
        {
            var script = live == null ? new Script() : null;
            var clients = live ?? new MeasuredClients(new ScriptedModels(script!, taskworking != "off", decisions != "off"));
            var start = clients.Calls.Count;
            var checks = await (report.Mode == "workflows"
                ? new WorkflowRun(scenario, clients, config, args.Contains("--verbose")).Run(cancel.Token)
                : new ScenarioRun(scenario, clients, script, args.Contains("--verbose"), args.Contains("--negative-control")).Run()).WaitAsync(cancel.Token);
            if (scenario.Id == "lifecycle") report.SimulatedDays += 3;
            if (scenario.Id == "schedule") report.SimulatedDays++;
            var calls = clients.Calls.Skip(start).Select(c => new { c.Model,c.Ms,c.InputTokens,c.OutputTokens,c.ResponseSchemaName,
                failed = c.Error != null, errorType = c.Error,
                proposedOutcome = c.ResponseSchemaName == "ActionCheck" ? ProposedOutcome(c.Response) : null }).ToList();
            var plans = calls.Where(c => c.ResponseSchemaName == "WorkItemsAndBlockersResponse" && !c.failed).ToList();
            var used = string.Join(",", plans.Select(c => c.Model).Distinct());
            checks.Add(new(scenario.Id + "/planning-role", plans.Count > 0 && (taskworking == "auto" ||
                used == (taskworking == "off" ? "default" : "taskworking")), used));
            var judgments = calls.Count(c => c.ResponseSchemaName == "decision" && !c.failed);
            checks.Add(new(scenario.Id + "/decision-role", decisions == "auto" ||
                (decisions == "required" ? judgments > 0 : judgments == 0), $"calls={judgments}"));
            report.Checks.AddRange(checks.Select(c => c with { Id = iteration + "/" + c.Id }));
            File.WriteAllText(Path.Combine(output, $"case-{iteration}-{Array.IndexOf(suite,scenario)}.json"),
                JsonSerializer.Serialize(new { scenario.Id, checks, calls }, json));
            report.Calls += calls.Count;
            report.InputTokens += calls.Sum(c => c.InputTokens ?? 0);
            report.OutputTokens += calls.Sum(c => c.OutputTokens ?? 0);
            report.Errors += calls.Count(c => c.failed);
            if (report.Mode == "workflows")
                Console.WriteLine($"{iteration}/{scenario.Id} {checks.Count(c => c.Passed)}/{checks.Count} checks, {calls.Count} calls");
        }
    }
    if (scoring != null) report.Checks.Add(new("decisions", scoring.Passed, $"calls={scoring.Calls.Count}"));
    report.Complete = true;
    exit = report.Checks.All(c => c.Passed) ? 0 : 2;
}
catch (OperationCanceledException) { exit = 130; }
catch (Exception ex)
{
    if (args.FirstOrDefault() == "child") Console.Error.WriteLine(ex.GetBaseException().GetType().Name);
    Console.Error.WriteLine(ex is InvalidDataException or ArgumentException ? ex.Message : ex.GetType().Name);
    if (args.Contains("--verbose") && report.Mode == "scripted") Console.Error.WriteLine(ex);
}
if (args.FirstOrDefault() is "compare" or "child") return exit;
report.Seconds = timer.Elapsed.TotalSeconds;
report.Status = exit switch { 0 => "passed", 2 => "failed", 130 => "cancelled", _ => "incomplete" };
Directory.CreateDirectory(output);
File.WriteAllText(Path.Combine(output,"report.json"),JsonSerializer.Serialize(report,json));
var lines = report.Checks.Select(c => $"- {(c.Passed ? "PASS" : "FAIL")} {c.Id} ({c.Evidence})");
File.WriteAllLines(Path.Combine(output,"report.md"), [$"# WorkAgent {report.Mode} {report.Status}", "",
    $"Elapsed {report.Seconds:F2}s. Simulated days {report.SimulatedDays}. Iterations {report.Iterations}.", "",
    report.Configuration, "", ..lines]);
foreach (var line in lines.Where(l => l.StartsWith("- FAIL"))) Console.WriteLine(line);
Console.WriteLine($"{report.Status} {report.Checks.Count(c => c.Passed)}/{report.Checks.Count} {output}");
return exit;

// Report the reviewer's recommendation, never its rationale, tool arguments or underlying evidence.
// The agent still validates quotations and may withhold a recommended action.
static string ProposedOutcome(string? response)
{
    try
    {
        var value = JsonSerializer.Deserialize<JsonElement>(response ?? "{}");
        if (value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("outcome", out var outcome) && outcome.ValueKind == JsonValueKind.String &&
            outcome.GetString() is "allow" or "skip" or "defer")
            return outcome.GetString()!;
    }
    catch (JsonException) { }
    return "unknown";
}

internal sealed class Report
{
    public string Version { get; set; } = "workagent-1";
    public string Build { get; set; } = typeof(FabrCoreAgentProxy).Assembly.ManifestModule.ModuleVersionId.ToString();
    public string Configuration { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Status { get; set; } = "";
    public double Seconds { get; set; }
    public int SimulatedDays { get; set; }
    public int Calls { get; set; }
    public int DurationSeconds { get; set; }
    public int Errors { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public int Iterations { get; set; }
    public bool Complete { get; set; }
    public List<Check> Checks { get; set; } = [];
}
