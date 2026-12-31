# ms-authz

Authorization component over [OpenFGA](https://openfga.dev/). `ms-authz` itself is stateless — it has
no database of its own; OpenFGA is the only persistence. Each system that needs authorization runs
its **own** instance of ms-authz + OpenFGA (+ OpenFGA's own Postgres) — nothing is shared between
systems except this repo's code, the `Authz.Client` NuGet package, and the OpenFGA model file. Full
design rationale lives in `docs/MS-AUTHZ-SPEC.md` (see §15 for this stateless redesign).

## ⚠️ Security boundary — read this before deploying anything

**ms-authz does not authenticate end users and does not validate JWTs.** Authentication is Keycloak's
job, done entirely by the *consuming* system before it ever calls ms-authz. ms-authz trusts whoever
calls it, gated only by a shared **API key** (`X-Api-Key` header) — the same trust model as
`ms-filestore`.

Concretely: a caller passes a Keycloak user id and a tenant code directly in the request (e.g.
`GET /me/permissions?tenant=jurol&subject=<keycloak-user-id>`), and **ms-authz does not verify either
one against Keycloak.** It assumes the caller already validated the end user's JWT in its own
pipeline.

**Consequence: ms-authz must never be reachable from outside the private network of the system that
owns it.** No public port, no public DNS, ever — in every environment (dev, qa, staging, prod). If you
are wiring this into a new system's infrastructure, treat this exactly like `ms-filestore`: internal
compose network only.

## What it is

- **A catalog.** Roles, the permissions each one carries (directly or by including other roles),
  and their names and descriptions live in a JSON file (`Catalog:Path`, see docs/catalog.example.json
  for the shape), loaded and validated once at startup and served from memory. ms-authz has no
  database of its own.
- **Role assignments in OpenFGA.** "Assign the Vendedor role to this user in jurol" becomes one tuple,
  `user:jurol|<subject> assignee role:jurol|vendedor`. That is the only kind of tuple in the store.
  Consuming systems never write OpenFGA tuples by hand — **ms-authz is the only thing that talks to
  OpenFGA.**
- **The hot-path endpoint**: `GET /me/permissions`, which every business request ultimately depends
  on (through `Authz.Client`'s cache — see below).

## Identifiers (MS-AUTHZ-SPEC.md §4)

Centralized in `MsAuthz.Application/Common/Identifiers/OpenFgaIdentifiers.cs` — nothing else in this
repo concatenates these strings by hand.

| Object | Shape | Example |
|---|---|---|
| User | `user:<tenant>\|<subject id>` | `user:jurol\|8f3c1a94-...` |
| Role | `role:<tenant>\|<role code>` | `role:jurol\|vendedor` |

The separator is `|`, **never `#`** — `#` is OpenFGA's reserved userset separator
(`object#relation`).

**Why the subject carries the tenant too.** OpenFGA has no notion of tenant. With
`user:<tenant>|<subject>` the same person in two tenants is two OpenFGA users, so reading a user's
roles can only ever return that tenant's assignments. This matches reality: each tenant is its own
Keycloak realm, so the subject id is per tenant anyway. Services still filter by the `role:<tenant>|`
prefix as defence in depth against a malformed tuple.

**How `GET /me/permissions` resolves.** One paginated `Read` of the subject's `role:` assignments in
the tenant, then a lookup of each role in the in-memory catalog and a union of their permission codes.
OpenFGA is not asked to evaluate anything, so there is nothing to materialise per tenant and a
catalog change applies to every tenant on the next deploy.

## Endpoints (all behind the API key — MS-AUTHZ-SPEC.md §7)

| Endpoint | For |
|---|---|
| `GET /me/permissions?tenant=&subject=` | Flat list of permission codes. The hot path. |
| `GET /roles` | Readable catalog (roles + the permission codes each carries). |
| `GET /users/{id}/roles?tenant=` | Roles currently assigned to a user in a tenant. |
| `PUT /users/{id}/roles?tenant=` | Replaces the user's role set in that tenant. Body: `{ "roleCodes": [...] }`; the field is required, and an explicit `[]` removes every role. Simultaneous replaces of one user take turns and the last one wins, within a single ms-authz instance. |
| `GET /health` | Liveness, no API key required. Stays healthy when OpenFGA is down. |
| `GET /health/ready` | Readiness, no API key required. `503` when OpenFGA cannot answer or the store is gone. |

Errors are RFC 7807 bodies: `400` for a bad request (unknown role, invalid or overlong identifier), `503` when
OpenFGA is unavailable (worth retrying), `500` for anything unexpected, with the detail only in the log.

## Running locally

No Docker, no real OpenFGA, no database is required to build or test this repo — `dotnet build` and
`dotnet test` both run standalone (see the Testing section). To actually run `MsAuthz.Api` against a
live stack:

1. A reachable OpenFGA instance. Nothing else: on startup ms-authz looks for a store named
   `OpenFga:StoreName` (default `ms-authz`), creates it if missing, and writes the authorization
   model into it if the store has none. The model is embedded in the assembly from
   `openfga/model.json`, generated from the canonical `openfga/model.fga` (see `openfga/README.md`).
   Set `OpenFga:StoreId` / `OpenFga:AuthorizationModelId` only if you want to pin a specific one.
   Once a system has role assignments, set `OpenFga:CreateStoreIfMissing` to `false`: a mistyped store
   name then stops the process instead of starting on an empty store where nobody has a role.
   If OpenFGA is not up yet, ms-authz retries for about thirty seconds and then fails to start.
   There is no per-tenant setup: a tenant exists in ms-authz as soon as a role is assigned in it.
2. A catalog file — `Catalog:Path` in configuration, defaulting to `catalog.json` next to the binary.
   `docs/catalog.example.json` is a small generic example (`appsettings.Development.json` already
   points at it); a real deployment supplies its own. ms-authz does not start with an empty catalog, an
   unknown or repeated property, or a role that declares neither `permissions` nor `includes`.
3. `appsettings.Development.json` in `src/MsAuthz.Api` already points at the conventional local
   OpenFGA port (`8082`).
4. An API key in `Security:ApiKey` (`appsettings.Development.json` already sets one). ms-authz does not
   start without it.
5. `dotnet run --project src/MsAuthz.Api`

The service listens on **port 6010** (MS-AUTHZ-SPEC.md §6), matching the `ms-filestore` family
(6000/6001).

### Docker

`src/MsAuthz.Api/Dockerfile` builds the API image (build context must be the repo root — see the
comment at the top of the file). The catalog file is not baked into the image: the consuming system
mounts its own at `/app/catalog.json` (see the volume in `docker/docker-compose.fragment.yml`).
`docker/docker-compose.fragment.yml` documents the service block a consuming system's infra repo
would add — it is **not** wired into any other repo automatically (this repo does not touch other
repos).

## `Authz.Client` — consuming ms-authz from a .NET system

`src/Authz.Client` is the SDK every .NET system consumes (MS-AUTHZ-SPEC.md §8), same molde as
`FileStore.Client`. It never calls OpenFGA — only ms-authz's own `GET /me/permissions`, and only on a
cache miss.

### Registration

```csharp
using Authz.Client;

// appsettings.json: { "Authz": { "BaseUrl": "http://ms-authz:6010", "ApiKey": "...", "CacheTtl": "00:05:00" } }
// Single-tenant host? Add "DefaultTenantCode": "default" — see the IAuthzRequestContextAccessor section.
builder.Services.AddAuthzClient(builder.Configuration);

// The host MUST also register its own IAuthzRequestContextAccessor — Authz.Client cannot provide
// one generically, since it doesn't know how the host resolves the current tenant/user. See below.
builder.Services.AddScoped<IAuthzRequestContextAccessor, MyAuthzRequestContextAccessor>();

// AddAuthzClient does NOT register the pipeline behavior: only the host knows the right slot.
// Add it in your own MediatR config, after whatever resolves tenant/user, before validation.
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly());
    // ... host behaviors that resolve tenant and user ...
    cfg.AddPermissionAuthorization();
    // ... validation, etc ...
});
```

### `IAuthzRequestContextAccessor`

`PermissionAuthorizationBehavior` needs to know the current request's tenant code and Keycloak
subject id, but `Authz.Client` cannot depend on any host system's own request-context type. Implement
this interface once per host, wrapping whatever it already resolves identity from:

```csharp
// estudio-contable-backend example — the behavior runs AFTER TenantUserAuthorizationBehavior,
// which is what guarantees these are populated (MS-AUTHZ-SPEC.md §9).
public class EstudioContableAuthzRequestContextAccessor(IRequestContext requestContext) : IAuthzRequestContextAccessor
{
    // RealmName, NOT SchemaName: the realm is the tenant's external identity (it's what the
    // frontend sends in X-Tenant); the schema is an internal storage detail. Tenant provisioning
    // must write tuples with this same convention or nothing will ever match.
    public string? TenantCode => requestContext.CurrentTenant?.RealmName;
    public string? SubjectId => requestContext.CurrentTokenUserInfo?.KeycloakUserId;
}
```

#### Single-tenant hosts

A system with no notion of tenant still needs one for ms-authz — the tenant is the namespace every
role and permission tuple lives in, and OpenFGA has no other way to keep two deployments' data apart in
one store. Pick a constant (`default` works) and configure it as `Authz:DefaultTenantCode`. `PermissionAuthorizationBehavior` uses it whenever the accessor's
`TenantCode` is null, so the accessor only has to resolve the subject:

```csharp
public class SingleTenantAuthzRequestContextAccessor(IHttpContextAccessor httpContextAccessor) : IAuthzRequestContextAccessor
{
    public string? TenantCode => null;
    public string? SubjectId => httpContextAccessor.HttpContext?.User.FindFirst("sub")?.Value;
}
```

A subject that cannot be resolved is still denied, default tenant or not.

### Protecting a command/query

```csharp
[RequirePermission("Sales.Write")]
public class CreateInvoiceCommandRequest : IRequest<CreateInvoiceCommandResponse> { }
```

`PermissionAuthorizationBehavior<TRequest, TResponse>` is a MediatR pipeline behavior: a request
without the attribute passes straight through (this is what makes rollout incremental — see
MS-AUTHZ-SPEC.md §9), one with it is checked against the subject's cached effective permissions and
throws `Authz.Client.Exceptions.AuthzForbiddenAccessException` if any listed code is missing.
**`RequirePermission` with multiple codes is an AND**, not an OR — every code must be present. Declaring
it with no codes, or with a blank one, throws `InvalidOperationException` instead of letting the
request through.

`AddPermissionAuthorization` covers both `IRequest` and `IStreamRequest`. MediatR sends streams through a
separate pipeline, so a host that registers only `PermissionAuthorizationBehavior<,>` by hand leaves
`[RequirePermission]` unenforced on its stream requests.

Call it in the host's own MediatR pipeline (see the snippet above), **after** whatever
behavior resolves tenant/user context and **before** validation — so an unauthorized caller never
receives a validation error that discloses details about a resource it cannot access. In
`estudio-contable-backend` that slot is between `TenantUserAuthorizationBehavior` and
`ValidationBehaviour`.

`AuthzForbiddenAccessException` is intentionally independent of any host's exception hierarchy — wire
it into your global exception handler next to your own forbidden-access exception so both map to the
same 403.

### Lookups, caching and outages

Permissions are cached per subject for `CacheTtl`. Simultaneous lookups of one subject share a single
request, and `InvalidateAsync` also discards a lookup already running, so an answer read before a role
change is never cached after it. Reads are retried twice (after 250 ms and 1 s) on a connection failure or
a 5xx, all within `RequestTimeout`; role replaces are never retried. If ms-authz stays down, the call throws
and the request is not authorized.

### `IAuthzAdminClient`

Uncached administration operations, registered separately via `AddAuthzAdminClient`: reading the
role catalog and reading/replacing a user's roles.

## Repository layout

```
src/
  MsAuthz.Api/              Controllers, API-key auth, Program.cs, Dockerfile
  MsAuthz.Application/      Interfaces + services. No infrastructure dependency.
  MsAuthz.Infrastructure/   Catalog file loader + the OpenFGA client
  Authz.Client/             NuGet SDK for .NET consumers
tests/
  MsAuthz.UnitTests/        Identifiers, tenant filtering, role replacement, catalog loading, OpenFGA bootstrap
  Authz.Client.UnitTests/   Attribute, pipeline behaviors, lookups and retries
  MsAuthz.IntegrationTests/ The service against a real OpenFGA; opt-in, not in MsAuthz.slnx
docs/                       MS-AUTHZ-SPEC.md and the example catalog file
docker/                     Dockerfile lives in src/MsAuthz.Api; compose fragment lives here
```

No `MsAuthz.Domain` project — deliberately. See `CLAUDE.md` for that and other repo conventions
(no MediatR/CQRS on the server side, no EF migrations, logging pattern, etc).

## Testing

```bash
dotnet build MsAuthz.slnx
dotnet test MsAuthz.slnx
```

Both run with **no external dependencies** — no Postgres, no OpenFGA. `MsAuthz.Infrastructure`'s
`OpenFgaGateway` is not covered there beyond an unreachable server; instead, the Application layer's services are
tested against in-memory fakes of `IOpenFgaGateway` and `ICatalogRepository`
(`tests/MsAuthz.UnitTests/TestDoubles/`). This is deliberate: the interfaces those services depend on
are the actual contract worth testing at this layer, and it keeps the whole suite runnable offline.
`CatalogFileLoader` itself — the one piece of Infrastructure with real logic worth testing directly —
is covered against real temp files in `tests/MsAuthz.UnitTests/Catalog/`.

The integration tests need a running OpenFGA and create their own store in it. CI runs them, and also builds
the image and starts it:

```bash
docker run -d --rm --name openfga-it -p 127.0.0.1:8089:8080 openfga/openfga:v1.19.0 run
OPENFGA_API_URL=http://127.0.0.1:8089 dotnet test tests/MsAuthz.IntegrationTests
```
