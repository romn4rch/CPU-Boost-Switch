using System.Text.Json;

namespace CPUBoostSwitch;

internal static class InputLimits
{
    internal const int MaxBytes = 1024 * 1024;
    internal const int MaxEntries = 2048;

    internal static string Read(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = file.Length;
        if (length > MaxBytes) throw new InvalidDataException("Размер файла превышает 1 МиБ.");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("File changed during read.");
        using var reader = new StreamReader(new MemoryStream(bytes));
        return reader.ReadToEnd();
    }

    internal static JsonDocument Parse(string json)
    {
        var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        try { Validate(doc.RootElement); return doc; }
        catch { doc.Dispose(); throw; }
    }

    private static void Validate(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() > MaxEntries) throw new InvalidDataException("Too many array elements.");
            foreach (var child in value.EnumerateArray()) Validate(child);
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            var count = 0;
            foreach (var property in value.EnumerateObject())
            {
                if (++count > MaxEntries) throw new InvalidDataException("Too many object members.");
                Validate(property.Value);
            }
        }
    }
}
