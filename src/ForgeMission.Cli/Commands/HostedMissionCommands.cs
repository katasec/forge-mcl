using System.Diagnostics;
using System.CommandLine;
using ForgeMission.Cli.Services;
using ForgeMission.Core.Resolution;
using ForgeMission.MissionRegistry;
using Katasec.OciClient;

namespace ForgeMission.Cli.Commands;

// Run and packaging commands: `forge run` (run locally with cloud history in a project)
// and `forge publish` (package a mission directory into an OCI artifact and push it).
// `forge run` picks the project file (--project, else ./forge.project.json) and hands off to
// ForgeDurableRun. `forge publish` checks for mission.mcl, resolves the tagged target with OciReference,
// packs with MissionBundle, reads the registry token from CredentialStore and pushes with
// Katasec.OciClient.
internal static class HostedMissionCommands
{
    // ---------------------------------------------------------------------------
    // forge run

    internal static Command BuildRunCommand(IHttpClientFactory clients, string ociBase)
    {
        var missionArg = new Argument<string>("mission") { Description = "A .mcl path or OCI reference" };
        var promptArg = new Argument<string>("prompt") { Description = "The mission's free-text input" };
        var projectOpt = new Option<string?>("--project") { Description = "Project file (default ./forge.project.json)" };
        var verboseOpt = new Option<bool>("--verbose") { Description = "Show expert steps, model requests and results, and errors on stderr" };
        var inputOpt = new Option<string[]>("--input")
        {
            Description = "A named mission input, repeatable: name=value for text, name=@file for a file (a text file's contents)",
            AllowMultipleArgumentsPerToken = false,
        };
        var cmd = new Command("run", "Run a mission locally, keep its cloud history, and print the answer. " +
            "LLM steps use a signed-in Claude or Codex CLI.");
        cmd.Add(missionArg);
        cmd.Add(promptArg);
        cmd.Add(projectOpt);
        cmd.Add(verboseOpt);
        cmd.Add(inputOpt);
        // A missing project is reported by forge-client's shared open.
        cmd.SetCancellableAction((result, cancellationToken) => ForgeDurableRun.RunAsync(clients,
            RunProject(result.GetValue(projectOpt), Directory.GetCurrentDirectory()), result.GetValue(missionArg)!,
            result.GetValue(promptArg)!, result.GetValue(inputOpt) ?? [], ociBase, result.GetValue(verboseOpt), cancellationToken));
        return cmd;
    }

    internal const string DefaultProjectFile = "forge.project.json";

    /// <summary>The run's project file: --project when given, else forge.project.json in
    /// <paramref name="directory"/>.</summary>
    internal static string RunProject(string? option, string directory) =>
        option ?? Path.Combine(directory, DefaultProjectFile);

    // ---------------------------------------------------------------------------
    // forge publish — package a mission directory and push it to an OCI registry

    internal static Command BuildPublishCommand(string ociBase)
    {
        var refArg  = new Argument<string>("reference") { Description = "OCI reference, e.g. ghcr.io/katasec/forge-mission-guard:0.1.0" };
        var dirArg  = new Argument<DirectoryInfo>("dir") { Description = "Mission directory", Arity = ArgumentArity.ZeroOrOne, DefaultValueFactory = _ => new DirectoryInfo(".") };
        var descOpt = new Option<string?>("--description") { Description = "Human description (annotation)" };

        var cmd = new Command("publish", "Package a mission directory into a self-contained OCI artifact and push it");
        cmd.Add(refArg);
        cmd.Add(dirArg);
        cmd.Add(descOpt);

        cmd.SetCancellableAction(async (result, cancellationToken) =>
        {
            var reference = result.GetValue(refArg)!;
            var dir       = result.GetValue(dirArg)!;
            var desc      = result.GetValue(descOpt);

            if (!File.Exists(Path.Combine(dir.FullName, "mission.mcl")))
                CliDiagnostics.Die($"No mission.mcl in {dir.FullName} — point at a mission directory.");

            // Publish reads its target with the same grammar `forge run` pulls with.
            OciReference target;
            try { target = OciReference.ResolveTagged(reference, ociBase); }
            catch (ArgumentException ex) { CliDiagnostics.Die(ex.Message); throw new UnreachableException(); }
            var (registry, name, tag) = (target.Registry, target.Name, target.Reference);

            var bundle = MissionBundle.Pack(dir.FullName);
            var token  = CredentialStore.GetToken(registry);
            if (string.IsNullOrWhiteSpace(token))
                Console.Error.WriteLine($"Warning: no credential for {registry} (set FORGE_REGISTRY_TOKEN or 'forge registry login').");

            var annotations = desc is null
                ? null
                : new Dictionary<string, string> { ["org.opencontainers.image.description"] = desc };

            using var client = new OciClient(credential: token);
            var digest = await client.PushMissionAsync(registry, name, tag, bundle, annotations, cancellationToken);

            Console.WriteLine($"Published {registry}/{name}:{tag} ({bundle.Length} bytes)");
            Console.WriteLine($"Digest:  {digest}");
            Console.WriteLine($"Pinned:  {registry}/{name}@{digest}");
        });

        return cmd;
    }
}
