using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AIHub.Services.LiteraryImport;

namespace AIHub.Services;

/// <summary>Read-only project capability. Model arguments never become filesystem paths.</summary>
public sealed class LiteraryRagReader(LiteraryEditorSnapshot snapshot)
{
    private readonly LiteraryProjectLayout _layout = new(snapshot.Directory);
    private sealed record Section(string Source, string Name, string Text);
    public sealed record ReferenceScope(string Number, string Source, string Section);
    public IReadOnlyList<ReferenceScope> ReferenceScopes() => References().Select((s,i)=>new ReferenceScope("ref:"+i,s.Source,s.Name)).ToArray();
    public async Task<string> SearchScopedAsync(string query, bool reference, string scope, bool section, CancellationToken ct)
        => ParagraphJson.Encode(await SearchAsync(query, reference, ct, scope, section, 6000));
    private List<Section> References()
    {
        _layout.EnsurePresent();
        if (File.Exists(Path.Combine(_layout.Rag,"Source","editing.json")))
            throw new IOException("Interrupted reference edit; open the RAG editor to recover it.");
        var file = Path.Combine(_layout.Rag, "Source", "text.json");
        if (!File.Exists(file)) return [];
        var hashesPath = Path.Combine(_layout.Rag, "Source", "sources.json");
        using (var hashes = JsonDocument.Parse(LiteraryChapterFiles.Read(hashesPath)))
        {
            var i = 0;
            foreach (var source in hashes.RootElement.EnumerateArray())
            {
                var name = source.GetProperty("file").GetString()!;
                if (Path.GetFileName(name) != name) throw new InvalidDataException("Unsafe source name.");
                using var original = File.OpenRead(Path.Combine(_layout.Root, "Materials", $"{++i:D4}_" + name));
                if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)) != source.GetProperty("sha256").GetString())
                    throw new InvalidDataException("Reference file changed; rebuild its index before reading.");
            }
        }
        using var data = JsonDocument.Parse(LiteraryChapterFiles.Read(file));
        return data.RootElement.EnumerateArray().Select(s => new Section(s.GetProperty("source").GetString()!,
            s.GetProperty("section").GetString()!, s.GetProperty("text").GetString()!)).ToList();
    }
    public object Catalog()
    {
        var sections = References();
        return new { kind = "reference_catalog", totalSections = sections.Count,
            sections = sections.Take(12).Select((s, i) => new { number = "ref:" + i, source = s.Source, section = s.Name }),
            nextOffset = sections.Count > 12 ? (int?)12 : null };
    }
    public async Task<LiteraryReadResult> ExecuteAsync(LiteraryReadAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); _layout.EnsurePresent();
        object data;
        try
        {
            data = action.Action switch
            {
                "list_reference" => List(action.Offset),
                "read_reference" => Read(action.Number, action.Offset),
                "search_reference" => await SearchReferenceAsync(action.Query, action.Offset, ct),
                "semantic_reference" or "semantic_project" => await SearchAsync(action.Query, action.Action == "semantic_reference", ct),
                _ => new { error = "Unknown RAG operation." }
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException or HttpRequestException or LiteraryEmbeddingException)
        { data = new { error = "RAG unavailable: " + ex.Message, action.Action }; }
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(data))!.AsObject();
        json["projectId"] = snapshot.ProjectId;
        var envelope = json.ToJsonString();
        return new(JsonSerializer.Serialize(action), envelope);
    }
    private object List(int offset)
    {
        var sections = References();
        return new { kind = "reference_catalog", total = sections.Count, offset,
            sections = sections.Skip(offset).Take(12).Select((s, i) => new { number = "ref:" + (offset + i), source = s.Source, section = s.Name }),
            nextOffset = offset + 12 < sections.Count ? (int?)(offset + 12) : null };
    }
    private object Read(string number, int offset)
    {
        var sections = References();
        if (!number.StartsWith("ref:") || !int.TryParse(number[4..], out var i) || i < 0 || i >= sections.Count)
            throw new InvalidDataException("Unknown reference section.");
        var section = sections[i];
        if (offset < 0 || offset > section.Text.Length) throw new InvalidDataException("Reference offset is outside its text.");
        if (offset > 0 && offset < section.Text.Length && char.IsLowSurrogate(section.Text[offset])) offset--;
        var end = Math.Min(section.Text.Length, offset + LiteraryProjectReader.FragmentCharacters);
        if (end > offset && char.IsHighSurrogate(section.Text[end - 1])) end--;
        return new { kind = "reference", number, source = section.Source, section = section.Name,
            revision = LiteraryWorkIndex.Revision(section.Text), offset, totalCharacters = section.Text.Length,
            nextOffset = end < section.Text.Length ? (int?)end : null, text = section.Text[offset..end] };
    }
    private object SearchWords(string query, int offset)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new InvalidDataException("Empty query.");
        var sections = References(); var hits = new List<object>();
        var i = offset;
        for (; i < sections.Count && i - offset < 32 && hits.Count < 5; i++)
        {
            var at = sections[i].Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (at >= 0) hits.Add(Read("ref:" + i, Math.Max(0, at - 180)));
        }
        return new { kind = "reference_search", query, hits, nextOffset = i < sections.Count ? (int?)i : null };
    }
    private async Task<object> SearchReferenceAsync(string query, int offset, CancellationToken ct)
    {
        var exact = SearchWords(query, offset);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(exact));
        var count = json.RootElement.GetProperty("hits").GetArrayLength();
        if (count > 0 && !query.Any(char.IsWhiteSpace)) return exact;
        // A small model often puts a question, not a literal quotation, in a lexical search.
        // Empty lexical matches are not evidence of absence; resolve the same request semantically.
        return new { kind = "reference_hybrid_search", query, exactMatches = count,
            note = "A multiword query is also resolved semantically. Matching phrases alone do not identify all events or prove absence of a fact.",
            semantic = await SearchAsync(query, true, ct) };
    }
    private async Task<object> SearchAsync(string query, bool reference, CancellationToken ct, string scope = "", bool section = false, int queryLimit = 120)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > queryLimit) throw new InvalidDataException("Search query is empty or exceeds its input budget.");
        var collections = new List<(string Id, LiterarySource? Source, int Points, string VectorsPath)>();
        var excluded = new List<string>();
        var sections = reference ? References() : [];
        object? filter = null;
        if (reference && scope.Length > 0)
        {
            var selected = sections.Select((s,i)=>(s,i)).Where(x=>section ? "ref:"+x.i==scope : x.s.Source==scope).ToArray();
            if (selected.Length==0) throw new InvalidDataException("Reference scope disappeared.");
            var conditions = new List<object> { new { key="source", match=new { value=selected[0].s.Source } } };
            if(section) conditions.Add(new { key="section", match=new { value=selected[0].s.Name } });
            filter = new { must=conditions };
        }
        if (reference && sections.Count == 0 && scope.Length == 0
            && !File.Exists(Path.Combine(_layout.Rag, "Source", "manifest.json"))
            && !File.Exists(Path.Combine(_layout.Rag, "Source", "sources.json")))
            return new { kind = "reference_search", query, matches = Array.Empty<object>(), excluded, note = "No reference source is attached." };
        if (reference)
        {
            var path = Path.Combine(_layout.Rag, "Source", "manifest.json");
            if (!File.Exists(path)) return new { error = "Reference index is not ready; use direct reading." };
            var manifest = JsonSerializer.Deserialize<LiterarySourceIndex.Manifest>(LiteraryChapterFiles.Read(path))!;
            if (manifest.ModelRevision != GigaEmbeddingInstallation.Revision || manifest.Kind != "reference") throw new InvalidDataException("Reference index is incompatible.");
            collections.Add((manifest.Id, null, manifest.Points, Path.Combine(_layout.Rag, "Source", "vectors.jsonl")));
        }
        else foreach (var source in snapshot.Sources.Where(s => s.Id != snapshot.ActiveId && (scope.Length==0 || s.Id==scope)))
        {
            var text = LiteraryChapterFiles.Read(Path.Combine(_layout.Root, "chapters", source.FileName));
            if (string.IsNullOrWhiteSpace(text)) continue;
            var allowed = ImportEligibility.AllowedSpans(_layout.Root, source.Id, text);
            if (ImportEligibility.Review(_layout.Root, source.Id)?.Doubts.Length > 0) excluded.Add(source.Number);
            if (allowed.Count == 0) continue;
            if (LiteraryWorkIndex.Current(_layout, source, text) is { } manifest)
            {
                var artifact = LiteraryWorkIndex.ArtifactFolder(_layout, source.Id, manifest.Revision,
                    ImportEligibility.Fingerprint(_layout.Root, source.Id));
                collections.Add((manifest.Collection, source, manifest.Points, Path.Combine(artifact, "vectors.jsonl")));
            }
            else if(queryLimit!=120) throw new InvalidDataException("A selected project part has no current index: "+source.Number);
        }
        if (collections.Count == 0)
            return new { kind = reference ? "reference_search" : "project_search", query, matches = Array.Empty<object>(), excluded };
        var cache = _layout.EnsureFolder(Path.Combine("Rag", "Queries", LiteraryWorkIndex.Revision(GigaEmbeddingInstallation.Revision + query)));
        var input = Path.Combine(cache, "query.json"); var output = Path.Combine(cache, "vector.jsonl");
        if (!File.Exists(output + ".ready"))
        {
            LiteraryChapterFiles.Write(input, JsonSerializer.Serialize(new[] { new { text = query } }));
            await new GigaSourceEmbedding("cpu", query: true, projectRoot: _layout.Root)
                .EmbedAsync(input, output, new InlineProgress<LiteraryPreparationProgress>(_ => { }), ct);
            LiteraryModelHistory.Record(_layout.Root, LiteraryModelHistory.Embeddings);
            File.WriteAllText(output + ".ready", GigaEmbeddingInstallation.Revision);
        }
        using var vectorFile = JsonDocument.Parse(File.ReadLines(output).First());
        LiterarySourceIndex.ValidatePoint(vectorFile.RootElement);
        var vector = vectorFile.RootElement.GetProperty("vector").EnumerateArray().Select(v => v.GetSingle()).ToArray();
        var matches = new List<(double Score, string Number, object Data)>();
        var runtime = _layout.CreateRuntime();
        try
        {
            await runtime.StartAsync(ct);
            foreach (var collection in collections)
            {
                _layout.EnsurePresent();
                await LiteraryRagImport.EnsureInSelectedDatabaseAsync(runtime, collection.Id, collection.VectorsPath, collection.Points, ct);
                foreach (var hit in await runtime.SearchLiteraryAsync(collection.Id, vector, ct, filter))
                {
                    var payload = hit.GetProperty("payload"); var text = payload.GetProperty("text").GetString()!;
                    var sourceId = payload.GetProperty("source").GetString(); var sectionId = payload.GetProperty("section").GetString();
                    string whole, number, kind;
                    if (reference)
                    {
                        var i = sections.FindIndex(s => s.Source == sourceId && s.Name == sectionId);
                        if (i < 0 || payload.GetProperty("kind").GetString() != "reference") throw new InvalidDataException("Foreign reference hit.");
                        whole = sections[i].Text; number = "ref:" + i; kind = "reference";
                    }
                    else
                    {
                        var source = collection.Source!;
                        if (sourceId != source.Id || payload.GetProperty("kind").GetString() != "project") throw new InvalidDataException("Foreign project hit.");
                        whole = LiteraryChapterFiles.Read(Path.Combine(_layout.Root, "chapters", source.FileName));
                        if (LiteraryWorkIndex.Current(_layout, source, whole)?.Collection != collection.Id) throw new InvalidDataException("Stale project hit.");
                        number = source.Number; kind = "project_history";
                    }
                    var offset = CodePointOffset(whole, payload.GetProperty("offset").GetInt32());
                    if (offset + text.Length > whole.Length || whole.Substring(offset, text.Length) != text) throw new InvalidDataException("RAG fragment does not match its source.");
                    if (!reference && !ImportEligibility.AllowedSpans(_layout.Root, collection.Source!.Id, whole)
                        .Any(s => offset >= s.Start && (long)offset + text.Length <= (long)s.Start + s.Text.Length))
                        throw new InvalidDataException("An unreviewed import passage cannot be used as a RAG fact.");
                    var excerpt = Compact(text, query);
                    offset += excerpt.Offset; text = excerpt.Text;
                    matches.Add((hit.GetProperty("score").GetDouble(), number, new { kind, number, source = sourceId, section = sectionId,
                        revision = LiteraryWorkIndex.Revision(whole), offset, text, totalCharacters = whole.Length,
                        nextOffset = offset + text.Length < whole.Length ? (int?)(offset + text.Length) : null }));
                }
            }
        }
        finally { await runtime.StopAsync(); }
        var ranked = matches.OrderByDescending(m => m.Score).ToArray();
        // Nearby chunks from one scene must not hide later events in other sections.
        var diverse = ranked.DistinctBy(m => m.Number).Take(6).ToList();
        foreach (var hit in ranked)
            if (diverse.Count < 6 && !diverse.Contains(hit)) diverse.Add(hit);
        return new { kind = reference ? "reference_search" : "project_search", query, excluded,
            matches = diverse.OrderByDescending(m => m.Score).Select(m => new { score = m.Score, fragment = m.Data }) };
    }
    private static (int Offset, string Text) Compact(string text, string query)
    {
        const int limit = 900;
        if (text.Length <= limit) return (0, text);
        var words = System.Text.RegularExpressions.Regex.Matches(query, @"[\p{L}\p{N}]{3,}")
            .Select(m => m.Value[..Math.Min(4, m.Value.Length)]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var best = 0; var bestScore = -1;
        foreach (var word in words)
        {
            for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var start = Math.Clamp(at - 300, 0, text.Length - limit);
                var candidate = text.Substring(start, limit);
                var score = words.Count(w => candidate.Contains(w, StringComparison.OrdinalIgnoreCase));
                if (score > bestScore) { bestScore = score; best = start; }
            }
        }
        if (best > 0 && char.IsLowSurrogate(text[best])) best--;
        var end = Math.Min(text.Length, best + limit);
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return (best, text[best..end]);
    }
    private static int CodePointOffset(string text, int count)
    {
        var offset = 0;
        foreach (var rune in text.EnumerateRunes()) { if (count-- == 0) return offset; offset += rune.Utf16SequenceLength; }
        if (count > 0) throw new InvalidDataException("Invalid source offset.");
        return offset;
    }
}
