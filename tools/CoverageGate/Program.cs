using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

// Usage: CoverageGate <cobertura.xml> [<baseline.json>]
// Sums line and branch coverage per module from the class line records of a Cobertura report, compares each module with its floors in the
// baseline, writes artifacts/coverage/summary.md next to the report and exits 1 if any module is below its floor.
if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: CoverageGate <cobertura.xml> [<baseline.json>]");
    return 2;
}

string reportPath = args[0];
string baselinePath = args.Length > 1 ? args[1] : Path.Combine(FindRepositoryRoot(), "tests", "coverage-baseline.json");
CultureInfo c = CultureInfo.InvariantCulture;

try
{
    Dictionary<string, (double Line, double Branch)> floors = ReadBaseline(baselinePath);

    // Every library project under src/ must have a floor, so a new codec cannot slip past the gate.
    HashSet<string> projects = Directory.EnumerateFiles(Path.Combine(FindRepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
        .Select(path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.Ordinal);
    if (!projects.SetEquals(floors.Keys))
        throw new InvalidDataException("The projects under src/ and the modules in the coverage baseline differ: "
            + string.Join(", ", projects.Except(floors.Keys).Concat(floors.Keys.Except(projects)).Order(StringComparer.Ordinal)));

    Dictionary<string, Counts> measured = Measure(reportPath, projects);

    List<string> failures = [];
    StringBuilder text = new();
    text.Append("Codec coverage (Linux x64, Debug)\n\n| Module | Lines | Floor | Branches | Floor |\n| --- | ---: | ---: | ---: | ---: |\n");
    foreach ((string name, Counts counts) in measured.OrderBy(item => item.Key, StringComparer.Ordinal))
    {
        (double lineFloor, double branchFloor) = floors[name];
        text.Append(c, $"| {name} | {counts.LinePercent:F2}% ({counts.LinesCovered}/{counts.LinesValid}) | {lineFloor:F2}% | {counts.BranchPercent:F2}% ({counts.BranchesCovered}/{counts.BranchesValid}) | {branchFloor:F2}% |\n");
        if (counts.LinePercent + 1e-8 < lineFloor) failures.Add(string.Create(c, $"{name}: lines {counts.LinePercent:F2}% is below {lineFloor:F2}%"));
        if (counts.BranchPercent + 1e-8 < branchFloor) failures.Add(string.Create(c, $"{name}: branches {counts.BranchPercent:F2}% is below {branchFloor:F2}%"));
    }
    text.Append("\nGate: ").Append(failures.Count == 0 ? "PASS" : "FAIL").Append('\n');
    foreach (string failure in failures) text.Append("- ").Append(failure).Append('\n');

    File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "summary.md"), text.ToString());
    Console.WriteLine(text);
    return failures.Count == 0 ? 0 : 1;
}
catch (Exception exception) when (exception is InvalidDataException or IOException or JsonException or System.Xml.XmlException)
{
    Console.Error.WriteLine("Coverage gate: " + exception.Message);
    return 2;
}

static string FindRepositoryRoot()
{
    for (DirectoryInfo? directory = new(Directory.GetCurrentDirectory()); directory is not null; directory = directory.Parent)
        if (File.Exists(Path.Combine(directory.FullName, "libaibell.slnx"))) return directory.FullName;
    throw new InvalidDataException("Run the coverage gate from inside the libaibell repository.");
}

static Dictionary<string, (double Line, double Branch)> ReadBaseline(string path)
{
    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
    JsonElement root = document.RootElement;
    if (!root.TryGetProperty("schemaVersion", out JsonElement schema) || !schema.TryGetInt32(out int version) || version != 1
        || !root.TryGetProperty("modules", out JsonElement modules) || modules.ValueKind != JsonValueKind.Object)
        throw new InvalidDataException("The coverage baseline must have schemaVersion 1 and a modules object.");
    Dictionary<string, (double, double)> floors = new(StringComparer.Ordinal);
    foreach (JsonProperty module in modules.EnumerateObject())
        floors[module.Name] = (Percent(module.Value, "linePercentMinimum"), Percent(module.Value, "branchPercentMinimum"));
    return floors;

    static double Percent(JsonElement module, string name)
    {
        if (!module.TryGetProperty(name, out JsonElement value) || !value.TryGetDouble(out double percent) || !double.IsFinite(percent) || percent is < 0 or > 100)
            throw new InvalidDataException($"Coverage floor {name} must be a percentage between 0 and 100.");
        return percent;
    }
}

static Dictionary<string, Counts> Measure(string path, HashSet<string> expected)
{
    XElement root = XDocument.Load(path).Root ?? throw new InvalidDataException("Expected a Cobertura coverage report.");
    if (root.Name != "coverage") throw new InvalidDataException("Expected a Cobertura coverage report.");
    Regex conditionCoverage = new(@"\((\d+)/(\d+)\)$", RegexOptions.CultureInvariant);
    Dictionary<string, Counts> measured = new(StringComparer.Ordinal);
    foreach (XElement package in root.Elements("packages").Elements("package"))
    {
        string name = (string?)package.Attribute("name") ?? "";
        if (!expected.Contains(name) || measured.ContainsKey(name)) throw new InvalidDataException("Unexpected or duplicate coverage module: " + name);
        Counts counts = new();
        // Class line records are the collector's canonical sequence points; method line lists repeat them and are not counted.
        foreach (XElement line in package.Elements("classes").Elements("class").Elements("lines").Elements("line"))
        {
            counts.LinesValid++;
            if (long.Parse((string?)line.Attribute("hits") ?? "0", CultureInfo.InvariantCulture) > 0) counts.LinesCovered++;
            if (!string.Equals((string?)line.Attribute("branch"), "true", StringComparison.OrdinalIgnoreCase)) continue;
            Match fraction = conditionCoverage.Match((string?)line.Attribute("condition-coverage") ?? "");
            if (!fraction.Success) throw new InvalidDataException("A branch line has no condition-coverage counts in " + name);
            counts.BranchesCovered += long.Parse(fraction.Groups[1].Value, CultureInfo.InvariantCulture);
            counts.BranchesValid += long.Parse(fraction.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        if (counts.LinesValid == 0) throw new InvalidDataException("A module has no measurable lines: " + name);
        measured[name] = counts;
    }
    if (!expected.SetEquals(measured.Keys))
        throw new InvalidDataException("The report has no coverage for: " + string.Join(", ", expected.Except(measured.Keys).Order(StringComparer.Ordinal)));
    return measured;
}

internal sealed class Counts
{
    public long LinesCovered { get; set; }

    public long LinesValid { get; set; }

    public long BranchesCovered { get; set; }

    public long BranchesValid { get; set; }

    public double LinePercent => 100.0 * LinesCovered / LinesValid;

    public double BranchPercent => BranchesValid == 0 ? 100 : 100.0 * BranchesCovered / BranchesValid;
}
