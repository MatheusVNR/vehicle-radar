# Radar de Veículos

Radar de Veículos tracks asking prices and availability across Brazilian used-vehicle inventories. The initial regional adapters cover Maringá, Paraná. The search accepts listings from across Brazil.

![Radar de Veículos home page showing labeled demonstration inventory](documentation/screenshots/home.webp)

[View the home page on a mobile screen](documentation/screenshots/home-mobile.webp)

## Run locally

Install Docker Desktop or Docker Engine with Compose v2. From the repository root, copy `.env.example` to `.env`. Set `POSTGRES_PASSWORD` to a random hexadecimal string. For administration, set `RADAR_ADMIN_EMAIL` to an unused address and `RADAR_ADMIN_PASSWORD` to a unique password with at least 10 characters, including uppercase, lowercase, a number and a symbol. Both admin fields may be left blank when using only buyer features.

```sh
docker compose --parallel 1 up --build -d --wait
```

Open [the application](http://localhost:5173). The API applies migrations before the worker starts. On first launch the demonstration worker collects a labeled historical snapshot and schedules a follow-up after ten seconds. Refresh the home page to see price changes. PostgreSQL and the cookie keyring use named volumes. `docker compose stop` stops the application and keeps them. Use `docker compose logs --tail 50 worker` for collection diagnostics.

| Variable | Purpose |
| --- | --- |
| POSTGRES_PASSWORD | Local database password, required |
| RADAR_PORT | Loopback port for the web application, default 5173 |
| RADAR_DEMO | Seed illustrative inventory on first start, default true. Use the administration page to disable an existing source |
| RADAR_ADMIN_EMAIL, RADAR_ADMIN_PASSWORD | Optional first-run administrator. Existing ordinary accounts cannot be elevated this way |
| RADAR_HTTPS_COOKIES | Require HTTPS cookies when deployed behind a TLS endpoint |

## Explore

- Search for HB20. Combine make, version, year, price, mileage, location, equipment, exclusions and source filters. Copy the URL to share the search.
- Open a listing to see observed prices, availability, comparable asking prices, reference month, source and score factors. Distance refers to straight-line distance between supplied coordinates.
- Compare up to four listings. Register an account to follow vehicles, save searches, maintain interest profiles and receive in-app notifications.
- Administrators configure sources, request a run, see its outcome and resolve potential duplicate vehicles. Observed prices and source listings retain their identities after a duplicate review.
- The worker reads demo fixtures, UTF-8 CSV and JSON files, authorized APIs, static HTML, JSON-LD and explicitly configured JavaScript inventories. Each remote source has an allowlist, limits and access conditions. Three disabled regional templates have one-time compatibility results; no recurring collection or republication permission is granted. See [collector setup and pilot results](documentation/collectors.md), including the [snapshot/PostgreSQL probe](tests/VehicleRadar.CollectorTests/PilotSnapshotTests.cs#L21) and [live HTTP probe](tests/VehicleRadar.CollectorTests/PilotSnapshotTests.cs#L62).

## Import inventory

Place a UTF-8 file under `imports/`. For example, a partner CSV can provide these column headings:

```csv
externalId,brand,model,version,modelYear,price,mileage,city,state,originalUrl
```

Sign in as an administrator, choose **Nova fonte**, choose the file provider and enter `{"fileName":"inventory.csv","inventoryIsComplete":false}` in the configuration field. Activate the source and request a run. For JSON, supply a top-level array of observations or an object with a `listings` array. Use stable identifiers across runs. Set completeness only when the file represents the full known inventory, including removals. Use the demonstration checkbox for fictional observations.

Reference prices use a separately attributed source and month. Post an authorized reference JSON file to the administrator import endpoint. The bundled illustrative table is labeled in the data. Live FIPE connectivity requires a compatible source and access conditions. [API and import formats](documentation/api.md)

## Architecture and operation

React, TypeScript, Vite, Tailwind, TanStack Query and Chart.js power the pt-BR interface. A same-origin nginx gateway fronts the ASP.NET Core 10 API with Identity. EF Core stores inventory and monitoring state in PostgreSQL 17. A separate .NET worker processes scheduled and manual collection runs. Logs contain source and run IDs. The API returns a correlation ID and database readiness at `/health`. The worker exposes internal readiness at `/health/ready`. Configure an OTLP receiver through `OTEL_EXPORTER_OTLP_ENDPOINT` on either service to export telemetry. [Architecture, decisions and data model](documentation/architecture.md)

For native development install .NET SDK 10, Node 22.14+ and PostgreSQL 17 with pg_trgm. Set `ConnectionStrings__Radar` for the API and worker. Run `dotnet run --project src/VehicleRadar.Api`, then `dotnet run --project src/VehicleRadar.Worker`. In `src/VehicleRadar.Web`, run `npm ci` and `npm run dev`. Vite proxies to the API on port 5080. The application also exposes [runtime OpenAPI](http://localhost:5173/openapi/v1.json).

## Tests

Build with `dotnet build VehicleRadar.slnx`. Run `dotnet test tests/VehicleRadar.UnitTests` and `dotnet test tests/VehicleRadar.CollectorTests` for deterministic checks. Optional collector tests use explicit environment settings as described in the collector guide.

For HTTP integration tests start an isolated PostgreSQL instance:

```sh
docker compose --env-file .env -f deploy/postgres.test.yml up -d --wait
```

Set `RADAR_TEST_POSTGRES` to `Host=127.0.0.1;Port=55438;Database=postgres;Username=postgres;Password=<test password>`. Run `dotnet test tests/VehicleRadar.IntegrationTests`. The suite creates and drops its own uniquely named database. The scheduler suite accepts `RADAR_WORKER_TEST_DB` pointing to a fresh database named with the prefix `vehicle_radar_worker`.

For browser tests, use a separate Compose project and port with `docker compose -p radar-e2e -f docker-compose.yml -f deploy/compose.test.yml up -d --build --wait`. Set `RADAR_PORT` before starting it, and point `PLAYWRIGHT_BASE_URL` at that port. The override mounts the test import fixture. Provide the test administrator's email and password as `Admin__Email` and `Admin__Password`. In `tests/VehicleRadar.EndToEndTests`, run `npm ci`, `npx playwright install chromium` and `npm test`. In `src/VehicleRadar.Web`, run `npm run lint` and `npm run build`. GitHub Actions defines the same build, test and Compose checks.

## Coverage and next steps

The pilot can check dealer HTML layouts and preserve their observed factual fields. Dealer sites may change their layouts, impose limits or require a feed agreement. The default deployment serves labeled demonstration data; future regional expansion depends on ongoing sources and agreed data rights. An insufficient comparable sample leaves statistics unknown. Scores describe the advertised offer and available evidence. Mechanical condition requires an independent inspection. Notifications are currently delivered in the application.

Possible next increments include partner feeds with standing permission, authorized monthly reference updates and optional email delivery. [Contribution guide](CONTRIBUTING.md)

Original code is available under the [MIT license](LICENSE). Seller content and images remain subject to their respective terms. The home-page photograph is an AI-generated editorial illustration. [Third-party dependency licenses](documentation/dependencies.md)
