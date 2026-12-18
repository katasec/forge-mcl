namespace ForgeMission.Core.Experts;

public record ExpertDefinition(
    string Name,
    string Input,
    string Output,
    string SystemPrompt,
    string Role                        = "",
    string Kind                        = ExpertKinds.Llm,
    string Endpoint                    = "",
    string Check                       = "",
    string OnFail                      = "",
    string Model                       = "",
    string Threshold                   = "",
    string Command                     = "",
    IReadOnlyList<string>? Args        = null,
    string Timeout                     = "",
    string ExpertDirectory             = "",
    IReadOnlyList<KeyValuePair<string, string>>? OutputKeys = null,
    IReadOnlyList<KeyValuePair<string, string>>? InputKeys  = null)
{
    public bool IsJudge       => Role.Equals("judge",       StringComparison.OrdinalIgnoreCase);
    // The tool-capable terminal expert: client tools attach to THIS expert's
    // provider call only; a tool call from it returns to the client (the agent segment).
    public bool IsAgent       => Role.Equals("agent",       StringComparison.OrdinalIgnoreCase);
}
