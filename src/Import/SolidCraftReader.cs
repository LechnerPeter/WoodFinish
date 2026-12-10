using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace WoodFinish.Import;

/// <summary>
/// Reads a SolidCraft design (.sc) by letting SolidCraft's own command-line tool rebuild it and write
/// a 3MF, which keeps the body names and millimetres. The design file itself is only read, never changed.
/// </summary>
internal static class SolidCraftReader
{
    private const int TimeoutMs = 180_000;
    private const string CliName = "solidcraft-cli.exe";

    public static ReaderResult Read(string path, ImportOptions options)
    {
        string? cli = FindCli();
        if (cli == null)
            throw new ImportException(
                "Opening a SolidCraft design needs SolidCraft installed (solidcraft-cli.exe was not found in " +
                "\"Program Files\\SolidCraft\" or on the PATH). Alternatively export 3MF from SolidCraft with File > Save as mesh.");

        string workDir = Path.Combine(Path.GetTempPath(), "WoodFinish-sc-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            string output = Path.Combine(workDir, "design.3mf");
            Convert(cli, Path.GetFullPath(path), output, workDir);

            ReaderResult result = ThreeMfReader.Read(output, options);
            result.Format = "SolidCraft design";
            return result;
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>solidcraft-cli.exe from the SOLIDCRAFT_CLI variable, the usual install folders or the PATH; null when missing.</summary>
    public static string? FindCli()
    {
        var candidates = new List<string>();
        string? configured = Environment.GetEnvironmentVariable("SOLIDCRAFT_CLI");
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured.Trim());

        foreach (Environment.SpecialFolder folder in new[]
                 {
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.LocalApplicationData,
                 })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length == 0) continue;
            candidates.Add(Path.Combine(root, "SolidCraft", CliName));
            candidates.Add(Path.Combine(root, "Programs", "SolidCraft", CliName));
        }

        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Trim().Length > 0) candidates.Add(Path.Combine(dir.Trim(), CliName));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static void Convert(string cli, string input, string output, string workDir)
    {
        var psi = new ProcessStartInfo(cli)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in new[] { "run", "--in", input, "--out", output, "--quiet" }) psi.ArgumentList.Add(arg);

        var errors = new StringBuilder();
        try
        {
            using var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit(TimeoutMs))
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                throw new ImportException("SolidCraft did not finish rebuilding the design within three minutes.");
            }
            process.WaitForExit();

            if (process.ExitCode != 0 || !File.Exists(output))
            {
                string detail = errors.ToString().Trim();
                if (detail.Length > 800) detail = detail.Substring(detail.Length - 800);
                throw new ImportException(
                    "SolidCraft could not rebuild this design, so nothing was imported. Open it in SolidCraft and check for failing features." +
                    (detail.Length > 0 ? "\n\n" + detail : ""));
            }
        }
        catch (Win32Exception e)
        {
            throw new ImportException("SolidCraft's command-line tool could not be started: " + e.Message, e);
        }
    }
}
