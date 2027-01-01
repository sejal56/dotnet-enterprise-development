using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Net.Http.Headers;

namespace EtagOptimisticConcurrency;

public sealed record DocumentInput(string? Title, string? Content);
public sealed record Document(string Id, string Title, string Content, int Version)
{
    // Strong ETag: changes whenever the document changes.
    [JsonIgnore]
    public string ETag => "\"" + Id + "-" + Version.ToString(CultureInfo.InvariantCulture) + "\"";
}

public enum Outcome { Ok, NotModified, NotFound, PreconditionFailed, PreconditionRequired, InvalidHeader }

public sealed record StoreResult(Outcome Outcome, Document? Document = null);

public sealed class DocumentStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Document> _documents = new();
    private long _nextId;

    public Document Create(string title, string content)
    {
        lock (_gate)
        {
            var id = (++_nextId).ToString(CultureInfo.InvariantCulture);
            var document = new Document(id, title, content, 1);
            _documents.Add(id, document);
            return document;
        }
    }

    public StoreResult Get(string id, string? ifNoneMatch)
    {
        lock (_gate)
        {
            if (!_documents.TryGetValue(id, out var document))
                return new(Outcome.NotFound);
            if (ifNoneMatch is null)
                return new(Outcome.Ok, document);
            if (!TryParse(ifNoneMatch, out var star, out var tags))
                return new(Outcome.InvalidHeader);
            // Reads use weak comparison, as allowed by RFC 9110 for If-None-Match.
            bool matches = star || tags.Any(tag => tag.Tag == document.ETag);
            return new(matches ? Outcome.NotModified : Outcome.Ok, document);
        }
    }

    public StoreResult Update(string id, string? ifMatch, string title, string content)
    {
        lock (_gate)
        {
            var check = CheckWrite(id, ifMatch);
            if (check.Outcome != Outcome.Ok)
                return check;
            var updated = check.Document! with
            {
                Title = title,
                Content = content,
                Version = check.Document!.Version + 1
            };
            _documents[id] = updated;
            return new(Outcome.Ok, updated);
        }
    }

    public StoreResult Delete(string id, string? ifMatch)
    {
        lock (_gate)
        {
            var check = CheckWrite(id, ifMatch);
            if (check.Outcome == Outcome.Ok)
                _documents.Remove(id);
            return check;
        }
    }

    // Caller holds _gate, so checking the version and changing the document are atomic.
    private StoreResult CheckWrite(string id, string? ifMatch)
    {
        if (ifMatch is null)
            return new(Outcome.PreconditionRequired);
        if (!TryParse(ifMatch, out var star, out var tags))
            return new(Outcome.InvalidHeader);
        bool exists = _documents.TryGetValue(id, out var document);
        if (!exists)
            return new(star ? Outcome.NotFound : Outcome.PreconditionFailed);
        // Writes require strong comparison: weak ETags never match If-Match.
        bool matches = star || tags.Any(tag => !tag.IsWeak && tag.Tag == document!.ETag);
        return matches ? new(Outcome.Ok, document) : new(Outcome.PreconditionFailed);
    }

    private static bool TryParse(string header, out bool star, out IList<EntityTagHeaderValue> tags)
    {
        star = header.Trim() == "*";
        tags = new List<EntityTagHeaderValue>();
        if (star)
            return true;
        return !string.IsNullOrWhiteSpace(header)
            && EntityTagHeaderValue.TryParseList(new[] { header }, out var parsed)
            && (tags = parsed!).Count > 0;
    }
}
