using System.CommandLine;
using ForgeMission.Application;
using ForgeMission.Application.Transport;

namespace ForgeMission.Cli.Commands;

// The CLI resolves project command arguments and reports the result. The shared client owns
// the local declaration and the hosted rename.
internal static class ForgeProject
{
    internal static Command BuildCommand(IHttpClientFactory clients)
    {
        var project = new Command("project", "Manage portable Forge projects");
        project.Add(BuildCreateCommand(clients));
        project.Add(BuildRenameCommand(clients));
        return project;
    }

    private static Command BuildCreateCommand(IHttpClientFactory clients)
    {
        var create = new Command("create", "Write forge.project.json in a folder");
        var folder = new Argument<string?>("folder")
        {
            Description = "Existing project folder (default: current directory)",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var name = new Option<string?>("--name") { Description = "Project name (default: the folder name)" };
        create.Add(folder);
        create.Add(name);
        create.SetCancellableAction((result, ct) => RunCoreAsync(result.GetValue(folder), result.GetValue(name),
            request => CreateAsync(request, clients, ct), Console.Out, Console.Error));
        return create;
    }

    private static Command BuildRenameCommand(IHttpClientFactory clients)
    {
        var rename = new Command("rename", "Change the project's hosted display name");
        var name = new Argument<string>("name") { Description = "New project name" };
        var project = new Option<string?>("--project") { Description = "Project file (default ./forge.project.json)" };
        rename.Add(name);
        rename.Add(project);
        rename.SetCancellableAction((result, ct) => RenameAsync(result.GetValue(name)!,
            HostedMissionCommands.RunProject(result.GetValue(project), Directory.GetCurrentDirectory()), clients, ct));
        return rename;
    }

    // The seam keeps output checks independent of the file system owner.
    internal static async Task<int> RunCoreAsync(string? folder, string? name,
        Func<CreateProjectRequest, Task<CreateProjectResponse>> create, TextWriter output, TextWriter error)
    {
        string home;
        try { home = Path.GetFullPath(folder ?? Directory.GetCurrentDirectory()); }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException)
        {
            error.WriteLine($"project creation failed: {failure.Message}");
            return 1;
        }

        var result = await create(new CreateProjectRequest(home) { Name = name });
        if (result.Error is { } failureReason)
        {
            error.WriteLine(failureReason.Message);
            return 1;
        }
        if (result.Created is not { } created)
        {
            error.WriteLine("Forge returned no project creation result.");
            return 1;
        }

        var projectFile = Path.Combine(created.HomePath, HostedMissionCommands.DefaultProjectFile);
        output.WriteLine($"Project: {projectFile}");
        output.WriteLine(folder is null ? "Run `forge run <mission> \"<prompt>\"`." :
            $"Run `forge run --project '{projectFile.Replace("'", "''")}' <mission> \"<prompt>\"`.");
        return 0;
    }

    private static async Task<CreateProjectResponse> CreateAsync(CreateProjectRequest request, IHttpClientFactory clients,
        CancellationToken cancellationToken)
    {
        await using var app = ApplicationComposition.Create(clients, cancellationToken);
        return await app.MissionConversations.CreateProjectAsync(request, cancellationToken);
    }

    private static async Task<int> RenameAsync(string name, string projectFile, IHttpClientFactory clients, CancellationToken ct)
    {
        if (PlatformLogin.SignedInPlatform() is null) return 1;

        await using var app = ApplicationComposition.Create(clients, ct);
        try
        {
            var result = await app.MissionConversations.RenameProjectAsync(new(projectFile, name), ct);
            if (result.Error is { } error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
            if (result.Renamed is not { } renamed)
                throw new InvalidOperationException("Forge returned no project rename result.");

            Console.WriteLine(renamed.Name);
            return 0;
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            Console.Error.WriteLine($"project rename failed: {failure.Message}");
            return 1;
        }
    }
}
