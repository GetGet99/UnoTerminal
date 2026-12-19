using System.Runtime.InteropServices;
using Porta.Pty;

namespace UnoTerminal.Demo.Transport;

public static class ShellLauncher
{
    public static PtyOptions CreateOptions(int cols, int rows)
    {
        var app = ResolveShell(out var arguments);
        return new PtyOptions
        {
            Name = "UnoTerminal Demo",
            Cols = Math.Max(1, cols),
            Rows = Math.Max(1, rows),
            Cwd = Environment.CurrentDirectory,
            App = app,
            CommandLine = arguments,
            Environment = new Dictionary<string, string>
            {
                ["TERM"] = "xterm-256color",
                ["COLORTERM"] = "truecolor",
            },
        };
    }

    private static string ResolveShell(out string[] arguments)
    {
        arguments = [];
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var candidate in new[] { "pwsh.exe", "powershell.exe", "cmd.exe" })
            {
                var path = ResolveOnPath(candidate);
                if (path is not null)
                {
                    return path;
                }
            }

            return Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }

        var shell = Environment.GetEnvironmentVariable("SHELL");
        if (!string.IsNullOrWhiteSpace(shell) && File.Exists(shell))
        {
            return shell;
        }

        return "/bin/bash";
    }

    private static string? ResolveOnPath(string fileName)
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }

        foreach (var directory in pathVariable.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory.Trim('"'), fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
