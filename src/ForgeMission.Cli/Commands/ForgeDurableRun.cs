using ForgeMission.Application;
using ForgeMission.Conversations.Contracts;
using ForgeMission.Core.Resolution;
using ForgeMission.Cli.Services;

namespace ForgeMission.Cli.Commands;

// forge run: a mission run kept as a cloud conversation in the project. The
// Conversation Host owns the history; this surface prepares the package and prints. Starting the
// new conversation (with Hands attached), the one turn and its follow are forge-client's shared
// path.
internal static class ForgeDurableRun
{
    internal static async Task<int> RunAsync(IHttpClientFactory clients, string projectPath, string selector,
        string prompt, IReadOnlyList<string> inputs, string ociBase, bool verbose, CancellationToken ct)
    {
        if (PlatformLogin.SignedInPlatform() is not { } platform) return 1;

        try
        {
            return await RunTurnAsync(clients, Path.GetFullPath(projectPath), selector, prompt, inputs, ociBase, verbose, ct);
        }
        // The caller's own cancellation propagates; every other failure is one error line.
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            Console.Error.WriteLine($"run failed: {failure.Message}");
            return 1;
        }
    }

    private static async Task<int> RunTurnAsync(IHttpClientFactory clients, string projectFile, string selector,
        string prompt, IReadOnlyList<string> inputValues, string ociBase, bool verbose, CancellationToken ct)
    {
        var reviewer = new HostedHandsReviewer();
        await using var app = ApplicationComposition.CreateWithHandsReview(clients, ct, reviewer.ReviewAsync);
        var inputs = RunInputs.Parse(inputValues, Directory.GetCurrentDirectory());
        var package = await app.MissionConversations.PrepareSelectedPackageAsync(
            selector, Directory.GetCurrentDirectory(), ociBase, ct);
        RunInputs.RequireNotRoot(inputs, package.RootInputName);
        inputs = await RunSkills.BindAsync(package, selector, inputs, ct);
        var report = new ImmediateProgress(message => Console.Error.WriteLine($"error: {message}"));
        var started = await app.MissionConversations.StartAsync(projectFile, package, report, ct);
        await using var conversation = started.Conversation
            ?? throw new InvalidOperationException(started.Error?.Message ?? "The project could not be opened.");
        reviewer.Bind(conversation);

        var commandId = Guid.NewGuid();
        var turn = inputs.Count == 0
            ? await conversation.RunTurnAsync(commandId, prompt, Observer(verbose), ct)
            : await conversation.RunTurnAsync(commandId, await RunInputs.BuildAsync(inputs, package.RootInputName, prompt,
                (name, bytes) => conversation.UploadInputAsync(commandId, name, bytes, "application/octet-stream", ct), ct),
                Observer(verbose), ct);

        Console.Error.WriteLine($"conversation: {conversation.ConversationId}");
        if (turn.FinalAnswer is null) return 1;
        Console.WriteLine(turn.FinalAnswer);
        return 0;
    }

    /// <summary>Verbose renders every event with <see cref="RunTranscript"/>, errors included;
    /// otherwise only errors are printed. Both write to stderr.</summary>
    private static Action<ConversationEvent> Observer(bool verbose)
    {
        if (!verbose)
            return item => { if (item.Kind == ConversationEventKind.Error) Console.Error.WriteLine($"error: {item.Reason ?? item.Text}"); };
        string? lastReply = null;
        return item => lastReply = RunTranscript.Print(item, lastReply, Console.Error);
    }
}
