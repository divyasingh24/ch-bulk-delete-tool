using Stylelabs.M.Base.Querying;
using Stylelabs.M.Framework.Essentials.LoadConfigurations;
using Stylelabs.M.Framework.Essentials.LoadOptions;
using Stylelabs.M.Sdk.WebClient;

namespace ContentHub.BulkDelete;

/// <summary>What to select. Every filter that is set must match.</summary>
public sealed class Criteria
{
    public required string Definition { get; init; }
    public long? FromId { get; init; }
    public long? ToId { get; init; }
    public DateTime? CreatedFrom { get; init; }       // UTC, inclusive
    public DateTime? CreatedTo { get; init; }         // UTC, exclusive
    public DateTime? ModifiedFrom { get; init; }
    public DateTime? ModifiedTo { get; init; }
    public string? IdsFile { get; init; }
    public bool All { get; init; }

    public bool HasRange =>
        FromId != null || ToId != null || CreatedFrom != null || CreatedTo != null ||
        ModifiedFrom != null || ModifiedTo != null || IdsFile != null;

    public string Describe()
    {
        var parts = new List<string> { $"definition {Definition}" };
        if (FromId != null || ToId != null) parts.Add($"ID {FromId?.ToString() ?? "any"} to {ToId?.ToString() ?? "any"}");
        if (CreatedFrom != null || CreatedTo != null) parts.Add($"created {Show(CreatedFrom)} to before {Show(CreatedTo)}");
        if (ModifiedFrom != null || ModifiedTo != null) parts.Add($"modified {Show(ModifiedFrom)} to before {Show(ModifiedTo)}");
        if (IdsFile != null) parts.Add($"IDs from {IdsFile}");
        if (All) parts.Add("ALL entities of this definition");
        return string.Join(", ", parts);
    }

    private static string Show(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm 'UTC'") ?? "any";

    public bool Matches(Match m) =>
        (FromId == null || m.Id >= FromId) &&
        (ToId == null || m.Id <= ToId) &&
        (CreatedFrom == null || m.CreatedOn >= CreatedFrom) &&
        (CreatedTo == null || m.CreatedOn < CreatedTo) &&
        (ModifiedFrom == null || m.ModifiedOn >= ModifiedFrom) &&
        (ModifiedTo == null || m.ModifiedOn < ModifiedTo);
}

public sealed record Match(long Id, string Identifier, DateTime? CreatedOn, DateTime? ModifiedOn);

/// <summary>Finds the entities that match the criteria. Reads only IDs and system fields, never changes anything.</summary>
public sealed class Finder(IWebMClient client)
{
    private static readonly EntityLoadConfiguration Minimal =
        new(CultureLoadOption.None, PropertyLoadOption.None, RelationLoadOption.None);

    public async Task<List<Match>> FindAsync(Criteria c)
    {
        return c.IdsFile != null ? await FromIdsFileAsync(c) : await FromQueryAsync(c);
    }

    private async Task<List<Match>> FromQueryAsync(Criteria c)
    {
        // The definition and the created date are filtered by Content Hub; the ID and modified ranges here.
        var definition = c.Definition;
        var createdFrom = c.CreatedFrom ?? new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var createdTo = c.CreatedTo ?? DateTime.UtcNow.AddDays(1);

        var query = Query.CreateQuery(entities => from e in entities
                                                  where e.DefinitionName == definition
                                                        && e.CreatedOn >= createdFrom
                                                        && e.CreatedOn < createdTo
                                                  select e);
        query.Take = 100;

        var scroller = client.Querying.CreateEntityScroller(query, TimeSpan.FromMinutes(5), Minimal);
        var found = new List<Match>();
        int scanned = 0, page = 0;

        while (await Retry.RunAsync(() => scroller.MoveNextAsync(), $"Page {page + 1}"))
        {
            page++;
            foreach (var e in scroller.Current.Items)
            {
                scanned++;
                var m = ToMatch(e);
                if (c.Matches(m)) found.Add(m);
            }
            if (page % 20 == 0) Log.Info($"...{scanned} scanned, {found.Count} match so far.");
        }

        Log.Info($"Scanned {scanned} {definition} entities, {found.Count} match.");
        return found.OrderBy(m => m.Id).ToList();
    }

    private async Task<List<Match>> FromIdsFileAsync(Criteria c)
    {
        if (!File.Exists(c.IdsFile)) throw new FileNotFoundException($"IDs file not found: {c.IdsFile}");

        var ids = File.ReadAllLines(c.IdsFile!)
            .Select(l => l.Trim())
            .Where(l => long.TryParse(l, out _))
            .Select(long.Parse)
            .Distinct()
            .ToList();

        var found = new List<Match>();
        int missing = 0, otherDefinition = 0;

        foreach (var chunk in ids.Chunk(50))
        {
            var entities = await Retry.RunAsync(() => client.Entities.GetManyAsync(chunk, Minimal), "Load IDs");
            missing += chunk.Length - entities.Count;
            foreach (var e in entities)
            {
                // Never trust a list blindly: every ID must belong to the definition you named.
                if (!string.Equals(e.DefinitionName, c.Definition, StringComparison.Ordinal)) { otherDefinition++; continue; }
                var m = ToMatch(e);
                if (c.Matches(m)) found.Add(m);
            }
        }

        if (missing > 0) Log.Warn($"{missing} IDs from the file do not exist (already deleted?).");
        if (otherDefinition > 0) Log.Warn($"{otherDefinition} IDs belong to another definition and were left out.");
        Log.Info($"{ids.Count} IDs in the file, {found.Count} match.");
        return found.OrderBy(m => m.Id).ToList();
    }

    private static Match ToMatch(Stylelabs.M.Sdk.Contracts.Base.IEntity e) =>
        new(e.Id!.Value, e.Identifier ?? "", e.CreatedOn?.ToUniversalTime(), e.ModifiedOn?.ToUniversalTime());
}
