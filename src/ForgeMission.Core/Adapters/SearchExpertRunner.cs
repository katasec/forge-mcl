using ForgeMission.Core.Experts;
using ForgeMission.Core.Runtime;
using ForgeMission.Scout;

namespace ForgeMission.Core.Adapters;

/// <summary>
/// The <c>kind: search</c> expert — a native primitive that performs live-internet retrieval via Scout's
/// <see cref="IWebSearch"/>. Reads the query from context (<c>query</c>, set by a <c>(query: …)</c> step
/// binding, falling back to <c>output</c>), calls the configured backend, and returns declared results
/// for <c>search_results</c> (the retrieved text) and
/// <c>search_sources</c> (newline-joined source URLs) — so a downstream <c>llm</c> expert can template
/// <c>{{search_results}}</c> / <c>{{search_sources}}</c>.
/// <para>Depends only on the <see cref="IWebSearch"/> abstraction — the backend (currently Grok) is
/// chosen where the <see cref="PipelineRunner"/> is built, keeping this AOT-clean and
/// provider-agnostic.</para>
/// </summary>
public sealed class SearchExpertRunner(IWebSearch search) : IExpertRunner
{
    public async Task<StepEnvelope> RunAsync(
        ExpertDefinition expert,
        Dictionary<string, object> context,
        CancellationToken ct = default)
    {
        var query = Resolve(context, "query") ?? Resolve(context, ContextKeys.Output);
        if (string.IsNullOrWhiteSpace(query))
            throw new InvalidOperationException(
                $"kind: search ({expert.Name}) has no query — set a 'query' binding or upstream 'output'.");

        var result = await search.SearchAsync(new WebSearchRequest(query), ct);

        var answer = result.Answer ?? string.Empty;
        var values = (expert.OutputKeys ?? []).ToDictionary(field => field.Key, field => field.Key switch
        {
            "search_results" => answer,
            "search_sources" => string.Join('\n', result.Sources.Select(source => source.Url)),
            _ => context[field.Key],
        }, StringComparer.Ordinal);
        return new StepEnvelope(answer) { StructuredValues = values };
    }

    private static string? Resolve(Dictionary<string, object> context, string key) =>
        context.TryGetValue(key, out var v) ? v?.ToString() : null;
}
