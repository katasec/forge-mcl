namespace ForgeMission.Core.Tools;

// The provider owns path confinement and reads in one operation.
public interface IReadOnlyFileProvider : ICapabilityProvider
{
    Task<ToolExecutionResult> ReadAsync(ReadFileCapabilityRequest request, CancellationToken ct);
}
