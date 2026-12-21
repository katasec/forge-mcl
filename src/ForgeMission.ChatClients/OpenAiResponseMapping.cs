using System.Runtime.CompilerServices;
using ForgeMission.Core.Adapters;
using Microsoft.Extensions.AI;
using OpenAI.Responses;

namespace ForgeMission.ChatClients;

// Keep native Responses usage and failure handling at the provider boundary.
#pragma warning disable OPENAI001 // Native Responses inspection at the existing SDK boundary.
internal static class OpenAiResponseMapping
{
    public static async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options, IChatClient inner, CancellationToken ct)
    {
        var response = await inner.GetResponseAsync(messages, options, ct);
        if (response.RawRepresentation is not ResponseResult native) return response;

        SplitInputTokens(response.Usage, native);
        if ((native.Error is not null || native.Status == ResponseStatus.Failed)
            && !response.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().Any())
            response.Messages.Add(new ChatMessage(ChatRole.Assistant, [ProjectError(native)]));
        return response;
    }

    public static async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options, IChatClient inner,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var update in inner.GetStreamingResponseAsync(messages, options, ct))
        {
            foreach (var usage in update.Contents.OfType<UsageContent>())
                SplitInputTokens(usage.Details, update.RawRepresentation switch
                {
                    StreamingResponseCompletedUpdate completed => completed.Response,
                    StreamingResponseIncompleteUpdate incomplete => incomplete.Response,
                    StreamingResponseFailedUpdate failure => failure.Response,
                    _ => null,
                });

            if (update.RawRepresentation is StreamingResponseFailedUpdate failed
                && !update.Contents.OfType<ErrorContent>().Any())
                update.Contents.Add(ProjectError(failed.Response));
            yield return update;
        }
    }

    // OpenAI includes both cache counts in input. Keep the provider total as ordinary input
    // when its breakdown is inconsistent, so that no token is billed twice.
    private static void SplitInputTokens(UsageDetails? usage, ResponseResult? response)
    {
        if (usage?.InputTokenCount is not { } total) return;
        var reads = usage.CachedInputTokenCount ?? 0;
        var writes = CacheWriteTokens(response);
        if (reads < 0 || writes < 0 || reads > total || writes > total - reads)
        {
            usage.InputTokenCount = Math.Max(0, total);
            return;
        }

        usage.InputTokenCount = total - reads - writes;
        if (reads > 0) (usage.AdditionalCounts ??= [])[nameof(UsageAccumulator.CacheReadInputTokens)] = reads;
        if (writes > 0) (usage.AdditionalCounts ??= [])[nameof(UsageAccumulator.CacheCreationInputTokens)] = writes;
    }

    private static long CacheWriteTokens(ResponseResult? response)
    {
        if (response?.Usage?.InputTokenDetails is not { } details) return 0;
#pragma warning disable SCME0001 // The pinned SDK only exposes cache_write_tokens via JsonPatch.
        return details.Patch.TryGetValue("$.cache_write_tokens"u8, out long count) ? count : 0;
#pragma warning restore SCME0001
    }

    private static ErrorContent ProjectError(ResponseResult? response)
    {
        var message = response?.Error?.Message;
        return new ErrorContent(string.IsNullOrEmpty(message)
            ? "The model provider returned a failed response." : message);
    }
}
#pragma warning restore OPENAI001
