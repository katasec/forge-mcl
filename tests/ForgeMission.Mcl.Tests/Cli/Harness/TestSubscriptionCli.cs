using System.Text.Json;

namespace ForgeMission.Tests.Cli.Harness;

/// <summary>A POSIX test executable that acknowledges sign-in and supplies a controlled Codex reply.</summary>
internal static class TestSubscriptionCli
{
    public const string Model = "gpt-6.3-astra";
    public const string Profile = $$"""
        [providers.default]
        provider = "cli"
        cli = "codex"
        model = "{{Model}}"

        """;

    public static void Install(string directory, string reply)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The test subscription CLI is a POSIX executable.");

        var executable = Path.Combine(directory, "codex");
        var message = """{"type":"item.completed","item":{"type":"agent_message","text":""" + JsonSerializer.Serialize(reply) + "}}";
        File.WriteAllText(executable, $$"""
            #!/bin/sh
            set -eu
            if [ "$1" = login ]; then
                printf '%s\n' 'Logged in using ChatGPT' >&2
                exit 0
            fi
            [ "$1" = exec ]
            cat >/dev/null
            cat <<'EVENTS'
            {"type":"thread.started"}
            {"type":"turn.started"}
            {{message}}
            {"type":"turn.completed"}
            EVENTS
            """);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
