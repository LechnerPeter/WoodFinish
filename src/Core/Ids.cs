using System;
using System.Globalization;

namespace WoodFinish.Core;

public static class Ids
{
    /// <summary>New unique id such as "t3f9a1c2e" for the given prefix.</summary>
    public static string New(string prefix) => prefix + Guid.NewGuid().ToString("N").Substring(0, 8);

    /// <summary>Current time as ISO 8601 UTC, e.g. "2026-12-10T21:15:00Z".</summary>
    public static string NowUtc() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Today's local date as "yyyy-MM-dd".</summary>
    public static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Hash of a text that is the same on every run (string.GetHashCode is not).
    /// Used to give every board its own stable wood figure.
    /// </summary>
    public static uint StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text ?? "")
        {
            hash ^= c;
            hash *= 16777619;
        }
        return hash;
    }
}
