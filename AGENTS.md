# Agent Notes

Working notes for anyone (human or AI) changing this codebase. Read this before
touching the project. See README.md for user-facing setup.

## Layout at a glance

- `TinyTools.slnx` — solution in the new .NET 10 XML solution format (not `.sln`).
- `TinyTools.Web/` — ASP.NET Core Razor Pages app. All tools are pages under
  `TinyTools.Web/Pages/` (one page + page-model class per tool); shared layout
  in `Pages/Shared/_Layout.cshtml`. Tool conversion logic lives in plain C#
  classes (create `Tools/` as the first converter lands) so it is unit-testable
  without MVC.
- `TinyTools.Tests/` — xUnit test suite, project-references `TinyTools.Web`.
  Add one test class per tool/converter.
- `Dockerfile` + `docker-compose.yml` — multi-stage image (sdk:10.0 →
  aspnet:10.0); compose serves the app on host port 8080.

## Working rules for agents

- **Docs are part of the change.** Update AGENTS.md (layout, quirks, invariants,
  gaps) and README.md (user-facing behavior, artifact formats) in the same
  commit as the code they describe. Remove notes that become irrelevant — a
  stale doc is worse than none; do not accrete dead instructions.
- **Delegate discovery and mapping to subagents.** Inventory sweeps (every site
  touching X, artifact read/write contracts), library edge-behavior probes, and
  design-option research go to `explore`/`general` subagents; work from their
  compact reports (file:line facts, plan proposals with tradeoffs — summaries,
  not file dumps). Keep parent-agent context for decisions, design judgment,
  and edits; push reading/exploration down to reduce parent token usage.
- **Code-review loop after nontrivial changes.** Launch a review subagent over
  the diff/changed files; it reports suspected bugs and misalignment with the
  original request back to the parent. Fix what's real, re-run tests + smoke,
  and iterate while it keeps finding substantive issues — bounded (roughly
  2–3 rounds) and always in service of the original task, not gold-plating.

## Environment quirks (all observed, not hypothetical)

- **`dotnet` PATH setup:** the official `.pkg` (dotnet-sdk-10.0.404-osx-arm64)
  installs to `/usr/local/share/dotnet` and makes it discoverable via
  `/etc/paths.d/dotnet` — macOS runs `path_helper` from `/etc/zprofile`, which
  applies **only to new login shells**. Already-open terminals and
  non-login shells (VS Code integrated terminal, scripts, this agent harness)
  never pick it up, and the pkg deliberately creates no `/usr/local/bin/dotnet`
  symlink (see dotnet/sdk#50990 — Microsoft discusses it, hasn't shipped it).
  Consequence: automation shells need `/usr/local/share/dotnet/dotnet` by full
  path, `zsh -lic '...'`, or a user-created `/usr/local/bin/dotnet` symlink.
  Quirk: `/etc/paths.d/dotnet-cli-tools` contains a literal `~/.dotnet/tools`
  that `path_helper` can't expand, so `dotnet tool` installs aren't on PATH.
- **Docker Desktop** is installed (CLI at `~/.docker/bin`, on login-shell PATH;
  daemon verified running). Automation shells may need the full
  `~/.docker/bin/docker` path.
- `dotnet new sln` on SDK 10 creates **`TinyTools.slnx`**, not `.sln`. CLI
  commands must reference the `.slnx` name.
- `dotnet sln <file> add` works with paths, but `dotnet add reference` needs to
  be run from inside the referencing project's directory.
- HTTPS: the container exposes plain HTTP only (`ASPNETCORE_URLS=http://+:8080`)
  and `app.UseHttpsRedirection()` was deliberately removed — a redirect would
  target an unmapped 443 in Docker. Local HTTPS dev relies on the Kestrel
  `https` launch profile (dev cert).

## Hard invariants (tests enforce some; think before breaking the rest)

- Target framework is `net10.0` everywhere (Web + Tests); bump deliberately and
  update the Docker base images (`mcr.microsoft.com/dotnet/{sdk,aspnet}:10.0`)
  in the same change.
- Conversion/tool logic stays in plain C# classes, not in page-model methods,
  and gets unit tests in `TinyTools.Tests/`. Page models are thin adapters.
- Each tool is a Razor page under `TinyTools.Web/Pages/` linked from the home
  page once it exists.
- The app must not re-enable `app.UseHttpsRedirection()` without also mapping
  an HTTPS port in `docker-compose.yml`.

## Known gaps (be honest about these in any work)

- Test suite is a single placeholder smoke test until real tools land.
- No HTTPS/TLS story inside the container; termination (if any) is an upstream
  deployment concern.
- LICENSE still contains the `[Year]` placeholder from the MIT template —
  needs the owner's decision.

## Getting starteds

Common commands (see README.md for full details; in shells that don't source
`~/.zprofile`, use the full `/usr/local/share/dotnet/dotnet` path — see quirks):

```bash
dotnet build TinyTools.slnx
dotnet run --project TinyTools.Web          # http://localhost:5049
dotnet test TinyTools.slnx
docker compose up --build                   # http://localhost:8080
```

## Testing

Single xUnit project; run the whole suite with:

```bash
dotnet test TinyTools.slnx
```

Filter a single class/test with `--filter "FullyQualifiedName~SmokeTests"`.