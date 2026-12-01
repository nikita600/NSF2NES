using System.Diagnostics;

namespace NSF2NES.Core;

/// <summary>Thin wrapper for shelling out to ca65/ld65 with clear failure messages.</summary>
public static class ProcessRunner
{
    public static void Run(string fileName, IEnumerable<string> arguments, string workingDirectory)
    {
        var argumentList = arguments.ToList();

        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true, // no console flashes when run from the window
        };

        foreach (string arg in argumentList)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");

        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"'{fileName} {string.Join(' ', argumentList)}' failed with exit code {process.ExitCode}:\n" +
                stdout + stderr);
        }
    }
}
