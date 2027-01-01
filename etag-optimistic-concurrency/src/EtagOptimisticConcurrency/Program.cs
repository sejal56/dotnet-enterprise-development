using EtagOptimisticConcurrency;

var app = Api.Build(args);
app.Run();

namespace EtagOptimisticConcurrency
{
    public static class Api
    {
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<DocumentStore>();
            var app = builder.Build();
            var group = app.MapGroup("/api/documents");

            group.MapPost("/", (DocumentInput input, DocumentStore store, HttpContext http) =>
            {
                if (Validate(input) is { } invalid)
                    return invalid;
                var document = store.Create(input.Title!.Trim(), input.Content!);
                return Respond(http, new StoreResult(Outcome.Ok, document), write =>
                    write.Document is { } d ? Results.Created($"/api/documents/{d.Id}", d) : Results.Empty);
            });

            group.MapGet("/{id}", (string id, DocumentStore store, HttpContext http) =>
                Respond(http, store.Get(id, Header(http, "If-None-Match"))));

            group.MapPut("/{id}", (string id, DocumentInput input, DocumentStore store, HttpContext http) =>
                Validate(input) ?? Respond(http,
                    store.Update(id, Header(http, "If-Match"), input.Title!.Trim(), input.Content!)));

            group.MapDelete("/{id}", (string id, DocumentStore store, HttpContext http) =>
                Respond(http, store.Delete(id, Header(http, "If-Match")), _ => Results.NoContent(), deleted: true));

            return app;
        }

        private static string? Header(HttpContext http, string name) =>
            http.Request.Headers.TryGetValue(name, out var values) ? string.Join(", ", values.ToArray()) : null;

        private static IResult? Validate(DocumentInput input)
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 200)
                errors["title"] = ["Title is required and must be at most 200 characters."];
            if (input.Content is null || input.Content.Length > 10_000)
                errors["content"] = ["Content is required and must be at most 10,000 characters."];
            return errors.Count == 0 ? null : Results.ValidationProblem(errors);
        }

        private static IResult Respond(
            HttpContext http,
            StoreResult result,
            Func<StoreResult, IResult>? onSuccess = null,
            bool deleted = false)
        {
            http.Response.Headers.CacheControl = "no-cache";
            switch (result.Outcome)
            {
                case Outcome.Ok:
                    if (!deleted)
                        http.Response.Headers.ETag = result.Document!.ETag;
                    return onSuccess is null ? Results.Ok(result.Document) : onSuccess(result);
                case Outcome.NotModified:
                    http.Response.Headers.ETag = result.Document!.ETag;
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                case Outcome.NotFound:
                    return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Document not found");
                case Outcome.PreconditionFailed:
                    return Results.Problem(statusCode: StatusCodes.Status412PreconditionFailed,
                        title: "Precondition failed",
                        detail: "Read the document again and retry with its current ETag.");
                case Outcome.PreconditionRequired:
                    return Results.Problem(statusCode: StatusCodes.Status428PreconditionRequired,
                        title: "If-Match required");
                case Outcome.InvalidHeader:
                    return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                        title: "Invalid conditional request header");
                default:
                    throw new InvalidOperationException("Unknown outcome");
            }
        }
    }
}
