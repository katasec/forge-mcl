---
type: software-component
title: Chat Clients
description: Provider-SDK boundary that builds Microsoft.Extensions.AI clients and Core runners from provider profiles.
resource: src/ForgeMission.ChatClients
tags: [providers, llm, adapters, aot]
---

# Chat Clients

## Purpose

Builds provider-backed `IChatClient` and `IExpertRunner` instances from Core provider profiles.

## Why this exists

Provider SDKs and their protocol differences must stay below MCL execution. This boundary lets Core depend on provider-neutral contracts while one focused project translates supported provider configuration.

## Owns

- [`ChatClients.Build`](ChatClients.cs) and [`ChatClients.BuildChatClient`](ChatClients.cs) for supported profile values.
- OpenAI Responses client construction, cache accounting and failure normalization in [`OpenAiResponseMapping`](OpenAiResponseMapping.cs).
- Azure, Ollama, and xAI Chat Completions client construction.
- The Anthropic Messages client in [`AnthropicChatClient`](AnthropicChatClient.cs), on `Katasec.Anthropic.Models` wire types.
- Anthropic request/response translation in [`AnthropicMessageMapping`](AnthropicMessageMapping.cs) and SSE streaming in [`AnthropicStream`](AnthropicStream.cs).
- Anthropic provider-error translation in [`AnthropicProviderError`](AnthropicProviderError.cs).
- [`ProviderKeyGuard`](ProviderKeyGuard.cs): refuses to send a provider key whose prefix names another vendor.

## Does not own

- MCL parsing, profile discovery, command-line configuration, mission execution policy, or web-search configuration.

## Change admission

A change belongs here only if it advances construction or protocol adaptation for a supported chat provider behind Core contracts. For profile discovery change `ForgeMission.Core`; for CLI wiring change `ForgeMission.Cli`.

## Use these pieces

- [`ChatClients`](ChatClients.cs) is the public factory hosts call to build an `IExpertRunner` from a provider profile.
- [`ProviderProfile`](../ForgeMission.Core/Manifest/ForgeManifest.cs) is the incoming profile shape.
- [`DirectExpertRunner`](../ForgeMission.Core/Adapters/DirectExpertRunner.cs) is the Core adapter returned by `Build`.
- [`DirectExpertRunnerTests`](https://github.com/katasec/forge-mcl/blob/main/tests/ForgeMission.Mcl.Tests/Adapters/DirectExpertRunnerTests.cs) cover the provider-neutral runner boundary.

## Communicates with

```mermaid
flowchart LR
  Profile[Core ProviderProfile] --> Factory[ChatClients]
  Factory -->|IChatClient| Runner[Core DirectExpertRunner]
  Factory -->|provider calls| Providers[OpenAI / Anthropic-compatible endpoints]
  Runner -->|IExpertRunner| Host[CLI / forge-runner]
```

## Important flows and constraints

- Provider names are normalized by the factory; unknown values fail explicitly.
- Every OpenAI model uses the existing SDK Responses adapter with `store=false` and encrypted reasoning included. Tool-free and tool-capable experts use the same injected `IChatClient` execution path.
- ChatClients 0.5.0 splits OpenAI's inclusive input count into ordinary tokens, cache reads and cache writes in both plain and streaming responses. Missing cache details count as zero. An invalid split leaves the nonnegative input total in the ordinary bucket. Output and total counts stay unchanged.
- OpenAI native failed responses without generic error content are projected to `ErrorContent` at this boundary; Core rejects that content. HTTP errors and cancellation propagate unchanged.
- Generic protected reasoning survives Core's serialized tool continuation. The pinned SDK does not persist native reasoning item IDs; Azure Foundry project-scoped Responses endpoints requiring those IDs are not supported. Azure retains its existing Chat Completions endpoint contract.
- Ollama and xAI use the OpenAI-compatible client with their own default endpoints.
- Anthropic structured output is translated at this boundary; do not leak native provider types into Core.
- ChatClients 0.5.1 defaults Anthropic `max_tokens` to 16,384 and honors explicit limits. A `max_tokens` stop reports `Length`, usage and an `ErrorContent` so Core rejects truncated replies before capturing tools or accepting output.
- ChatClients 0.5.2 gives Anthropic five minutes to return a complete buffered reply or the headers of a streaming reply. Caller cancellation remains active throughout the response.
- Anthropic requests use the five-minute automatic prompt cache on initial and resumed calls with declared tools. Tool-free calls omit `cache_control`.
- Anthropic JSON goes only through `AnthropicJsonContext`, `JsonDocument` and `Utf8JsonWriter`; no reflection serialization.
- Anthropic streams text immediately. The final `message_stop` update reports usage once and includes completed tool calls only after checking the stop reason. A stream without `message_stop` throws.
- A non-2xx Anthropic response or SSE `error` event is thrown as `InvalidOperationException` reading `The model provider (Anthropic) returned an error. Check your provider account. Details: <error.message>` (Details only when there is an `error.message`); the inner exception is `HttpRequestException`.

## Related documentation

- [Provider boundary and supported clients](https://github.com/katasec/mission-control-language/blob/main/docs/design/architecture.md)
- [Code style (zero warnings)](https://github.com/katasec/mission-control-language/blob/main/docs/design/code-style.md#rules)
