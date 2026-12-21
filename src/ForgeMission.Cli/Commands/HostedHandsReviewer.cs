using System.Buffers;
using System.Text;
using System.Text.Json;
using ForgeMission.Application;
using ForgeMission.Cli.Services;
using ForgeMission.Conversations.Contracts;
using ForgeMission.Core.Manifest;
using ForgeMission.Core.Runtime;

namespace ForgeMission.Cli.Commands;

/// <summary>Runs a tool-free review in the Project that originated the Hands request.</summary>
internal sealed class HostedHandsReviewer
{
    private const string ExpertResourceName = "ForgeMission.Cli.Resources.ReviewHandsRequest.md";
    private static readonly TimeSpan ReviewDeadline = TimeSpan.FromSeconds(30);
    private ProjectConversation? _originatingConversation;

    internal void Bind(ProjectConversation conversation) => _originatingConversation = conversation;

    internal async Task<HandsReviewVerdict> ReviewAsync(HandsReviewRequest request, CancellationToken ct)
    {
        if (_originatingConversation is not { } origin) return HandsReviewVerdict.Uncertain;

        using var review = CancellationTokenSource.CreateLinkedTokenSource(ct);
        review.CancelAfter(ReviewDeadline);
        var answer = await RunReviewAsync(origin, BuildInput(request), review.Token);
        review.Token.ThrowIfCancellationRequested();
        return answer?.Trim() switch
        {
            "relevant" => HandsReviewVerdict.Relevant,
            "irrelevant" => HandsReviewVerdict.Irrelevant,
            _ => HandsReviewVerdict.Uncertain,
        };
    }

    private static async Task<string?> RunReviewAsync(ProjectConversation origin, string input, CancellationToken ct)
    {
        var started = await origin.StartToolFreeAsync(CreatePackage(), new ImmediateProgress(static _ => { }), ct);
        await using var conversation = started.Conversation
            ?? throw new InvalidOperationException(started.Error?.Message ?? "The Hands review conversation could not be opened.");
        var turn = await conversation.RunTurnAsync(Guid.NewGuid(), input, static _ => { }, ct);
        return turn.FinalAnswer;
    }

    private static string BuildInput(HandsReviewRequest request)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("originalPrompt", request.OriginalPrompt);
            writer.WriteString("toolName", request.ToolName);
            writer.WritePropertyName("arguments");
            request.Arguments.WriteTo(writer);
            writer.WriteString("expertAssignment", request.ExpertAssignment);
            writer.WriteStartArray("workspaceFolders");
            foreach (var folder in request.WorkspaceFolders)
                writer.WriteStringValue(folder);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static DurableMissionPackageInput CreatePackage()
    {
        using var stream = typeof(HostedHandsReviewer).Assembly.GetManifestResourceStream(ExpertResourceName)
            ?? throw new InvalidOperationException("The embedded Hands review prompt is missing.");
        using var reader = new StreamReader(stream, leaveOpen: true);
        var markdown = reader.ReadToEnd();
        var hash = "sha256:" + ConversationBodies.Sha256Hex(Encoding.UTF8.GetBytes(markdown));
        var expert = new DurableResolvedExpertInput("ReviewHandsRequest", "experts", "experts/ReviewHandsRequest/expert.md", hash, markdown);
        var providers = new Dictionary<string, ProviderProfile>(StringComparer.Ordinal)
        {
            [DurableMissionPackageValidator.DefaultProviderProfile] = new() { Provider = "openai", Model = "gpt-6-luna" },
        };
        if (!DurableMissionPackageValidator.TryCreate(Mission, [expert], [], providers, out var package, out var reason))
            throw new InvalidOperationException(reason ?? "The Hands review package is invalid.");
        return package!;
    }

    private const string Mission = """
        mission ReviewRequest(request) = {
            ReviewHandsRequest
        }

        output(ReviewRequest)
        """;
}
