# Content Hub Bulk Delete Tool

A small .NET 8 console app that **hard-deletes entities in Sitecore Content Hub safely**. You give it your instance, your credentials, an entity definition and a range. It finds the matching entities, **backs them up to CSV and JSON first**, asks you to confirm, and only then deletes them.

- **find** lists what matches. Changes nothing.
- **backup** finds and saves the matches to CSV and JSON. Changes nothing.
- **delete** finds, backs up, asks you to type a confirmation, then hard-deletes, and logs every result.

> A hard delete is permanent. The entity does not go to the trash and cannot be restored from Content Hub. For assets you may want to restore later, use **Move to trash** in Content Hub instead.

## 1. Prerequisites

- .NET 8 SDK (`dotnet --version`)
- An OAuth client in Content Hub: **Manage → OAuth clients → New OAuth client**. Note its Client ID and Client secret.
- A Content Hub user that can read and delete the entities you select.

## Quick start (Windows)

```powershell
git clone https://github.com/<your-username>/contenthub-bulk-delete-tool.git
cd contenthub-bulk-delete-tool
.\run.ps1
```

`run.ps1` asks for your instance, OAuth client ID, user name, definition and range, then runs the tool. The client secret and password are asked for by the tool, hidden while you type. If PowerShell blocks the script, run `Set-ExecutionPolicy -Scope Process Bypass` first.

To run it yourself with all options, read on.

## 2. Connect

Either pass everything on the command line:

```powershell
dotnet run -- find --host=https://<your-instance>.sitecorecontenthub.cloud --client-id=<id> --username=<user> --definition=M.Asset --created-from=2026-01-01 --created-to=2026-01-31
```

The client secret and password are then asked for at the prompt, and hidden while you type.

Or save the instance once in `src/appsettings.json` and the secrets in `src/appsettings.local.json` (git-ignored), and use `--env`:

```json
{
  "Environments": {
    "Sandbox": {
      "Host": "https://<your-instance>.sitecorecontenthub.cloud",
      "ClientId": "<client id>",
      "ClientSecret": "<client secret>",
      "Username": "<user name>"
    }
  }
}
```

## 3. Run

```powershell
cd src

# 1. See what matches (changes nothing)
dotnet run -- find --env=Sandbox --definition=M.Asset --created-from=2026-01-01 --created-to=2026-01-31

# 2. Back it up and check the CSV (changes nothing)
dotnet run -- backup --env=Sandbox --definition=M.Asset --created-from=2026-01-01 --created-to=2026-01-31

# 3. Delete (backs up again, then asks you to type "DELETE <count>")
dotnet run -- delete --env=Sandbox --definition=M.Asset --created-from=2026-01-01 --created-to=2026-01-31
```

## Selecting entities

`--definition` is always required, plus at least one range. Every range you give must match.

| Option | Meaning |
|---|---|
| `--definition=<name>` | Entity definition, e.g. `M.Asset`, `M.Collection`, or your own |
| `--from-id=<n>` / `--to-id=<n>` | ID range, both ends included |
| `--created-from=<date>` / `--created-to=<date>` | Created on or after / before. A date alone as the end means up to the end of that day. UTC. |
| `--modified-from=<date>` / `--modified-to=<date>` | The same for the modified date |
| `--ids=<file>` | A text file with one ID per line. IDs of another definition are left out. |
| `--all` | Every entity of the definition. Use with care. |

Dates are `yyyy-MM-dd` or `yyyy-MM-ddTHH:mm`, in UTC.

## Output

Everything goes to `output\<env>\`:

| File | What it holds |
|---|---|
| `matched-ids_<time>.txt` | The IDs that matched |
| `backup_<definition>_<time>.csv` | One row per entity: Id, Identifier, CreatedOn, CreatedBy, ModifiedOn, every property (`Title [en-US]` for each language) and every relation (`Name (Role)`, IDs joined with `;`) |
| `backup_<definition>_<time>.jsonl` | The same data as one JSON object per line, with exact values (dates, arrays, JSON properties) |
| `delete-log_<time>.csv` | Id, Identifier, Result (`deleted` / `failed`), Message, Time, written as it happens |

The backup holds **metadata only**. For assets, the files themselves are deleted with the asset and are not in the backup.

## Safety

- **The backup always runs before a delete.** If even one entity cannot be backed up, nothing is deleted.
- **You type the count to confirm**: `DELETE 42`. Anything else stops. `--yes` skips this, for scripted runs only.
- **A limit**: if more than `--max` entities match (default 1000), the tool stops. Raise it on purpose.
- **System definitions are blocked**: `M.User`, `M.UserGroup`, `M.Setting`, `M.Script`, `M.Action`, `M.Trigger`, `Portal.Page`, `Portal.PageComponent` and a few others. `--allow-system` overrides this.
- **A range is required**: without one, the tool will not run, unless you pass `--all`.
- **Paced**: `--delay-ms` (default 200) between deletes, with retries on timeouts and throttling.

Start on a sandbox. Run `find` and `backup` first and open the CSV. On a shared or production instance, agree the cleanup with your team before you run `delete`.

## Notes

- If a delete fails (for example, the entity is still referenced and Content Hub refuses), the tool logs it and carries on. Check `delete-log_<time>.csv`.
- If the `Stylelabs.M.Sdk.WebClient` package version gives build errors, pin it in the `.csproj` to the version that matches your instance.
- Never commit `appsettings.local.json` or any client ID, secret or password.

## License

MIT, see [LICENSE](LICENSE).
