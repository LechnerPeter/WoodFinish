using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WoodFinish.Website;

public sealed class GitResult
{
    public int ExitCode;
    public string Output = "";
    public string Error = "";
    public bool Ok => ExitCode == 0;

    /// <summary>Output and error text joined, for showing to the user.</summary>
    public string Text => (Output + "\n" + Error).Trim();
}

/// <summary>
/// Runs the user's git on the website repo.
/// Never changes or stages anything except the paths it is given, because the repo may hold
/// unrelated work in progress.
/// </summary>
public static class GitRunner
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(120);

    /// <summary>Runs "git &lt;args&gt;" in the repo folder without a console window and returns its output. Never throws for a non-zero exit code.</summary>
    public static async Task<GitResult> RunAsync(string repoPath, params string[] args)
    {
        var result = new GitResult();
        Process? process = null;
        try
        {
            var startInfo = new ProcessStartInfo("git")
            {
                WorkingDirectory = repoPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            // Makes git fail instead of waiting for a password on a console nobody can see.
            startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (string arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                result.ExitCode = -1;
                result.Error = "git could not be started.";
                return result;
            }

            // Read both pipes while the process runs, otherwise a full pipe blocks git.
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();

            using var timeout = new CancellationTokenSource(CommandTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                KillProcessTree(process);
                result.ExitCode = -1;
                result.Error = $"git {FirstArgument(args)} did not finish within {(int)CommandTimeout.TotalSeconds} seconds and was stopped.";
                return result;
            }

            result.ExitCode = process.ExitCode;
            result.Output = await stdout;
            result.Error = await stderr;
            return result;
        }
        catch (Exception ex)
        {
            result.ExitCode = -1;
            result.Error = ex is Win32Exception
                ? "git could not be started. Install Git for Windows and make sure git is on the PATH. (" + ex.Message + ")"
                : ex.Message;
            return result;
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>"git status --porcelain" limited to the given repo-relative paths (all paths when empty).</summary>
    public static Task<GitResult> StatusAsync(string repoPath, IEnumerable<string> relativePaths)
    {
        List<string> paths = NonEmpty(relativePaths);
        string[] args = paths.Count == 0
            ? new[] { "status", "--porcelain" }
            : new[] { "status", "--porcelain", "--" }.Concat(paths).ToArray();
        return RunAsync(repoPath, args);
    }

    /// <summary>
    /// Stages exactly these paths and commits exactly these paths ("git add -- paths", then
    /// "git commit -m message -- paths"), leaving every other staged or unstaged change untouched.
    /// Returns a successful result with an explanatory Output when there is nothing to commit.
    /// </summary>
    public static async Task<GitResult> CommitPathsAsync(string repoPath, IEnumerable<string> relativePaths, string message)
    {
        List<string> paths = NonEmpty(relativePaths);
        if (paths.Count == 0)
        {
            return new GitResult { ExitCode = -1, Error = "No files were given to commit." };
        }

        GitResult add = await RunAsync(repoPath, new[] { "add", "--" }.Concat(paths).ToArray());
        if (!add.Ok)
        {
            return add;
        }

        GitResult status = await StatusAsync(repoPath, paths);
        if (!status.Ok)
        {
            return status;
        }

        if (string.IsNullOrWhiteSpace(status.Output))
        {
            return new GitResult { ExitCode = 0, Output = "Nothing to commit: the page is already up to date in git." };
        }

        // Naming the paths makes commit take only them, even when other changes are staged.
        return await RunAsync(repoPath, new[] { "commit", "-m", message, "--" }.Concat(paths).ToArray());
    }

    /// <summary>"git push" of the current branch to its upstream.</summary>
    public static Task<GitResult> PushAsync(string repoPath)
    {
        return RunAsync(repoPath, "push");
    }

    /// <summary>Name of the current branch, or empty when it cannot be determined.</summary>
    public static async Task<string> CurrentBranchAsync(string repoPath)
    {
        GitResult result = await RunAsync(repoPath, "rev-parse", "--abbrev-ref", "HEAD");
        return result.Ok ? result.Output.Trim() : "";
    }

    private static List<string> NonEmpty(IEnumerable<string>? paths)
    {
        return (paths ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
    }

    private static string FirstArgument(string[] args)
    {
        return args.Length > 0 ? args[0] : "command";
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process ended on its own in the meantime.
        }
        catch (Win32Exception)
        {
            // Access denied or already gone; the timeout result is still reported.
        }
    }
}
