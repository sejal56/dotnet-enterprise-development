# ETag Optimistic Concurrency (ASP.NET Core Minimal API)

## Purpose
Two people edit the same document. Without coordination, the second save silently overwrites the first. This API uses HTTP ETags so that a client can only update or delete the version it last read.

## Concept
- Every document write creates a new version. The response includes a strong **ETag** header.
- **GET** with `If-None-Match` returns `304 Not Modified` and no body when the client already has the current version.
- **PUT** and **DELETE** require `If-Match`:
  - Missing header: `428 Precondition Required`.
  - Stale version: `412 Precondition Failed`. The client reads again, merges, and retries.
  - Malformed header: `400 Bad Request`.
- The version check and the write happen under one lock, so concurrent writes from the same version have only one winner.
- Writes use strong ETag comparison; conditional reads also accept weak ETags. Header lists and the `*` wildcard are supported.

Stack: C# / .NET 10, ASP.NET Core minimal APIs, xUnit. Documents are stored in memory and reset when the app stops. A database implementation would perform the same check with a conditional update on a version column.

## How to run
Requires the .NET 10 SDK.

```bash
dotnet run --project src/EtagOptimisticConcurrency --urls http://localhost:5082
```

In another terminal, run this session:

~~~bash
base=http://localhost:5082
created=$(curl -s -X POST $base/api/documents \
  -H 'Content-Type: application/json' \
  -d '{"title":"Team plan","content":"First draft"}')
id=$(echo "$created" | sed -E 's/.*"id":"([^"]+)".*/\1/')
echo "Created document $id"

curl -si $base/api/documents/$id

# Current ETag: 304 Not Modified
curl -si $base/api/documents/$id -H "If-None-Match: \"$id-1\""

curl -si -X PUT $base/api/documents/$id \
  -H 'Content-Type: application/json' -H "If-Match: \"$id-1\"" \
  -d '{"title":"Team plan","content":"Second draft"}'

# Stale ETag: 412
curl -si -X PUT $base/api/documents/$id \
  -H 'Content-Type: application/json' -H "If-Match: \"$id-1\"" \
  -d '{"title":"Team plan","content":"Conflicting draft"}'

# Missing If-Match: 428
curl -si -X DELETE $base/api/documents/$id

# Current ETag: 204
curl -si -X DELETE $base/api/documents/$id -H "If-Match: \"$id-2\""
~~~

## How to test
```bash
dotnet test
```

The tests start the real HTTP server on a random local port.
