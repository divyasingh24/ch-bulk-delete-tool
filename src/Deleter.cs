using System.Text;
using Stylelabs.M.Sdk.WebClient;

namespace ContentHub.BulkDelete;

/// <summary>
/// Hard-deletes entities one by one with Entities.DeleteAsync. A hard delete is permanent: the entity does not go to
/// the trash and cannot be restored from Content Hub. Every result is written to delete-log_&lt;time&gt;.csv as it happens,
/// so a stopped run still shows exactly what was deleted.
/// </summary>
public sealed class Deleter(IWebMClient client)
{
    public async Task<(int Deleted, int Failed)> RunAsync(IReadOnlyList<Match> matches, string outputDirectory, int delayMs)
    {
        var logPath = Path.Combine(outputDirectory, $"delete-log_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        int deleted = 0, failed = 0;

        await using var log = new StreamWriter(logPath, false, new UTF8Encoding(true)) { AutoFlush = true };
        await log.WriteLineAsync("Id,Identifier,Result,Message,Time");

        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            try
            {
                await Retry.RunAsync(() => client.Entities.DeleteAsync(m.Id), $"Delete {m.Id}", maxAttempts: 3);
                deleted++;
                await log.WriteLineAsync($"{m.Id},{Csv.Quote(m.Identifier)},deleted,,{DateTime.Now:o}");
            }
            catch (Exception ex)
            {
                failed++;
                var message = ex.GetBaseException().Message;
                Log.Error($"{m.Id}: {message}");
                await log.WriteLineAsync($"{m.Id},{Csv.Quote(m.Identifier)},failed,{Csv.Quote(message)},{DateTime.Now:o}");
            }

            if ((i + 1) % 50 == 0) Log.Info($"...{i + 1} of {matches.Count} processed ({deleted} deleted, {failed} failed).");
            if (delayMs > 0) await Task.Delay(delayMs);
        }

        Log.Ok($"Delete log: {logPath}");
        return (deleted, failed);
    }
}
