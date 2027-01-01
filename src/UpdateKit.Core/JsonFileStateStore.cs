using System.Text;
using System.Text.Json;

namespace UpdateKit;

/// <summary>JSON state file in the app settings directory. Each write is a temp file moved over the target.</summary>
public sealed class JsonFileStateStore : IUpdateStateStore
{
    public const string FileName = "updatekit-state.json";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly object _gate = new();

    public JsonFileStateStore(string settingsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        Directory.CreateDirectory(settingsDirectory);
        _path = Path.Combine(settingsDirectory, FileName);
    }

    public string FilePath => _path;

    public string? Read(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            var map = Load();
            return map.TryGetValue(key, out var value) ? value : null;
        }
    }

    public void Write(string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            var map = Load();
            if (value is null)
            {
                map.Remove(key);
            }
            else
            {
                map[key] = value;
            }

            var directory = Path.GetDirectoryName(_path)!;
            var temporary = Path.Combine(directory, FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, Serialize(map), Utf8);
                File.Move(temporary, _path, overwrite: true);
            }
            catch
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                    // The original file is unchanged when the replace did not finish.
                }

                throw;
            }
        }
    }

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(_path))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_path, Utf8));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    map[property.Name] = property.Value.GetString() ?? "";
                }
            }

            return map;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static string Serialize(Dictionary<string, string> map)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        var first = true;
        foreach (var pair in map.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            builder.Append('"');
            AppendEscaped(builder, pair.Key);
            builder.Append("\":\"");
            AppendEscaped(builder, pair.Value);
            builder.Append('"');
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static void AppendEscaped(StringBuilder builder, string value)
    {
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (char.IsControl(character))
                    {
                        builder.Append("\\u");
                        builder.Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }
    }
}
