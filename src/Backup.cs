using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Stylelabs.M.Framework.Essentials.LoadConfigurations;
using Stylelabs.M.Framework.Essentials.LoadOptions;
using Stylelabs.M.Sdk.Contracts.Base;
using Stylelabs.M.Sdk.WebClient;

namespace ContentHub.BulkDelete;

/// <summary>
/// Saves every matched entity before anything is deleted:
///   backup_&lt;time&gt;.csv    one row per entity, one column per property (per language) and relation, for people and Excel
///   backup_&lt;time&gt;.jsonl  one full JSON object per line, with exact values, for scripts and re-creating data
/// Only metadata is saved. Files (an asset's binaries) are not downloaded.
/// </summary>
public sealed class Backup(IWebMClient client)
{
    private static readonly EntityLoadConfiguration Full =
        new(CultureLoadOption.All, PropertyLoadOption.All, RelationLoadOption.All);

    public sealed record Result(string CsvPath, string JsonPath, HashSet<long> SavedIds);

    public async Task<Result> RunAsync(IReadOnlyList<Match> matches, string outputDirectory, string definition)
    {
        Directory.CreateDirectory(outputDirectory);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var safeName = string.Concat(definition.Split(Path.GetInvalidFileNameChars()));
        var csvPath = Path.Combine(outputDirectory, $"backup_{safeName}_{stamp}.csv");
        var jsonPath = Path.Combine(outputDirectory, $"backup_{safeName}_{stamp}.jsonl");

        var rows = new List<Dictionary<string, string>>();
        var columns = new List<string>();
        var known = new HashSet<string>();
        var saved = new HashSet<long>();

        await using (var json = new StreamWriter(jsonPath, false, new UTF8Encoding(false)))
        {
            var done = 0;
            foreach (var chunk in matches.Select(m => m.Id).Chunk(25))
            {
                var entities = await Retry.RunAsync(() => client.Entities.GetManyAsync(chunk, Full), "Load entities for backup");
                foreach (var entity in entities)
                {
                    var multiLanguage = new HashSet<string>();
                    var record = ToJson(entity, multiLanguage);
                    await json.WriteLineAsync(record.ToString(Formatting.None));

                    var row = ToRow(record, multiLanguage);
                    foreach (var key in row.Keys)
                        if (known.Add(key)) columns.Add(key);
                    rows.Add(row);
                    saved.Add(entity.Id!.Value);
                }
                done += chunk.Length;
                if (done % 500 < 25) Log.Info($"...backed up {saved.Count} of {matches.Count}.");
            }
        }

        // Fixed columns first, then properties and relations in alphabetical order.
        var fixedColumns = new[] { "Id", "Identifier", "Definition", "CreatedOn", "CreatedBy", "ModifiedOn" };
        var ordered = fixedColumns.Concat(columns.Except(fixedColumns).OrderBy(c => c, StringComparer.OrdinalIgnoreCase)).ToList();

        await using (var csv = new StreamWriter(csvPath, false, new UTF8Encoding(true))) // BOM so Excel reads UTF-8
        {
            await csv.WriteLineAsync(string.Join(",", ordered.Select(Csv.Quote)));
            foreach (var row in rows)
                await csv.WriteLineAsync(string.Join(",", ordered.Select(c => Csv.Quote(row.TryGetValue(c, out var v) ? v : ""))));
        }

        return new Result(csvPath, jsonPath, saved);
    }

    /// <summary>The full entity as JSON: system fields, every property (per culture when it is multi-language) and every relation.</summary>
    private static JObject ToJson(IEntity entity, HashSet<string> multiLanguage)
    {
        var properties = new JObject();
        foreach (var property in entity.Properties)
        {
            if (IsCultureSensitive(property))
            {
                multiLanguage.Add(property.Name);
                var perCulture = new JObject();
                foreach (var culture in entity.Cultures)
                    perCulture[culture.Name] = ToToken(entity.GetPropertyValue<object>(property.Name, culture));
                properties[property.Name] = perCulture;
            }
            else
            {
                properties[property.Name] = ToToken(entity.GetPropertyValue<object>(property.Name));
            }
        }

        var relations = new JObject();
        foreach (var relation in entity.Relations)
        {
            var role = relation.GetType().GetProperty("Role")?.GetValue(relation)?.ToString();
            var key = role == null ? relation.Name : $"{relation.Name} ({role})";
            relations[key] = new JArray(relation.GetIds().Cast<object>().ToArray());
        }

        return new JObject
        {
            ["Id"] = entity.Id,
            ["Identifier"] = entity.Identifier,
            ["Definition"] = entity.DefinitionName,
            ["CreatedOn"] = entity.CreatedOn,
            ["CreatedBy"] = entity.CreatedBy,
            ["ModifiedOn"] = entity.ModifiedOn,
            ["Properties"] = properties,
            ["Relations"] = relations
        };
    }

    /// <summary>One flat CSV row: "Title [en-US]" for multi-language values, "Name (Parent)" for relations (IDs joined with ";").</summary>
    private static Dictionary<string, string> ToRow(JObject record, HashSet<string> multiLanguage)
    {
        var row = new Dictionary<string, string>
        {
            ["Id"] = Text(record["Id"]),
            ["Identifier"] = Text(record["Identifier"]),
            ["Definition"] = Text(record["Definition"]),
            ["CreatedOn"] = Text(record["CreatedOn"]),
            ["CreatedBy"] = Text(record["CreatedBy"]),
            ["ModifiedOn"] = Text(record["ModifiedOn"])
        };

        foreach (var p in ((JObject)record["Properties"]!).Properties())
        {
            if (multiLanguage.Contains(p.Name) && p.Value is JObject perCulture)
                foreach (var c in perCulture.Properties()) row[$"{p.Name} [{c.Name}]"] = Text(c.Value);
            else
                row[p.Name] = Text(p.Value);
        }

        foreach (var r in ((JObject)record["Relations"]!).Properties())
            row[r.Name] = string.Join(";", ((JArray)r.Value).Select(Text));

        return row;
    }

    private static bool IsCultureSensitive(IProperty property) =>
        property.GetType().GetInterfaces().Any(i => i.Name == "ICultureSensitiveProperty");

    private static JToken ToToken(object? value) => value == null ? JValue.CreateNull() : JToken.FromObject(value);

    private static string Text(JToken? token) => token switch
    {
        null => "",
        { Type: JTokenType.Null } => "",
        { Type: JTokenType.Date } => token.Value<DateTime>().ToUniversalTime().ToString("o"),
        JValue v => Convert.ToString(v.Value, CultureInfo.InvariantCulture) ?? "",
        JArray a when a.All(t => t is JValue) => string.Join(";", a.Select(Text)),
        _ => token.ToString(Formatting.None)
    };
}

public static class Csv
{
    public static string Quote(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
