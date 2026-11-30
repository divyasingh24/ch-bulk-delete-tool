using Newtonsoft.Json.Linq;
using Stylelabs.M.Sdk.WebClient;
using Stylelabs.M.Sdk.WebClient.Authentication;

namespace ContentHub.BulkDelete;

/// <summary>Connection details for one Content Hub instance.</summary>
public sealed record EnvironmentSettings(string Name, string Host, string ClientId, string ClientSecret, string Username, string Password);

public static class Settings
{
    /// <summary>
    /// Connection details, in this order of priority:
    ///   1. command line: --host, --client-id, --client-secret, --username, --password
    ///   2. appsettings.local.json (git-ignored, for secrets), on top of appsettings.json
    ///   3. a prompt for anything still empty (secrets are typed hidden)
    /// </summary>
    public static EnvironmentSettings Load(string? envName, IReadOnlyDictionary<string, string> cli)
    {
        var root = ReadJson("appsettings.json");
        root.Merge(ReadJson("appsettings.local.json"), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });

        var name = envName ?? root.Value<string>("Default") ?? "Default";
        var env = root["Environments"]?[name] as JObject ?? new JObject();

        if (envName != null && root["Environments"]?[envName] == null && !cli.ContainsKey("host"))
            throw new InvalidOperationException($"Environment '{envName}' is not in appsettings.json. Add it, or pass --host.");

        string Get(string key, string cliKey, bool secret = false)
        {
            if (cli.TryGetValue(cliKey, out var fromCli) && !string.IsNullOrWhiteSpace(fromCli)) return fromCli;
            var value = env.Value<string>(key);
            if (!string.IsNullOrWhiteSpace(value) && !value.Contains('<')) return value;
            return Prompt($"{name} {key}", secret);
        }

        return new EnvironmentSettings(
            name,
            Get("Host", "host").TrimEnd('/'),
            Get("ClientId", "client-id"),
            Get("ClientSecret", "client-secret", secret: true),
            Get("Username", "username"),
            Get("Password", "password", secret: true));
    }

    public static IWebMClient CreateClient(EnvironmentSettings env)
    {
        var auth = new OAuthPasswordGrant
        {
            ClientId = env.ClientId,
            ClientSecret = env.ClientSecret,
            UserName = env.Username,
            Password = env.Password
        };
        return MClientFactory.CreateMClient(new Uri(env.Host), auth);
    }

    private static JObject ReadJson(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        return File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : new JObject();
    }

    private static string Prompt(string label, bool secret)
    {
        Console.Write($"{label}: ");
        if (!secret)
            return Console.ReadLine()?.Trim() ?? "";

        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
            if (!char.IsControl(key.KeyChar)) chars.Add(key.KeyChar);
        }
        Console.WriteLine();
        return new string(chars.ToArray());
    }
}
