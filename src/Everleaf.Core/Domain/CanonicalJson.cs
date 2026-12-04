using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Everleaf.Core.Domain;

/// <summary>正文、元数据和日志共用的确定性 JSON 编码；对象键使用 ordinal 排序。</summary>
public static class CanonicalJson
{
    public static string Serialize<T>(T value) => Serialize(JsonSerializer.SerializeToElement(value));

    public static string Serialize(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        })) Write(writer, value);
        // STJ 仍会转义部分非 BMP 字符。仅还原合法的非 ASCII Unicode 转义，
        // 保留引号、反斜杠和控制字符的 JSON 转义；不手工拼装 JSON 结构。
        var encoded = Encoding.UTF8.GetString(stream.ToArray());
        var result = new StringBuilder(encoded.Length);
        for (var i = 0; i < encoded.Length; i++)
        {
            if (encoded[i] != '\\' || i + 1 >= encoded.Length) { result.Append(encoded[i]); continue; }
            if (encoded[i + 1] == 'u' && i + 5 < encoded.Length)
            {
                var code = Convert.ToInt32(encoded.Substring(i + 2, 4), 16);
                if (code >= 128) { result.Append((char)code); i += 5; continue; }
            }
            result.Append(encoded[i]).Append(encoded[++i]);
        }
        return result.ToString();
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var properties = value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
                if (properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length)
                    throw new ArgumentException("JSON 不允许重复键。");
                foreach (var property in properties)
                {
                    ValidateText(property.Name);
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                var text = value.GetString()!;
                ValidateText(text);
                writer.WriteStringValue(text);
                break;
            case JsonValueKind.Number:
                if (!value.TryGetInt64(out var number)) throw new ArgumentException("v1 JSON 数字必须为整数。");
                writer.WriteNumberValue(number);
                break;
            case JsonValueKind.True: writer.WriteBooleanValue(true); break;
            case JsonValueKind.False: writer.WriteBooleanValue(false); break;
            case JsonValueKind.Null: writer.WriteNullValue(); break;
            default: throw new ArgumentException("不支持的 JSON 值。");
        }
    }

    public static void ValidateText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out var consumed) != OperationStatus.Done)
                throw new ArgumentException("文本包含未配对的 UTF-16 代理项。");
            remaining = remaining[consumed..];
        }
    }
}
