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

    public static void Install(string directory, string reply, string? readRequest = null)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The test subscription CLI is a POSIX executable.");

        var executable = Path.Combine(directory, "codex");
        static string Message(string text) =>
            """{"type":"item.completed","item":{"type":"agent_message","text":""" + JsonSerializer.Serialize(text) + "}}";
        if (readRequest is not null)
            File.WriteAllText(executable + ".read", Message(readRequest) + "\n");
        File.WriteAllText(executable, $$"""
            #!/bin/sh
            set -eu
            if [ "$1" = login ]; then
                printf '%s\n' 'Logged in using ChatGPT' >&2
                exit 0
            fi
            [ "$1" = exec ]
            cat >/dev/null
            printf '%s\n' '{"type":"thread.started"}' '{"type":"turn.started"}'
            if [ -f "$0.read" ]; then
                cat "$0.read"
                rm "$0.read"
            else
                printf '%s\n' '{{Message(reply)}}'
            fi
            printf '%s\n' '{"type":"turn.completed"}'
            """);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
