using ForgeMission.Core.Tools;

namespace ForgeMission.Tests.Tools;

public sealed class CapabilityDispatcherTests
{
    [Fact]
    public void DefaultPolicy_AutoApprovesExistingFileAndTerminalCapabilities()
    {
        var policy = CapabilityAuthorizationPolicy.Default;

        Assert.Equal(AuthorizationOutcome.AutoApproved, policy.RuleFor("file").Outcome);
        Assert.Equal(AuthorizationOutcome.AutoApproved, policy.RuleFor("terminal").Outcome);
        Assert.Equal(AuthorizationOutcome.AutoDenied, policy.RuleFor("unknown").Outcome);
    }

    [Fact]
    public async Task AutoDenied_RequestDoesNotInvokeProvider_AndIsAudited()
    {
        var provider = new CountingFileProvider();
        var capabilities = new CapabilityRegistry([provider]);
        var auditLog = new InMemoryCapabilityAuditLog();
        var dispatcher = new CapabilityDispatcher(capabilities,
            new FixedOutcomeAuthorizer(AuthorizationOutcome.AutoDenied), auditLog);

        var result = await dispatcher.DispatchAsync("file", new ReadFileCapabilityRequest("notes.txt", 0, null), default);

        Assert.True(result.IsError);
        Assert.Equal(0, provider.InvocationCount);
        var audit = Assert.Single(auditLog.Records);
        Assert.Equal("file", audit.CapabilityName);
        Assert.Equal(AuthorizationOutcome.AutoDenied, audit.Outcome);
        Assert.False(audit.ProviderInvoked);
        Assert.False(audit.Succeeded);
    }

    [Theory]
    [MemberData(nameof(FileRequests))]
    public async Task FileRequest_WithoutFileProvider_ReturnsUnavailable_AndDoesNotInvokeProvider(ICapabilityRequest request)
    {
        var auditLog = new InMemoryCapabilityAuditLog();
        var dispatcher = new CapabilityDispatcher(new CapabilityRegistry([]),
            new PolicyCapabilityAuthorizer(CapabilityAuthorizationPolicy.Default), auditLog);

        var result = await dispatcher.DispatchAsync("file", request, default);

        Assert.True(result.IsError);
        Assert.Equal("File capability is unavailable.", result.Content);
        Assert.False(Assert.Single(auditLog.Records).ProviderInvoked);
    }

    public static TheoryData<ICapabilityRequest> FileRequests() =>
    [
        new ReadFileCapabilityRequest("notes.txt", 0, null),
        new EditFileCapabilityRequest("notes.txt", "a", "b", ReplaceAll: false),
        new WriteFileCapabilityRequest("notes.txt", "x"),
    ];

    [Theory]
    [InlineData(AuthorizationOutcome.AutoDenied, false)]
    [InlineData(AuthorizationOutcome.RequiresUserConfirmation, false)]
    [InlineData(AuthorizationOutcome.AutoApproved, true)]
    public async Task ReadOnly_provider_only_receives_authorized_reads(AuthorizationOutcome outcome, bool allowed)
    {
        var reader = new RecordingReader();
        var auditLog = new InMemoryCapabilityAuditLog();
        var dispatcher = new CapabilityDispatcher(new CapabilityRegistry([reader]),
            new FixedOutcomeAuthorizer(outcome), auditLog);
        var request = new ReadFileCapabilityRequest("notes.txt", 2, 3);
        using var cancellation = new CancellationTokenSource();

        var result = await dispatcher.DispatchAsync("file", request, cancellation.Token);

        Assert.Equal(!allowed, result.IsError);
        if (allowed)
        {
            Assert.Equal((request, cancellation.Token), Assert.Single(reader.Calls));
            Assert.Equal("read result", result.Content);
        }
        else
            Assert.Empty(reader.Calls);
        var audit = Assert.Single(auditLog.Records);
        Assert.Equal(outcome, audit.Outcome);
        Assert.Equal(allowed, audit.ProviderInvoked);
        Assert.Equal(allowed, audit.Succeeded);
    }

    [Fact]
    public async Task ReadOnly_provider_exposes_only_read()
    {
        var reader = new RecordingReader();
        var capabilities = new CapabilityRegistry([reader]);
        var auditLog = new InMemoryCapabilityAuditLog();
        var dispatcher = new CapabilityDispatcher(capabilities,
            new FixedOutcomeAuthorizer(AuthorizationOutcome.AutoApproved), auditLog);

        Assert.Same(AgentToolDeclarations.Read, Assert.Single(capabilities.ToolDeclarations));
        Assert.True((await dispatcher.DispatchAsync("file", new EditFileCapabilityRequest("a", "x", "y", false), default)).IsError);
        Assert.True((await dispatcher.DispatchAsync("file", new WriteFileCapabilityRequest("a", "x"), default)).IsError);
        Assert.True((await dispatcher.DispatchAsync("terminal", new ExecuteTerminalCapabilityRequest("echo"), default)).IsError);
        Assert.Empty(reader.Calls);
        Assert.All(auditLog.Records, audit => Assert.False(audit.ProviderInvoked));
    }

    [Fact]
    public async Task DefaultPolicy_RequestInvokesProvider_AndIsAudited()
    {
        var provider = new CountingTerminalProvider();
        var capabilities = new CapabilityRegistry([provider]);
        var auditLog = new InMemoryCapabilityAuditLog();
        var dispatcher = new CapabilityDispatcher(capabilities,
            new PolicyCapabilityAuthorizer(CapabilityAuthorizationPolicy.Default), auditLog);

        var result = await dispatcher.DispatchAsync("terminal", new ExecuteTerminalCapabilityRequest("echo hello"), default);

        Assert.False(result.IsError);
        Assert.Equal(1, provider.InvocationCount);
        var audit = Assert.Single(auditLog.Records);
        Assert.Equal(AuthorizationOutcome.AutoApproved, audit.Outcome);
        Assert.True(audit.ProviderInvoked);
        Assert.True(audit.Succeeded);
        Assert.NotEqual(default, audit.Timestamp);
    }

    [Fact]
    public async Task Confirmation_IsEvaluatedPerRequest_AndEachDispatchIsAudited()
    {
        var provider = new CountingTerminalProvider();
        var capabilities = new CapabilityRegistry([provider]);
        var auditLog = new InMemoryCapabilityAuditLog();
        var confirmation = new CountingConfirmationHandler();
        var dispatcher = new CapabilityDispatcher(capabilities,
            new FixedOutcomeAuthorizer(AuthorizationOutcome.RequiresUserConfirmation), auditLog, confirmation);

        var first = await dispatcher.DispatchAsync("terminal", new ExecuteTerminalCapabilityRequest("echo first"), default);
        var second = await dispatcher.DispatchAsync("terminal", new ExecuteTerminalCapabilityRequest("echo second"), default);

        Assert.False(first.IsError);
        Assert.False(second.IsError);
        Assert.Equal(2, confirmation.InvocationCount);
        Assert.Equal(2, provider.InvocationCount);
        Assert.Equal(2, auditLog.Records.Count);
        Assert.All(auditLog.Records, record =>
        {
            Assert.Equal(AuthorizationOutcome.RequiresUserConfirmation, record.Outcome);
            Assert.True(record.UserConfirmed);
            Assert.True(record.ProviderInvoked);
        });
    }

    private sealed class FixedOutcomeAuthorizer(AuthorizationOutcome outcome) : ICapabilityAuthorizer
    {
        public Task<AuthorizationOutcome> AuthorizeAsync(string capabilityName, object request, CancellationToken ct) =>
            Task.FromResult(outcome);
    }

    private sealed class CountingConfirmationHandler : ICapabilityConfirmationHandler
    {
        public int InvocationCount { get; private set; }

        public Task<bool> ConfirmAsync(CapabilityConfirmationRequest request, CancellationToken ct)
        {
            InvocationCount++;
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingReader : IReadOnlyFileProvider
    {
        public string CapabilityName => "file";
        public List<(ReadFileCapabilityRequest, CancellationToken)> Calls { get; } = [];

        public Task<ToolExecutionResult> ReadAsync(ReadFileCapabilityRequest request, CancellationToken ct)
        {
            Calls.Add((request, ct));
            return Task.FromResult(new ToolExecutionResult("read result"));
        }
    }

    private sealed class CountingFileProvider : IFileProvider
    {
        public string CapabilityName => "file";
        public IReadOnlyList<string> Roots => [];
        public int InvocationCount { get; private set; }

        public bool TryResolvePath(string path, out string resolved, out string? error)
        {
            InvocationCount++;
            resolved = path;
            error = null;
            return true;
        }

        public Task<bool> ExistsAsync(string resolvedPath, CancellationToken ct = default)
        {
            InvocationCount++;
            return Task.FromResult(true);
        }

        public Task<string> ReadFileAsync(string resolvedPath, CancellationToken ct = default)
        {
            InvocationCount++;
            return Task.FromResult("content");
        }

        public Task WriteFileAsync(string resolvedPath, string content, CancellationToken ct = default)
        {
            InvocationCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class CountingTerminalProvider : ITerminalProvider
    {
        public string CapabilityName => "terminal";
        public int InvocationCount { get; private set; }

        public Task<ToolExecutionResult> ExecuteAsync(
            string command,
            string? workingDir = null,
            CancellationToken ct = default)
        {
            InvocationCount++;
            return Task.FromResult(new ToolExecutionResult(command));
        }
    }
}
