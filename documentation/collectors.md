# Collection and source configuration

The API saves source configuration and queues manual runs. Run `VehicleRadar.Worker` separately with the same `ConnectionStrings__Radar` and `Scoring` configuration. The database schema must already be migrated. The worker reports liveness at `/health/live` and PostgreSQL connectivity at `/health/ready`. The default listener is `127.0.0.1:8081`.

The worker uses a PostgreSQL advisory lock to elect a scheduler. It records each claim, starts no more than one run per source, and processes queued manual runs before scheduled runs. Each claim moves the source's `NextRunAt` forward by its interval. After a restart the next leader marks interrupted runs failed and makes their enabled sources due again. `Collection__ParallelSources` sets the number of active sources, default `3`. `Collection__PollSeconds` defaults to `2`.

Successful full inventories can confirm that missing listings are unavailable. Imports and remote feeds are considered limited unless `inventoryIsComplete` is explicitly enabled. A malformed response, rejected row, conflicting duplicate, request failure, pagination loop or page limit prevents disappearance updates. Partial runs can retain observations from earlier pages and record a safe diagnostic. Each observation retains its source, external identifier, and sanitized field values. The worker emits run and source IDs in structured logs, plus collection duration, response times, outcomes and listing counts through OpenTelemetry. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to export them.

## Register a source

Use **Administração** in the application to save the provider, endpoint, interval, timeout, concurrency and configuration JSON. For remote sources, schedule only within documented usage terms or owner approval and record that basis in `authorizationReference`. An administrator explicitly selects the local file feed; its optional `authorizationReference` can record provenance. The interval and timeout are per source. HTML detail fetching uses up to four concurrent requests per source and up to one in flight per host across all sources. Requests to a domain are spaced using `requestsPerMinute`, default `10` and capped at `60`. The worker verifies robots rules, honors `Retry-After`, and retries transient failures twice with exponential backoff and jitter.

| Provider | Configuration |
| --- | --- |
| `api` | Set the HTTPS endpoint and `authorizationReference`. Use `itemsPath` and `nextPath` for a nested JSON feed, with optional `fields` mapping each canonical field to a dot-separated path. By default the response can be an array or an object with `listings` and `next`. |
| `html` | Set the HTTPS endpoint and `authorizationReference`. Supply `itemSelector` and `fields` for listing cards. Leave `itemSelector` unset to read vehicle objects from JSON-LD. |
| `javascript` | Configure a static HTML or JSON-LD mapping and add a `waitSelector` that indicates the inventory loaded. Enable `Collection__EnableBrowser=true` and install Chromium for the worker's Playwright package. Set `PLAYWRIGHT_BROWSERS_PATH` if Chromium is installed to a shared or custom location. The worker routes document, script and read-only API traffic through its guarded fetcher. |
| `file` | Put a CSV or JSON feed selected by an administrator in the worker directory configured with `Collection__ImportDirectory`. Set `fileName` to its base name. `authorizationReference` is optional and can record provenance. CSV accepts commas or semicolons as delimiters. |
| `demo` | The worker seeds **Estoque demonstrativo** on initial setup. Set `Collection__EnableDemo=false` to skip initial seeding in a new database. An existing demo source can be disabled in **Administração**. |

Remote collection uses HTTPS on the default port, including pagination and redirects. The source endpoint's host is always included. List any additional authorized hosts in `allowedHosts`. DNS and connections are restricted to public addresses. Remote providers enforce size, pagination and listing count limits. Use `maxPages` to set a page budget. The default is `20` and valid values extend from `1` to `100`.

Authenticated APIs can use an `apiSecretName`, which refers to `Collection__ApiTokens__<name>__Host` and `Collection__ApiTokens__<name>__Value` in worker configuration. Supply the bearer value through the deployment's secret store. The worker sends it only to the configured entry host.

### Map HTML fields

Map fields to selectors relative to each card, such as `.price`. Use `::attr(href)` on a selector to read its link or `:scope::attr(data-id)` to read an attribute of the card itself. Optional `fieldPatterns` can extract a single group from a mapped value using .NET regular-expression syntax with non-backtracking enabled. Set `defaults` for fields such as `city`, `state` or seller when they apply to every item.

The worker reads the `href` of the next link from `nextSelector`. The default matches `rel=next`. An optional `nextPattern` extracts one capture from a known next-link format before the worker resolves it against the current page. When explicitly verified against the source, use `emptySelector` to recognize an empty stock page. An HTML inventory can use `detailSelector` to follow a bounded set of detail links instead of reading cards directly.

### Import a local file

An administrator-selected import can use this configuration for an incremental CSV or JSON feed. Add `authorizationReference` when it is useful to preserve the file's provenance.

```json
{
  "fileName": "inventory.csv",
  "inventoryIsComplete": false
}
```

CSV files use a UTF-8 header and quoted values where applicable. A small fictitious example follows.

```csv
externalId;brand;model;version;modelYear;fuel;price;city;state
example-001;Fiat;Argo;Drive 1.0;2022;Flex;"57.900,00";Maringá;PR
```

JSON can contain an array or an object with a `listings` array. Use `fields` to map alternative CSV headers or JSON paths. Both formats accept an external ID or a valid original URL, and require brand and model for an available listing. Optional fields include version, manufacture and model years, mileage, transmission, price, currency, location, seller, and original URL. Save the source and queue a run in **Administração**. Files stay in the import directory and are excluded from Git.

The bundled demonstration fixtures contain nine labeled fictional listings. A baseline collection is followed by a second collection with three price reductions. The worker also seeds three synthetic December 2026 reference prices under **Tabela demonstrativa Radar**. These match exact demo versions only. The remaining demo listings demonstrate missing-reference or market-only analysis.

## Regional compatibility checks

These are one-time, one-page compatibility results, not an authorization to collect on a schedule or republish dealer inventory. The templates remain disabled and incomplete. No recurring schedule or republication permission has been granted. Photos, descriptions and dealer contact details were excluded from these checks.

On December 9, 2026, private page snapshots were parsed by the worker and their minimal observations were persisted to an isolated PostgreSQL database:

| Inventory | HTTP / robots result | Observations |
| --- | --- | ---: |
| [Vivare Multimarcas](https://vivaremultimarcas.com.br/estoque/carros) | HTTP 200. `robots.txt` returned 200 with no restriction on the tested stock path. | 16 |
| [Inova Multimarcas](https://www.inovamultimarcasmga.com.br/estoque) | HTTP 200. `robots.txt` returned 200 with no restriction on the tested stock path. | 16 |
| [Neo Alves Multimarcas](https://neoalvesmultimarcas.com.br/veiculos) | HTTP 200. `robots.txt` returned 404. The returned stock included motorcycles. | 17 |

On December 16 local time (December 17 UTC), a separate one-page request through the worker's production HTTP transport passed for all three endpoints: Vivare 16, Inova 16 and Neo Alves 19 observations. This was a fresh compatibility probe; it did not authorize recurring access or republication.

Vivare and Inova advertise next-page links. The probe used a one-page budget. Barracão Multimarcas served a JavaScript loading shell, so its listings were outside this static compatibility check. Elite was excluded after `robots.txt` returned HTTP 403. Marketplace or dealer data can be added by authorized feed or export where direct collection is unavailable.

The [pilot templates](pilots) provide endpoint and parsing settings for manual entry. The `configuration` member belongs in the UI's configuration JSON field. The endpoint, interval, timeout and concurrency belong in the source fields. Keep the source disabled until its intended use has been agreed. No dealer source is seeded automatically. These checks cover only one page and observed layouts; they do not establish completeness, continuing availability, permission, or stable parsing. Inova and Vivare expose pagination, and Neo Alves included motorcycles. Do not infer inventory removals from these partial observations.

## Test collection

`dotnet test tests/VehicleRadar.CollectorTests` exercises deterministic HTML, JSON, CSV and HTTP fixtures. The cases cover layout changes, missing fields, invalid prices, pagination, unexpected responses, retries, conflicting and identical duplicates, robots and egress validation, and demo history input.

The [snapshot probe](../tests/VehicleRadar.CollectorTests/PilotSnapshotTests.cs) uses the worker's parser on local files. Set `RADAR_PILOT_SNAPSHOT_DIRECTORY` to a private directory containing `vivare.html`, `inova.html` and `neoalves.html`, then run `dotnet test tests/VehicleRadar.CollectorTests --filter Category=PilotSnapshot`. Its expected counts (16/16/17) are the December 9 snapshots. Optionally set `RADAR_PILOT_TEST_DB` to an isolated PostgreSQL database whose name starts with `vehicle_radar_pilot`; this applies migrations and persists disabled sources and minimal observations, leaving test data behind. The separate [live HTTP probe](../tests/VehicleRadar.CollectorTests/PilotSnapshotTests.cs) is skipped by default; set `RADAR_PILOT_LIVE_CHECK=true` and run `dotnet test tests/VehicleRadar.CollectorTests --filter Category=PilotLive` only when a one-time request is authorized. It makes real requests to all three endpoints, uses a one-page budget and does not persist inventory. Do not run it as a recurring check.
