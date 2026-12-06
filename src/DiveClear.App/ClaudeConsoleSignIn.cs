using System.Diagnostics;
using System.IO;

namespace DiveClear.App;

internal static class ClaudeConsoleSignIn
{
    internal static async Task<string> RunAsync(string executable, string directory, string action, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)
            || !Path.GetFileName(executable).Equals("ant.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose ant.exe from the official Anthropic CLI for Windows.");

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(name);
        start.Environment["ANTHROPIC_CONFIG_DIR"] = Path.Combine(directory, "ClaudeConsole");
        start.ArgumentList.Add("auth");
        switch (action)
        {
            case "login":
            case "logout":
                start.ArgumentList.Add(action);
                break;
            case "token":
                start.ArgumentList.Add("print-credentials");
                start.ArgumentList.Add("--access-token");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Anthropic CLI.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(token);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
            }
            await Task.WhenAll(output, error);
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException("The Anthropic CLI could not complete the request. Check your Claude Console workspace and CLI version.");
        if (action != "token")
            return "";
        string value = (await output).Trim();
        if (string.IsNullOrEmpty(value) || value.Any(char.IsWhiteSpace))
            throw new InvalidDataException("The Anthropic CLI returned no usable workspace token. Sign in again.");
        return value;
    }
}
