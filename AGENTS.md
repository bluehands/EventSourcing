# Essential persistence invariants

- **Ordered, atomic batches:** persist events in input order, with `CommandProcessed` last for command appends. Commit the whole batch atomically; acknowledge success only after durable commit.
- **Polling-safe publication:** once a higher position is visible, no lower position may become visible later. Pollers advance their checkpoint past observed positions; late lower positions are permanently missed. Sequence/identity allocation order alone does not ensure commit order. Gaps are acceptable; reads must use position comparisons, not assume contiguous positions.

For PostgreSQL persistence changes, load `postgres-persistence`. For benchmark execution, comparison or reporting, load `event-store-benchmarking`. Project skills live in `.opencode/skills/`.

# Running tests

- Postgres tests are skipped without a database. Start one with `docker run --detach --rm --name eventsourcing-postgres-test --publish 127.0.0.1:55432:5432 --env POSTGRES_PASSWORD=eventsourcing-test postgres:18`, then set `TEST_POSTGRES_CONNECTION_STRING` to `Host=127.0.0.1;Port=55432;Username=postgres;Password=eventsourcing-test` and `TEST_POSTGRES_REQUIRED` to `true`. Run `dotnet test --project src/EventSourcing.Test`.
- Use `127.0.0.1`, not `localhost`: with Docker Desktop on Windows, `localhost` made the suite take minutes instead of seconds and caused connection timeouts.

# Documentation

- The root `README.md` is the GitHub-facing entry point and advertisement. Keep it focused on the project's value, capabilities, and approachable getting-started guidance. Do not add implementation details, database administration instructions, benchmark tables, or other deep technical documentation there.
- Put technical details in the relevant project folder or dedicated documentation, and use concise links from the root README when useful. Benchmark plans and result overviews belong in `src/EventSourcing.Benchmarks/`.
