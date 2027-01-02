---
type: software-component
title: Mission Core
description: Provider-neutral MCL parsing, resolution, pipeline execution, and reusable capability contracts.
resource: src/ForgeMission.Core
tags: [mcl, execution, contracts, capabilities]
---

# Mission Core

## Purpose

Supplies the provider-neutral implementation of MCL mission loading, resolution, and execution, plus reusable contracts and primitives shared by hosts.

## Why this exists

Mission semantics must be executable without coupling the language runtime to a particular provider, executable host, or client. This project keeps those durable semantics and shared primitives in one AOT-compatible library.

## Owns

- Expert definitions and loading, mission/lock-file resolution, and `forge.toml` manifest reading.
- Pipeline execution, trace/result contracts, and the provider-neutral [`IExpertRunner`](Runtime/IExpertRunner.cs) seam.
- Core 0.6.0 exposes [`ChildProcess.ExchangeAsync`](Runtime/ChildProcess.cs) and `ChildProcessLimits` for callers that start a child with redirected stdin, stdout and stderr. The caller chooses the executable, environment and timeout. Core bounds output and handles cancellation and cleanup.
- On resume Core restores text tool results as strings so providers replay the original text without extra JSON quotes. Other JSON values retain their types.
- [`UsageAccumulator`](Adapters/UsageTrackingChatClient.cs) tracks `CacheCreationInputTokens` and `CacheReadInputTokens` separately. Missing counts contribute zero. Pricing belongs to Billing.
- Reusable workspace and capability contracts and dispatch primitives.
- The user's Forge home ([`ForgeHome`](Resolution/ForgeHome.cs)) and its credential file ([`CredentialStore`](Resolution/CredentialStore.cs)).

## Does not own

- Provider SDK selection, command-line UX, HTTP serving, or Project/conversation state.
- The scoped local-capability authority: Client Runtime (Bob, in forge-client) composes these capability primitives and owns its policy, admission, confirmation, audit, and lifetime.

## Change admission

A change belongs here only if it advances provider-neutral MCL execution, resolution, or a reusable contract/primitives boundary. For provider construction change `ForgeMission.ChatClients`; for scoped local capability authority change Client Runtime (Bob) in forge-client.

## Use these pieces

- [`PipelineRunner`](Runtime/PipelineRunner.cs) is the one MCL interpreter: it executes a parsed mission with resolved experts and named runners. With root tools a run pauses on an agent's declared tool call at any depth, without holding capability authority; `ResumeAsync` replays the checkpoint's log of completed steps and continues the paused agent's tool turn.
- [`PipelineRunOptions.StreamLlmDeltas`](Runtime/PipelineRunOptions.cs) (set only by a durable executor) streams each tool-free, non-judge llm step and emits its chunks as `PipelineStepDelta` trace facts; the step completes with its plain text as a pass. Judges, steps with tools attached, and parallel steps keep `RunAsync`. One helper in `PipelineRunner` decides streaming.
- [`PipelineRunOptions.ChatHistory`](Runtime/ChatHistory.cs) carries a durable chat's earlier turns as user/assistant messages; every llm step of the root mission sends `system + history + user(step input)`; step 1's input is the root mission's first declared parameter (the new message), not "Begin.". Child missions get none, and it is never checkpointed (pass it again on resume).
- [`IExpertRunner`](Runtime/IExpertRunner.cs) is the only runner abstraction used by the pipeline.
- [`ExpertResolver`](Resolution/ExpertResolver.cs), [`ExpertLoader`](Experts/ExpertLoader.cs), and [`ForgeTomlReader`](Manifest/ForgeTomlReader.cs) provide the resolution inputs; [`MissionValidator`](Experts/MissionValidator.cs) checks a parsed mission against its experts.
- [`DurableMissionPackageValidator`](Runtime/DurableMissionPackageValidator.cs) constructs and validates resolved package values without reading files, credentials or environment expressions. `TryCreate` selects the first mission and its first parameter (empty for a parameterless root). Validated output reports sorted `AdmittedInputNames`, reachable `ProviderProfileNames`, and an ordinal `SelectedProviders` lookup. Deployment owns provider availability.
- [`DurableMissionInputPolicy`](Runtime/DurableMissionInputPolicy.cs) checks supplied names against required root parameters and admitted inputs. The package validator delegates to the same policy with the names from the validated package.
- [`PipelineRunnerTests`](https://github.com/katasec/forge-mcl/blob/main/tests/ForgeMission.Mcl.Tests/Runtime/PipelineRunnerTests.cs) and [`CapabilityDispatcherTests`](https://github.com/katasec/forge-mcl/blob/main/tests/ForgeMission.Mcl.Tests/Tools/CapabilityDispatcherTests.cs) cover execution and capability contracts.

## Communicates with

```mermaid
flowchart LR
  Source[.mcl source] --> Parser[ForgeMission.Parser]
  Parser -->|AST| Core[Mission Core]
  Clients[ForgeMission.ChatClients] -->|builds IExpertRunner| Core
  Core -->|IWebSearch| Scout[ForgeMission.Scout]
  Core -->|MissionResult and trace| Client[Forge Client]
```

## Important flows and constraints

- `DurableMissionAssetInput` values carry (canonical relative path, content type, bytes, SHA-256 and executable bit). The actual source-generated camelCase JSON value must fit 4 MiB, including base64/escaping. Assets cannot collide with staged metadata/expert files or use runtime `inputs/` and `outputs/` paths. A package does not authorize a filesystem scan. Empty/missing assets retain format-1 hashes. The retained six-argument package constructor serves already-published clients; `JsonConstructor` selects the seven-argument semantic constructor for generated deserialization.
- The asset executable bit is not part of the package hash: scripts run through their interpreter, so Forge carries no execute permission. The `Executable` field remains, ignored, only so Katasec.Forge.Client 0.15 still binds; Core 0.1.10 deletes it.
- `ForgeTomlReader.TryReadDistribution` reads literal expert locators and package assets alongside provider and model fields. It skips hosted credentials and endpoints before evaluating values. Hosted model expressions use `env("MCL_MODEL", "literal fallback")`. `TryRead` reads the full local configuration. Package admission rejects authored MCL environment expressions and reserved credential/runtime names. Expert inputs are forwarded when present, and root parameters are required.
- For `provider = "cli"`, both readers require a literal `cli` of `"claude"` or `"codex"` and a literal model identifier. Core pins `claude-cli` or `codex-cli` with that model. CLI profiles reject credentials and endpoints.
- `ValidatedDurableMissionPackage.ReachableExpertNames` lists each resolved expert reachable
  from the root once, in ordinal order. Each LLM step keeps its own provider selection.
- `PipelineRunOptions.RecordModelCalls` waits for the rendered messages to be recorded before
  invoking the model and records the raw result before interpreting it. In Core 0.11.0,
  `HasReachableAgent` identifies packages with reachable LLM agents. Only those agent steps
  receive `DirectExpertRunner.RecordedAgentTools`. The adapter handles calls within the step.
  An `IReadOnlyFileProvider` advertises only Read and receives the typed request after authorization.
  Generic tool declarations
  and checkpoints reserve the retired `ClientInference` name.
- `TryCreate` writes format 1 with the existing singular provider and model selection for one declared reachable LLM profile. With zero reachable LLM profiles or an undeclared singleton, format 1 carries no selection. Two or more reachable LLM profiles require a subscription CLI declaration for each name. Format 2 pins those named provider and model pairs in ordinal order and includes them in the hash. Effort stays local.
- Root-tool checkpoints derive admitted names from root parameters/reachable expert inputs and retain only those values. Inner format 3 checks that set and the complete execution-semantic fingerprint before replay; envelope 1 remains. Old inner formats are refused. Scratch roots and `ExpertDirectory` do not affect identity; completed side effects replay from the log. Opaque authored text is never rewritten for paths.
- `PipelineRunOptions.ExecutionWorkspace` is runtime-only and inherited by child missions. Its verified artifact registry maps root-relative paths to digests and retains the caller's live dictionary through `IReadOnlyDictionary`. Exec makes matching declared input values absolute in its process copy, keeps expert-relative cwd and literal args, and supplies runtime directory/stdin/environment bindings. `GetStepOutputDirectory` calculates `outputs/<SHA256-of-StepKey>/<attempt>` without I/O. Every emitted lifecycle trace carries that `StepKey`.
- Exec concurrently exchanges bounded stdin/stdout (4 MiB each) and stderr (64 KiB). It owns a POSIX group before execution and retains its unreaped root through cleanup, or associates a Windows job before execution. Early root exit does not release descendant ownership. Cleanup joins I/O/native observation and reaps its direct root; container init owns adopted orphan reaping. Bare Linux PID1 exec is refused before launch. Observed cleanup failure remains IOException even during caller cancellation. Closed unread stdin alone is allowed; other I/O failures remain visible. Remaining process environment/identity is inherited; this is lifecycle management, not a sandbox. Programs returning reusable file paths must use paths relative to `FORGE_WORK_DIR`. Runtime bindings never enter checkpoint context by injection.
- ONNX retains numeric classifier semantics and expert-relative model resolution. Native loading and inference permit sibling branches to launch, use native termination on cancellation, and join before disposing session, options, and results. Tests execute numeric identity and cancellable Loop graphs.

- The parser only establishes syntax; expert resolution is eager and fails before execution.
- The pipeline selects a named runner per `using` profile and never takes provider-specific types.
- AOT callers must retain source-generated JSON and the existing reflection-preservation rules; do not introduce runtime reflection as a convenience.

## Related documentation

- [Architecture](https://github.com/katasec/mission-control-language/blob/main/docs/design/architecture.md)
- [Language design](https://github.com/katasec/mission-control-language/blob/main/docs/design/language.md)
