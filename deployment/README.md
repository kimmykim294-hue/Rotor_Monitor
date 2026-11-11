# Separate development and production configuration

The two machines use independent PostgreSQL services. `127.0.0.1`/`localhost`
means the machine running the API. A database called `rotor_monitor` on each
machine does not share data. Publishing code does not copy databases.

## Development

`dotnet run --project Rotor_Monitor_Api` selects Development using launchSettings.
`appsettings.Development.json` enables Swagger and MES production sync.
Keep the development connection string in the developer's environment or .NET
user secrets. Never paste the production password into the repository.

Example connection string structure (replace the password locally):

```text
Host=127.0.0.1;Port=5432;Database=rotor_monitor;Username=postgres;Password=YOUR_DEV_PASSWORD
```

The application reads `ConnectionStrings:RotorMonitor`, or the environment
variable `ConnectionStrings__RotorMonitor`.
An environment variable takes precedence over JSON and user secrets. Check the
startup line for environment, host, port, database and worker enabled status;
it does not print the password. The VS Code database explorer connection is
independent of the backend connection.

MES sync is enabled in both Development and Production, every 10 minutes.
Each API writes snapshots to its own configured database and needs valid MES and
bearer credentials from login. To temporarily disable sync on either machine,
set `MesArchive__ProductionSyncEnabled=false` and restart that API. Remove the
override and restart to restore the configured behavior.

## Production: 10.204.32.146

1. Keep the production connection string in its existing protected local
   configuration or `ConnectionStrings__RotorMonitor` environment variable.
   The scheduled-task account/process must receive this setting. It should point
   to `localhost:5432`, database `rotor_monitor`, user `rotor_app`.
2. Copy `appsettings.Production.example.json` beside the published executable
   **once**, renaming it `appsettings.Production.json`. Review and merge with any
   existing production settings instead of overwriting them. This enables Swagger
   and MES sync every 10 minutes, with the API listening on port 5098 and the
   frontend origin at port 8080.
3. Set the task action to the executable with arguments `--environment Production`.
   Set **Start in** to the publish directory. The API also resolves its content
   root beside the executable, so a scheduler working directory such as System32
   does not cause it to lose its JSON settings.
4. Set the task's multiple-instance rule to **Do not start a new instance**. This
   change does not implement a distributed worker lock. Do not run several API
   copies against this database without additional coordination.
5. Confirm startup logs say `Production`, the expected local database, and
   `MES sync=True`. The worker also needs valid MES and bearer credentials created
   by a successful login. Enabling the worker alone does not create credentials.

`Swagger:Enabled` defaults to false outside Development if omitted; the production
file enables it. The shipped common settings, development settings and production
template all enable MES sync. An explicit environment or machine-specific override
can still disable it. No database environment marker or IP lock is added.

## Production Swagger

Open `http://10.204.32.146:5098/swagger/`. Anonymous browsers are redirected to an
admin sign-in page. The existing authentication service validates credentials;
the API verifies the returned JWT and requires **Admin** or **Rotor_Admin**.
Both the Swagger UI assets and `/swagger/v1/swagger.json` are protected.

Documentation access uses an encrypted, HttpOnly, SameSite=Strict cookie limited
to `/swagger`, expiring after at most 20 minutes (or when the JWT expires).
It never authenticates business API requests. Use Swagger's **Authorize** button
with a valid bearer token for Try it out; all existing endpoint permissions apply.
The page title identifies the environment. To immediately clear documentation
access, remove the `rotor_swagger_access` browser cookie.

The existing deployment uses HTTP. Admin authorization does not encrypt traffic:
use HTTPS on the production access path before treating credentials as protected
in transit. The cookie uses Secure when the API request is HTTPS. This change
does not configure IIS certificates, reverse proxying or forwarded headers.

## Subsequent updates

Publish to a separate staging directory, stop the scheduled task and its API
process cleanly, copy the new application files, then start the task again.
Never delete the destination directory or mirror the staging folder with deletion.

Preserve these machine-owned settings/data:

- `appsettings.Production.json` and environment variables;
- `DataProtection-Keys` (or the existing configured external key-ring directory);
- any other machine-specific secrets and logs.

Development and production JSON overrides are excluded from publish output.
The production example is a deployment template, not an automatically loaded file.
The common `appsettings.json` is shipped with the code: keep production overrides
in the production file or environment, not in that common file.

Do not restore the development database onto production for code updates. If a
release includes migrations, inspect them and back up **production** first: the
API currently applies pending migrations automatically at startup. The WO group
feature adds migration `AddWorkOrderGroupSummaries`; see [group rollout notes](work-order-groups.md).
Frontend hosting and IIS port 8080 are unchanged.

If the server IP changes, local PostgreSQL connections still work. Update the
frontend's API URL and production CORS origin if they use literal IP addresses.

## Optional: allow automatic migrations through rotor_app

The default least-privilege approach runs migration SQL with a database owner.
If operations explicitly chooses automatic startup migrations instead, run
`transfer-public-ownership-to-rotor-app.sql` once as `postgres` while connected
to `rotor_monitor`, then run the release migration. The script transfers only
non-extension tables, sequences, views and functions in schema `public`.

This makes `rotor_app` capable of altering and dropping application schema
objects, in addition to normal data access. Treat compromise of the application
credential as a schema-level database incident. Back up the database, stop the
API during the ownership transfer, retain the script output, and use a distinct
strong password for `rotor_app`.
