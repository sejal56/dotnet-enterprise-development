# CQRS Mediator API with Pipeline Behaviors (.NET)

## Purpose
A small product and inventory REST API that keeps write operations and read operations in separate handlers. CQRS (Command Query Responsibility Segregation) and the mediator pattern are common in enterprise .NET code and interviews.

## Concept
- **Commands** (`CreateProduct`, `AdjustStock`) change data; **queries** (`GetProduct`, `ListProducts`) only read it.
- HTTP endpoints send requests to a small hand-written **mediator**, which finds the single handler for each request. No external mediator library is used.
- **Pipeline behaviors** wrap every handler: an audit behavior counts requests, then a validation behavior rejects invalid commands before they reach the handler.
- Handlers return a **Result** for expected failures instead of throwing exceptions. The API maps failures to HTTP 400, 404 or 409 problem details.
- Stock updates are synchronized, so concurrent decreases cannot make stock negative.

Stack: C# / .NET 10, ASP.NET Core minimal APIs, xUnit. Data is stored in memory and resets when the app stops. Commands and queries share the same in-memory store for simplicity; a larger system could use separate read and write databases.

## How to run
Requires the .NET 10 SDK.

```bash
dotnet run --project src/CqrsMediatorApi --urls http://localhost:5081
```

In another terminal:

```bash
# Create a product (201 Created)
curl -i -X POST http://localhost:5081/api/products \
  -H 'Content-Type: application/json' \
  -d '{"name":"Keyboard","price":49.50,"stock":5}'

curl http://localhost:5081/api/products

# Replace PRODUCT_ID with the id returned above
curl -X PATCH http://localhost:5081/api/products/PRODUCT_ID/stock \
  -H 'Content-Type: application/json' -d '{"change":-2}'

# Invalid command: 400 Bad Request
curl -i -X POST http://localhost:5081/api/products \
  -H 'Content-Type: application/json' \
  -d '{"name":"","price":0,"stock":0}'

curl http://localhost:5081/api/audit
```

## How to test
```bash
dotnet test
```

The tests start the real HTTP server on a random local port and also check pipeline ordering directly.
