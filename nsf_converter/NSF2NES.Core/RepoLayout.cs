namespace NSF2NES.Core;

/// <summary>
/// Locates the repository root (the directory containing both nes_player/
/// and nsf_converter/) relative to the running assembly, so the CLI works
/// regardless of the current working directory it was launched from.
/// </summary>
public static class RepoLayout
{
    public static string FindRoot(string startDirectory)
    {
        var dir = new DirectoryInfo(startDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "nes_player", "core")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not find the repository root (a 'nes_player/core' directory) above '{startDirectory}'.");
    }

    /// <summary>
    /// Resolves a cc65 tool, preferring the project-local install at
    /// &lt;repoRoot&gt;/cc65/bin (see README.md "Toolchain setup") and falling
    /// back to PATH.
    /// </summary>
    public static string ResolveCc65Tool(string repoRoot, string toolName)
    {
        string vendored = Path.Combine(repoRoot, "cc65", "bin", toolName + ".exe");
        return File.Exists(vendored) ? vendored : toolName;
    }
}
