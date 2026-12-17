# HTTP contracts

Start the stack and open `/openapi/v1.json` for the runtime OpenAPI document. Use JSON. Send `X-Radar-Request: 1` on POST, PUT and DELETE. Use the session cookie returned by login or registration.

| Method and path | Result |
| --- | --- |
| GET /health | Database readiness |
| GET /api/summary | Observed inventory counts, highlights and recent reductions |
| GET /api/sources | Public source identifiers and display names |
| GET /api/listings | Paged inventory filtered and ordered in PostgreSQL |
| GET /api/listings/{id} | Details, price and availability history, provenance, market/reference analysis and similar inventory |
| POST /api/auth/register or /api/auth/login | Session for the supplied email and password |
| POST /api/auth/logout | End the session |
| GET /api/me | Current email and administrator role |
| GET /api/me/favorites | This user's followed inventory |
| PUT or DELETE /api/me/favorites/{id} | Follow or unfollow |
| GET or POST /api/me/searches | List or create searches and interest profiles |
| PUT or DELETE /api/me/searches/{id} | Edit or remove an owned search |
| GET /api/me/alerts | Latest 250 personal alerts |
| PUT /api/me/alerts/{id}/read | Mark an owned alert read |
| GET or POST /api/admin/sources | List or register a provider configuration |
| PUT /api/admin/sources/{id} | Edit schedule and configuration |
| POST /api/admin/sources/{id}/run | Queue a collection; a concurrent run returns 409 |
| GET /api/admin/runs | Last 200 collection outcomes, counts and diagnostics |
| GET /api/admin/duplicates | Pending cross-source matches |
| PUT /api/admin/duplicates/{id} | Resolve using `{"accept":true}` or false |
| POST /api/admin/references/import | Upsert a JSON array of up to 5,000 reference rows |

A listing search returns `{items,total,page,pageSize}`. Supply `q` for text, `minPrice`, `maxPrice`, `minYear`, `maxYear`, `minMileage`, `maxMileage`, `availability`, `firstSeenAfter`, `reduced` or `belowReference`. Facets accept comma-separated or repeated values: make, model, version, engine, fuel, transmission, bodyType, color, city, state, equipment and sourceId. Prefix with exclude and capitalize the facet, e.g. `excludeColor`. Sort by relevance, price, discount, mileage, recent, reduction, score or distance. Pass lat/lng for distance ordering and radiusKm for an optional straight-line radius. The maximum page size is 100.

Save a search with `{"name":"Hatches","query":"bodyType=Hatch&maxPrice=65000","notify":true,"isInterestProfile":true}`. Pass the owned profile ID in `?profileId=...` on listing detail to compute personal fit.

Reference import takes `brand, model, version, fuel, modelYear, price, month, source, code, isDemo`. The month uses its first ISO calendar day. Supply the actual source and reference period. A local file can be posted with curl's `--data-binary @prices.json`, an administrator cookie and the two headers above (content type application/json). External FIPE access is optional.
