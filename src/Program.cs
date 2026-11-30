using System.Globalization;
using ContentHub.BulkDelete;

const string Usage = """
Content Hub bulk delete tool: find entities, back them up to CSV and JSON, then hard-delete them.

Commands
  find     List the matching entities. Changes nothing.
  backup   find + save every matching entity to CSV and JSON. Changes nothing.
  delete   find + backup + ask you to confirm + hard-delete. The backup always runs first.

What to select (required: --definition and at least one range, or --all)
  --definition=<name>        Entity definition, e.g. M.Asset or M.Collection
  --from-id=<n> --to-id=<n>  ID range, both ends included
  --created-from=<date>      Created on or after (yyyy-MM-dd or yyyy-MM-ddTHH:mm, UTC)
  --created-to=<date>        Created before; a date alone means up to the end of that day
  --modified-from=<date>     Modified on or after
  --modified-to=<date>       Modified before; a date alone means up to the end of that day
  --ids=<file>               Text file with one entity ID per line
  --all                      Every entity of the definition (use with care)

Connection (or use an environment from appsettings.json with --env=<name>)
  --host=<url> --client-id=<id> --client-secret=<secret> --username=<name> --password=<password>
  Anything not given is asked for at the prompt; secrets are typed hidden.

Safety
  --max=<n>          Stop if more than n entities match (default: 1000)
  --delay-ms=<n>     Pause between deletes in milliseconds (default: 200)
  --yes              Skip the typed confirmation (for scripted runs)
  --allow-system     Allow system definitions such as M.User or Portal.Page
  --out=<folder>     Where to write files (default: .\output\<env>)

Examples
  dotnet run -- find   --env=Sandbox --definition=M.Asset --created-from=2026-01-01 --created-to=2026-01-31
  dotnet run -- backup --env=Sandbox --definition=M.Collection --from-id=40000 --to-id=40500
  dotnet run -- delete --env=Sandbox --definition=M.Asset --ids=test-assets.txt
""";

var protectedDefinitions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "M.User", "M.UserGroup", "M.Setting", "M.Script", "M.Action", "M.Trigger",
    "M.Content.Repository", "M.Final.LifeCycle.Status", "M.AssetType", "M.AssetMedia",
    "Portal.Page", "Portal.PageComponent", "M.Localization.Entry", "M.Configuration"
};

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

var command = args[0].ToLowerInvariant();
var options = args.Skip(1)
    .Select(a => a.TrimStart('-').Split('=', 2))
    .ToDictionary(p => p[0].ToLowerInvariant(), p => p.Length > 1 ? p[1].Trim('"') : "true");

string? Opt(string name) => options.TryGetValue(name, out var v) ? v : null;
int IntOpt(string name, int fallback) => int.TryParse(Opt(name), out var v) ? v : fallback;
long? LongOpt(string name) => long.TryParse(Opt(name), out var v) ? v : null;

if (command is not ("find" or "backup" or "delete"))
{
    Log.Error($"Unknown command '{command}'.");
    Console.WriteLine(Usage);
    return 1;
}

try
{
    // ---------- what to select ----------
    var definition = Opt("definition");
    if (string.IsNullOrWhiteSpace(definition))
    {
        Log.Error("--definition is required, e.g. --definition=M.Asset");
        return 1;
    }

    var criteria = new Criteria
    {
        Definition = definition,
        FromId = LongOpt("from-id"),
        ToId = LongOpt("to-id"),
        CreatedFrom = ParseDate(Opt("created-from"), endOfDay: false),
        CreatedTo = ParseDate(Opt("created-to"), endOfDay: true),
        ModifiedFrom = ParseDate(Opt("modified-from"), endOfDay: false),
        ModifiedTo = ParseDate(Opt("modified-to"), endOfDay: true),
        IdsFile = Opt("ids"),
        All = Opt("all") != null
    };

    if (!criteria.HasRange && !criteria.All)
    {
        Log.Error("Give a range (--from-id/--to-id, --created-from/--created-to, --modified-from/--modified-to or --ids), or --all.");
        return 1;
    }

    if (protectedDefinitions.Contains(definition) && Opt("allow-system") == null)
    {
        Log.Error($"{definition} is a system definition. Deleting it can break Content Hub. Pass --allow-system only if you are sure.");
        return 1;
    }

    // ---------- connect ----------
    var env = Settings.Load(Opt("env"), options);
    var output = Opt("out") ?? Path.Combine(Directory.GetCurrentDirectory(), "output", env.Name);
    var client = Settings.CreateClient(env);

    Log.Info($"Connecting to {env.Host} as {env.Username}...");
    await client.TestConnectionAsync();
    Log.Ok("Connected.");

    // ---------- find ----------
    Log.Info($"Selecting: {criteria.Describe()}");
    var matches = await new Finder(client).FindAsync(criteria);

    Directory.CreateDirectory(output);
    var idsPath = Path.Combine(output, $"matched-ids_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
    await File.WriteAllLinesAsync(idsPath, matches.Select(m => m.Id.ToString()));

    if (matches.Count == 0)
    {
        Log.Warn("Nothing matches. Nothing to do.");
        return 0;
    }

    Log.Ok($"{matches.Count} {definition} entities match. IDs: {idsPath}");
    foreach (var m in matches.Take(10))
        Log.Info($"  {m.Id}  {m.Identifier}  created {m.CreatedOn:yyyy-MM-dd HH:mm} UTC");
    if (matches.Count > 10) Log.Info($"  ... and {matches.Count - 10} more");

    var max = IntOpt("max", 1000);
    if (matches.Count > max)
    {
        Log.Error($"{matches.Count} entities match, more than --max={max}. Narrow the range, or raise --max on purpose.");
        return 1;
    }

    if (command == "find") return 0;

    // ---------- backup (always before a delete) ----------
    Log.Info("Backing up the matching entities (all properties, all languages, all relations)...");
    var backup = await new Backup(client).RunAsync(matches, output, definition);
    Log.Ok($"Backup CSV:  {backup.CsvPath}");
    Log.Ok($"Backup JSON: {backup.JsonPath}");

    var notSaved = matches.Where(m => !backup.SavedIds.Contains(m.Id)).ToList();
    if (notSaved.Count > 0)
    {
        Log.Error($"{notSaved.Count} entities could not be backed up (first: {notSaved[0].Id}). Nothing was deleted. Run again.");
        return 1;
    }

    if (command == "backup") return 0;

    // ---------- confirm ----------
    Log.Warn($"About to HARD-DELETE {matches.Count} {definition} entities on {env.Host}.");
    Log.Warn("This is permanent: they do not go to the trash. The backup above is your only copy of the metadata.");
    if (definition.Equals("M.Asset", StringComparison.OrdinalIgnoreCase))
        Log.Warn("Asset files are deleted too. The backup holds metadata only, not the files.");

    if (Opt("yes") == null)
    {
        var expected = $"DELETE {matches.Count}";
        Console.Write($"Type '{expected}' to continue, anything else to stop: ");
        if (Console.ReadLine()?.Trim() != expected)
        {
            Log.Info("Stopped. Nothing was deleted.");
            return 0;
        }
    }

    // ---------- delete ----------
    var (deleted, failed) = await new Deleter(client).RunAsync(matches, output, IntOpt("delay-ms", 200));
    Log.Ok($"Done: {deleted} deleted, {failed} failed.");
    return failed > 0 ? 2 : 0;
}
catch (Exception ex)
{
    Log.Error(ex.GetBaseException().Message);
    return 1;
}

// "2026-01-31" as an end date means up to the end of that day; with a time, exactly that moment. All in UTC.
static DateTime? ParseDate(string? text, bool endOfDay)
{
    if (string.IsNullOrWhiteSpace(text)) return null;
    var date = DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    var dateOnly = text.Trim().Length <= 10;
    return endOfDay && dateOnly ? date.AddDays(1) : date;
}
