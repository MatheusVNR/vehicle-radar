# Vehicle Radar

Radar de Veículos monitors Brazilian used-car listings. Write UI copy in Brazilian Portuguese and technical documentation in English.

- Keep the ASP.NET Core API and collection worker independently executable against the same PostgreSQL schema. The API queues work. Only the worker fetches inventory.
- Keep identity, normalization, history, reference matching and offer analysis in VehicleRadar.Infrastructure. Apply EF migrations to an isolated PostgreSQL database when changing persistence.
- Treat imports and remote content as untrusted. Retain provenance. Activate remote sources only within their documented access conditions. Never mark inventory unavailable after an incomplete or failed run.
- Serve the React application and its API on the same origin. Scoped user data always derives its owner from the authenticated principal.
- Exercise the real PostgreSQL and browser paths described in README.md. Use labeled fixtures for deterministic tests and identify live checks separately.
- Commit coherent reviewed increments using English Conventional Commits. Keep local planning, requirements, credentials, package caches, build output and imported inventory out of Git. Do not push or publish without an explicit request.
