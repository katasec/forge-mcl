using System.Buffers;
using System.Text;
using System.Text.Json;
using ForgeMission.Application;
using ForgeMission.Cli.Services;
using ForgeMission.Conversations.Contracts;
using ForgeMission.Core.Runtime;

namespace ForgeMission.Cli.Commands;

/// <summary>Runs a tool-free review using the CLI's existing ForgeAPI credentials.</summary>
internal sealed class HostedHandsReviewer(IHttpClientFactory clients)
{
    private const string ExpertResourceName = "ForgeMission.Cli.Resources.ReviewHandsRequest.md";
    private static readonly TimeSpan ReviewDeadline = TimeSpan.FromSeconds(30);

    internal async Task<HandsReviewVerdict> ReviewAsync(string originalPrompt, string toolName, JsonElement arguments, CancellationToken ct)
    {
        using var review = CancellationTokenSource.CreateLinkedTokenSource(ct);
        review.CancelAfter(ReviewDeadline);
        var project = Directory.CreateTempSubdirectory("forge-hands-review-");
        try
        {
            var answer = await RunReviewAsync(project.FullName, BuildInput(originalPrompt, toolName, arguments), review.Token);
            review.Token.ThrowIfCancellationRequested();
            return answer?.Trim() switch
            {
                "relevant" => HandsReviewVerdict.Relevant,
                "irrelevant" => HandsReviewVerdict.Irrelevant,
                _ => HandsReviewVerdict.Uncertain,
            };
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }

    private async Task<string?> RunReviewAsync(string projectDirectory, string input, CancellationToken ct)
    {
        var projectFile = Path.Combine(projectDirectory, HostedMissionCommands.DefaultProjectFile);
        await File.WriteAllTextAsync(projectFile, $$"""{"folders":[],"projectId":"{{Guid.NewGuid():D}}"}""", ct);
        await using var app = ApplicationComposition.Create(clients, ct);
        var started = await app.MissionConversations.StartAsync(projectFile, CreatePackage(), new ImmediateProgress(static _ => { }), ct);
        await using var conversation = started.Conversation
            ?? throw new InvalidOperationException(started.Error?.Message ?? "The Hands review project could not be opened.");
        var turn = await conversation.RunTurnAsync(Guid.NewGuid(), input, static _ => { }, ct);
        return turn.FinalAnswer;
    }

    private static string BuildInput(string originalPrompt, string toolName, JsonElement arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("originalPrompt", originalPrompt);
            writer.WriteString("toolName", toolName);
            writer.WritePropertyName("arguments");
            arguments.WriteTo(writer);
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
        if (!DurableMissionPackageValidator.TryCreate(Mission, [expert], [], out var package, out var reason))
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
