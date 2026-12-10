using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WoodFinish.Core;

/// <summary>Shared JSON settings for every file the app writes: indented, camelCase, enums as text.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            // Keep umlauts and "×" readable in the files instead of \u escapes.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static string ToText<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? FromText<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    /// <summary>Reads a JSON file. Returns null when the file does not exist; throws InvalidDataException when it is not valid.</summary>
    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Options);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"'{path}' is not a valid file: {e.Message}", e);
        }
    }

    /// <summary>Writes a JSON file through a temporary file, so a crash cannot leave it half written.</summary>
    public static void Save<T>(string path, T value)
    {
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tmp = full + ".tmp";
        File.WriteAllText(tmp, ToText(value), new UTF8Encoding(false));
        File.Move(tmp, full, true);
    }
}
