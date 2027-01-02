namespace MultiTenantApi;

public sealed class TenantCatalog
{
    private readonly Dictionary<string, string> _tenants = new(StringComparer.Ordinal)
    {
        ["acme"] = "Acme",
        ["globex"] = "Globex"
    };

    public string? Resolve(string id) => _tenants.Keys.FirstOrDefault(k => k == id);
}

/// <summary>The tenant selected for one request (DI scope).</summary>
public sealed class TenantContext
{
    private string? _tenantId;

    public string TenantId => _tenantId
        ?? throw new InvalidOperationException("No tenant has been resolved for this scope.");

    public void Set(string tenantId)
    {
        if (_tenantId is not null && _tenantId != tenantId)
            throw new InvalidOperationException("The tenant cannot change within a scope.");
        _tenantId = tenantId;
    }
}

public sealed class TenantEndpointFilter(TenantContext context, TenantCatalog catalog) : IEndpointFilter
{
    public const string HeaderName = "X-Tenant-Id";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var values = http.Request.Headers[HeaderName];
        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Tenant header required", detail: $"Send exactly one {HeaderName} header.");

        var tenant = catalog.Resolve(values[0]!.Trim().ToLowerInvariant());
        if (tenant is null)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Unknown tenant", detail: "The requested tenant is not configured.");

        context.Set(tenant);
        http.Response.Headers[HeaderName] = tenant;
        http.Response.Headers.Vary = HeaderName;
        http.Response.Headers.CacheControl = "no-store";
        return await next(invocation);
    }
}

public sealed record Note(int Id, string Title, string Content);
public sealed record NoteInput(string? Title, string? Content);

/// <summary>Shared storage. Each row carries the tenant that owns it.</summary>
public sealed class NoteDatabase
{
    internal sealed record Row(string TenantId, Note Note);

    internal object Gate { get; } = new();
    internal Dictionary<(string TenantId, int Id), Row> Rows { get; } = new();
    internal Dictionary<string, int> Sequences { get; } = new();

    // Deliberately not exposed to endpoints: they must use the scoped repository.
}

/// <summary>Scoped repository that always applies the current tenant filter.</summary>
public sealed class NoteRepository(NoteDatabase database, TenantContext context)
{
    private IEnumerable<NoteDatabase.Row> CurrentRows()
    {
        var tenant = context.TenantId;
        return database.Rows.Values.Where(row => row.TenantId == tenant);
    }

    public IReadOnlyList<Note> List()
    {
        lock (database.Gate)
            return CurrentRows().Select(row => row.Note).OrderBy(n => n.Id).ToList();
    }

    public Note? Get(int id)
    {
        lock (database.Gate)
            return database.Rows.TryGetValue((context.TenantId, id), out var row) ? row.Note : null;
    }

    public Note Create(string title, string content)
    {
        lock (database.Gate)
        {
            var tenant = context.TenantId;
            var id = database.Sequences.GetValueOrDefault(tenant) + 1;
            database.Sequences[tenant] = id;
            var note = new Note(id, title, content);
            database.Rows[(tenant, id)] = new NoteDatabase.Row(tenant, note);
            return note;
        }
    }

    public Note? Update(int id, string title, string content)
    {
        lock (database.Gate)
        {
            var key = (context.TenantId, id);
            if (!database.Rows.ContainsKey(key))
                return null;
            var note = new Note(id, title, content);
            database.Rows[key] = new NoteDatabase.Row(key.TenantId, note);
            return note;
        }
    }

    public bool Delete(int id)
    {
        lock (database.Gate)
            return database.Rows.Remove((context.TenantId, id));
    }
}
