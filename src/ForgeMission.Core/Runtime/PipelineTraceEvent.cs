using System.Text.Json;

namespace ForgeMission.Core.Runtime;

/// <summary>
/// Awaited, structured pipeline lifecycle facts. Execution facts only — Core
/// neither persists nor references Conversation contracts, Orleans, Azure, Service Bus, HTTP,
/// Client Runtime, or Presentation. <see cref="MissionPath"/> is a fresh array created by the
/// runner, root mission first, ending with <see cref="MissionName"/> — it is how a nested
/// sub-mission (e.g. <c>[Janus, Negotiate]</c>) is distinguished from its parent in the trace.
/// <see cref="ExpertName"/> is the MCL expert name; Core does not depend on
/// <c>ConversationParticipant</c>.
/// </summary>
public abstract record PipelineTraceEvent(
    string MissionName,
    IReadOnlyList<string> MissionPath,
    string ExpertName,
    string ExpertKind,
    int Attempt)
{
    public string StepKey { get; init; } = "";
}

/// <summary>A step is about to invoke its expert. <see cref="PipelineTraceEvent.Attempt"/> is the
/// enclosing mission's current loop attempt.</summary>
public sealed record PipelineStepStarted(
    string MissionName,
    IReadOnlyList<string> MissionPath,
    string ExpertName,
    string ExpertKind,
    int Attempt)
    : PipelineTraceEvent(MissionName, MissionPath, ExpertName, ExpertKind, Attempt);

/// <summary>Rendered text copied from one model input message.</summary>
public sealed record ClientMessage(string Role, string Text);

/// <summary>Recorded before the model call. The sink must acknowledge it before execution.</summary>
public sealed record PipelineModelRequested : PipelineTraceEvent
{
    public PipelineModelRequested(PipelineStepStarted step, IReadOnlyList<ClientMessage> messages)
        : base(step) => Messages = messages;

    public IReadOnlyList<ClientMessage> Messages { get; }
}

/// <summary>The raw reply, before any judge or output field validation.</summary>
public sealed record PipelineModelSucceeded : PipelineTraceEvent
{
    public PipelineModelSucceeded(PipelineStepStarted step, string text) : base(step) => Text = text;
    public string Text { get; }
}

public sealed record PipelineModelFailed : PipelineTraceEvent
{
    public PipelineModelFailed(PipelineStepStarted step, string reason) : base(step) => Reason = reason;
    public string Reason { get; }
}

/// <summary>A model adapter failure whose message is safe to report in the run history.</summary>
public sealed class ModelInvocationException(string message) : Exception(message)
{
    internal const string NoReply = "Client inference did not return a successful, nonblank reply.";
    internal const string ProviderFailed = "The model provider returned a failed response.";
}

/// <summary>A non-empty raw streaming chunk from a streamed step, in write order: the writer-driven
/// path, or a tool-free, non-judge llm step under <see cref="PipelineRunOptions.StreamLlmDeltas"/>.
/// Transient: not resumable and never stored; the step's <see cref="PipelineStepCompleted"/> fact
/// stays the durable record.</summary>
public sealed record PipelineStepDelta(
    string MissionName,
    IReadOnlyList<string> MissionPath,
    string ExpertName,
    string ExpertKind,
    int Attempt,
    string Text)
    : PipelineTraceEvent(MissionName, MissionPath, ExpertName, ExpertKind, Attempt);

/// <summary>A step finished — pass or fail. Emitted after the output/history context update and
/// before the runner decides whether the envelope fails the mission.</summary>
public sealed record PipelineStepCompleted(
    string MissionName,
    IReadOnlyList<string> MissionPath,
    string ExpertName,
    string ExpertKind,
    int Attempt,
    StepEnvelope Envelope)
    : PipelineTraceEvent(MissionName, MissionPath, ExpertName, ExpertKind, Attempt);

/// <summary>Core checkpoint provenance for a root-scoped pause. The opaque payload and any durable
/// correlation remain outside the trace; this fact identifies only the paused declared call.</summary>
public sealed record PipelineRootToolCheckpointed(
    string MissionName,
    IReadOnlyList<string> MissionPath,
    string ExpertName,
    string ExpertKind,
    int Attempt,
    PipelineToolCall Call)
    : PipelineTraceEvent(MissionName, MissionPath, ExpertName, ExpertKind, Attempt);

/// <summary>Closed tool-call shape — carries no provider SDK object.</summary>
public sealed record PipelineToolCall(string CallId, string Name, JsonElement Arguments)
{
    /// <summary>Reserved name of the retired inference pause. Generic tools and continuations reject it.</summary>
    public const string ClientInference = "ClientInference";
}
