using System.Text;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Runtime;

namespace ForgeMission.Core.Adapters;

public class HttpExpertRunner(HttpClient? httpClient = null) : IExpertRunner
{
    private static readonly HttpClient DefaultClient = new();
    private readonly HttpClient _http = httpClient ?? DefaultClient;

    public async Task<StepEnvelope> RunAsync(
        ExpertDefinition expert,
        Dictionary<string, object> context,
        CancellationToken ct = default)
    {
        using var content = new StringContent(ExpertFields.WriteInputs(expert, context), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(expert.Endpoint, content, ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(ct);
        return expert.IsJudge ? JudgeVerdict.Parse(body) : new StepEnvelope(body);
    }
}
