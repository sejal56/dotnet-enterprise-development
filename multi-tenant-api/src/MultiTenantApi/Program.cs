using MultiTenantApi;

var app = Api.Build(args);
app.Run();

namespace MultiTenantApi
{
    public static class Api
    {
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.Host.UseDefaultServiceProvider(options =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            });
            builder.Services.AddSingleton<TenantCatalog>();
            builder.Services.AddSingleton<NoteDatabase>();
            builder.Services.AddScoped<TenantContext>();
            builder.Services.AddScoped<NoteRepository>();

            var app = builder.Build();
            app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

            var group = app.MapGroup("/api/notes").AddEndpointFilter<TenantEndpointFilter>();

            group.MapGet("/", (NoteRepository notes) => Results.Ok(notes.List()));

            group.MapGet("/{id:int}", (int id, NoteRepository notes) =>
                notes.Get(id) is { } note ? Results.Ok(note) : NotFound());

            group.MapPost("/", (NoteInput input, NoteRepository notes) =>
            {
                if (Validate(input) is { } invalid)
                    return invalid;
                var note = notes.Create(input.Title!.Trim(), input.Content!);
                return Results.Created($"/api/notes/{note.Id}", note);
            });

            group.MapPut("/{id:int}", (int id, NoteInput input, NoteRepository notes) =>
            {
                if (Validate(input) is { } invalid)
                    return invalid;
                return notes.Update(id, input.Title!.Trim(), input.Content!) is { } note
                    ? Results.Ok(note) : NotFound();
            });

            group.MapDelete("/{id:int}", (int id, NoteRepository notes) =>
                notes.Delete(id) ? Results.NoContent() : NotFound());

            return app;
        }

        private static IResult NotFound() =>
            Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Note not found");

        private static IResult? Validate(NoteInput input)
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 200)
                errors["title"] = ["Title is required and must be at most 200 characters."];
            if (input.Content is null || input.Content.Length > 10_000)
                errors["content"] = ["Content is required and must be at most 10,000 characters."];
            if (errors.Count == 0)
                return null;
            return Results.ValidationProblem(errors);
        }
    }
}
