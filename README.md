# TinyTools

_A collection of small web tools, primarily converters for common file formats._

## Platform Specifications

- **.NET SDK:** 10.0 (target framework `net10.0`; SDK 10.0.404 is used locally)
- **Web:** ASP.NET Core Razor Pages (`.cshtml`) with Bootstrap 5 / jQuery from the
  default template — intentionally simple, no SPA framework or JS build step
- **Tests:** xUnit
- **Solution format:** `.slnx` (the XML solution format introduced with .NET 10;
  requires SDK 10+ or a recent Visual Studio)
- **Storage/DB:** none — tools are stateless converters

## Building

```bash
dotnet build TinyTools.slnx
```

## Running

Run locally against the .NET SDK:

```bash
dotnet run --project TinyTools.Web        # http://localhost:5049
dotnet run --project TinyTools.Web --launch-profile https   # https://localhost:7273
```

Run the test suite:

```bash
dotnet test TinyTools.slnx
```

## Docker

The container listens on plain HTTP on port 8080 (TLS is expected to be
terminated by an upstream reverse proxy, if any):

```bash
docker compose up --build       # serves http://localhost:8080
```

The image is multi-stage (`sdk:10.0` build → `aspnet:10.0` runtime); the
compose file builds it from the repo root.
