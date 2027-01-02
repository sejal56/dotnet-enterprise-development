# Multi-Tenant Notes API (ASP.NET Core Minimal API)

## Purpose
Several customers share one notes API. Each customer, or tenant, must only see and change its own notes.

## Concept
- An **endpoint filter** on the `/api/notes` route group reads the `X-Tenant-Id` header. Missing, repeated and unknown tenants are rejected with `400 Bad Request`.
- Each request has a **scoped** `TenantContext` and `NoteRepository`. The context cannot switch tenants during a request.
- Notes from all tenants live in one shared store. The repository applies a **tenant filter** to every read and write, and fails if no tenant was resolved.
- Each tenant numbers its own notes. Accessing a note that exists only in another tenant returns `404 Not Found`.
- `/health` is outside the tenant route group and needs no tenant header.

Stack: C# / .NET 10, ASP.NET Core minimal APIs, xUnit. Two local demo tenants, `acme` and `globex`, are configured. Notes are stored in memory and reset when the app stops. No external service is used.

**The tenant header is for demonstration only.** Any caller can send either tenant's name. A production API must authenticate the caller and verify that it is allowed to access the requested tenant. In EF Core, a global query filter would apply the same isolation rule to database queries.

## How to run
Requires the .NET 10 SDK.

```bash
dotnet run --project src/MultiTenantApi --urls http://localhost:5083
```

In another terminal, starting from a fresh application:

```bash
base=http://localhost:5083

curl -s -X POST $base/api/notes -H 'X-Tenant-Id: acme' \
  -H 'Content-Type: application/json' -d '{"title":"Acme plan","content":"Acme only"}'
curl -s -X POST $base/api/notes -H 'X-Tenant-Id: acme' \
  -H 'Content-Type: application/json' -d '{"title":"Acme second note","content":"Still Acme only"}'
curl -s -X POST $base/api/notes -H 'X-Tenant-Id: globex' \
  -H 'Content-Type: application/json' -d '{"title":"Globex plan","content":"Globex only"}'

curl -s $base/api/notes -H 'X-Tenant-Id: acme'
curl -s $base/api/notes -H 'X-Tenant-Id: globex'

# Another tenant cannot read this note: 404
curl -si $base/api/notes/2 -H 'X-Tenant-Id: globex'

curl -s -X PUT $base/api/notes/1 -H 'X-Tenant-Id: globex' \
  -H 'Content-Type: application/json' -d '{"title":"Globex updated","content":"Changed"}'
curl -si -X DELETE $base/api/notes/1 -H 'X-Tenant-Id: globex'

# Missing or unknown tenant: 400
curl -si $base/api/notes
curl -si $base/api/notes -H 'X-Tenant-Id: unknown'
```

## How to test
```bash
dotnet test
```

The tests start the real HTTP server on a random local port.
