using System;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Godot;
using WoodFinish.Model;

namespace WoodFinish.Core;

/// <summary>
/// Loads and saves the settings file in %APPDATA%\WoodFinish and guards the Claude API key.
/// The key is encrypted with Windows DPAPI for the current Windows user before it touches the disk,
/// and it is never written anywhere inside the source repo.
/// </summary>
public static class SettingsStore
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WoodFinish.ClaudeApiKey.v1");

    public static AppSettings Load()
    {
        try
        {
            return Json.Load<AppSettings>(AppPaths.SettingsFile) ?? new AppSettings();
        }
        catch (Exception e)
        {
            GD.PushWarning($"Settings could not be read, using defaults: {e.Message}");
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings) => Json.Save(AppPaths.SettingsFile, settings);

    /// <summary>The API key stored in the settings, or null when none is stored or it cannot be decrypted.</summary>
    public static string? GetApiKey(AppSettings settings)
    {
        string stored = settings.EncryptedApiKey ?? "";
        if (stored.Length == 0) return null;
        try
        {
            if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
                return OperatingSystem.IsWindows() ? Unprotect(stored.Substring(DpapiPrefix.Length)) : null;
            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored.Substring(PlainPrefix.Length)));
        }
        catch (Exception)
        {
            // Settings copied from another Windows account cannot be decrypted: treat as "no key".
        }
        return null;
    }

    /// <summary>
    /// Puts the key into the settings object (encrypted) or clears it for null/empty.
    /// The caller saves the settings afterwards.
    /// </summary>
    public static void SetApiKey(AppSettings settings, string? key)
    {
        key = key?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            settings.EncryptedApiKey = "";
            return;
        }
        // DPAPI exists only on Windows. Elsewhere the key is merely encoded, still outside the repo.
        settings.EncryptedApiKey = OperatingSystem.IsWindows()
            ? DpapiPrefix + Protect(key)
            : PlainPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(key));
    }

    /// <summary>The ANTHROPIC_API_KEY environment variable, or null when it is not set.</summary>
    public static string? EnvironmentApiKey
    {
        get
        {
            string? value = System.Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }

    /// <summary>The key to use: the stored one, else the environment variable, else null.</summary>
    public static string? ResolveApiKey(AppSettings settings) => GetApiKey(settings) ?? EnvironmentApiKey;

    [SupportedOSPlatform("windows")]
    private static string Protect(string key) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));

    [SupportedOSPlatform("windows")]
    private static string Unprotect(string base64) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(base64), Entropy, DataProtectionScope.CurrentUser));
}
