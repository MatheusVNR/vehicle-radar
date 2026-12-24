# Architecture

```mermaid
flowchart LR
    Browser[React browser] --> Edge[Same-origin nginx]
    Edge --> API[ASP.NET Core API]
    API --> PG[(PostgreSQL)]
    Worker[Background collection worker] --> PG
    Worker --> Inputs[Inventory files and permitted public sources]
```

### Persistence and ownership

```mermaid
erDiagram
    CollectionSource ||--o{ CollectionRun : schedules
    CollectionSource ||--o{ Listing : publishes
    Vehicle ||--o{ Listing : groups
    Listing ||--o{ ListingHistory : changes
    Listing ||--o{ DuplicateCandidate : compares
    ReferencePrice o|--o{ Listing : matches
    IdentityUser ||--o{ Favorite : owns
    Listing ||--o{ Favorite : tracked
    IdentityUser ||--o{ SavedSearch : defines
    SavedSearch o|--o{ Alert : triggers
    Listing ||--o{ Alert : concerns
```

### Decisions

1. One database hosts Identity, inventory and monitoring. The API and worker have separate lifecycles. The worker continues collecting when the browser is closed. A manual API command writes a pending run and returns immediately.
2. Retain the source-specific listing even when two listings describe the same vehicle. Separate observed facts, missing inputs and comparison signals. Compare only compatible reference records and keep demo and real observations segregated in analytics.
3. Match saved search criteria in the worker using the same domain predicates as the API. Use indexes and database ordering before pagination. Keep user identifiers server-side.
4. Authenticate with HTTP-only same-site cookies. A custom mutation header and same-origin deployment protect state-changing requests. Bootstrap administrators through environment configuration. An existing ordinary account cannot become an administrator through bootstrap.
5. Read-only import mounts and an outbound host policy separate untrusted inventory from application credentials. Keep disabled or unconfirmed pilot sources out of the default schedule.

See [collector operation](collectors.md) and [HTTP contracts](api.md).
