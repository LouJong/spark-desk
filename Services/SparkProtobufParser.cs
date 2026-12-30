using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SparkDesk.Services;

/// <summary>
/// Minimal, bounded protobuf-wire parser for the official IM init response.
/// Only conversation identifiers and the spark-related extension map are read.
/// Message histories, previews and unread information are deliberately ignored.
/// </summary>
public static class SparkProtobufParser
{
    private const string SparkDataKey = "a:consecutive_chat_data";

    private readonly record struct ProtoField(int Number, int WireType, ulong Varint, byte[] Bytes)
    {
        public bool IsBytes => WireType == 2;
    }

    public static SparkSnapshot Parse(byte[] responseBody)
    {
        if (responseBody is null || responseBody.Length < 32)
        {
            throw new InvalidDataException("响应过短");
        }

        var outer = ReadFields(responseBody, 0, responseBody.Length);
        var statusFields = outer.Where(f => f.Number == 4 && f.IsBytes).Select(f => DecodeUtf8(f.Bytes)).ToList();
        if (statusFields.Count > 0 && !statusFields.Any(s => string.Equals(s, "OK", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("接口业务状态不是 OK");
        }

        var serverMs = outer.FirstOrDefault(f => f.Number == 10 && f.WireType == 0).Varint;
        var serverTime = serverMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)serverMs).ToOffset(TimeSpan.FromHours(8))
            : DateTimeOffset.Now;
        var serverSeconds = serverTime.ToUnixTimeMilliseconds() / 1000.0;

        var envelope = outer.FirstOrDefault(f => f.Number == 6 && f.IsBytes).Bytes
            ?? throw new InvalidDataException("缺少业务载荷");
        var wrapper = ReadFields(envelope, 0, envelope.Length);
        var payloadField = wrapper.Where(f => f.IsBytes).OrderByDescending(f => f.Bytes.Length).FirstOrDefault();
        if (payloadField.Bytes is null || payloadField.Bytes.Length == 0)
        {
            throw new InvalidDataException("缺少命令载荷");
        }

        var body = ReadFields(payloadField.Bytes, 0, payloadField.Bytes.Length);
        var entries = body.Where(f => f.Number == 1 && f.IsBytes).Select(f => f.Bytes).ToList();
        if (entries.Count == 0)
        {
            throw new InvalidDataException("响应中没有会话");
        }

        var rows = new List<SparkRow>(entries.Count);
        var sparkRows = 0;
        foreach (var entryBytes in entries)
        {
            var entry = ReadFields(entryBytes, 0, entryBytes.Length);
            var infoBytes = entry.FirstOrDefault(f => f.Number == 1 && f.IsBytes).Bytes;
            if (infoBytes is null) continue;
            var info = ReadFields(infoBytes, 0, infoBytes.Length);
            var conversationId = info.FirstOrDefault(f => f.Number == 1 && f.IsBytes).Bytes is { } idBytes
                ? DecodeUtf8(idBytes)
                : "";
            if (string.IsNullOrWhiteSpace(conversationId)) continue;

            var extBytes = info.FirstOrDefault(f => f.Number == 50 && f.IsBytes).Bytes;
            if (extBytes is null) continue;
            var ext = ReadFields(extBytes, 0, extBytes.Length);

            var suggestedName = "";
            var directName = ext.FirstOrDefault(f => f.Number == 5 && f.IsBytes).Bytes;
            if (directName is { Length: > 0 })
            {
                var candidate = DecodeUtf8(directName).Trim();
                if (IsPlausibleName(candidate)) suggestedName = candidate;
            }

            byte[]? sparkJson = null;
            foreach (var mapEntryField in ext.Where(f => f.Number == 11 && f.IsBytes))
            {
                var mapEntry = ReadFields(mapEntryField.Bytes, 0, mapEntryField.Bytes.Length);
                var keyBytes = mapEntry.FirstOrDefault(f => f.Number == 1 && f.IsBytes).Bytes;
                if (keyBytes is null) continue;
                var key = DecodeUtf8(keyBytes);
                if (key != SparkDataKey) continue;
                sparkJson = mapEntry.FirstOrDefault(f => f.Number == 2 && f.IsBytes).Bytes;
                break;
            }

            var row = new SparkRow
            {
                ConversationId = conversationId,
                DisplayName = suggestedName,
                HasSpark = false,
                Tone = "muted",
                StatusText = ""
            };

            if (sparkJson is { Length: > 0 })
            {
                ApplySparkJson(row, sparkJson, serverSeconds);
                sparkRows++;
            }
            rows.Add(row);
        }

        if (rows.Count == 0)
        {
            throw new InvalidDataException("无法解析会话标识");
        }
        if (sparkRows == 0)
        {
            throw new InvalidDataException("响应中未找到火花状态字段");
        }

        return new SparkSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            ServerTime = serverTime,
            Rows = rows
        };
    }

    private static void ApplySparkJson(SparkRow row, byte[] jsonBytes, double serverSeconds)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(jsonBytes);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("火花状态 JSON 无法解析", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("flame_infos", out var segments) || segments.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("缺少 flame_infos");
            }

            JsonElement? active = null;
            foreach (var segment in segments.EnumerateArray())
            {
                if (!segment.TryGetProperty("start", out var startEl) || !segment.TryGetProperty("end", out var endEl)) continue;
                if (!startEl.TryGetInt64(out var start) || !endEl.TryGetInt64(out var end)) continue;
                if (start <= serverSeconds && serverSeconds < end)
                {
                    active = segment;
                    break;
                }
            }
            if (active is null)
            {
                throw new InvalidDataException("当前时间没有生效的火花分段");
            }

            var segmentValue = active.Value;
            var state = GetInt(segmentValue, "state") ?? 0;
            var level = GetString(segmentValue, "level");
            var text = GetString(segmentValue, "text");
            var simplified = GetString(segmentValue, "simplify_text");
            if (string.IsNullOrWhiteSpace(text)) text = string.IsNullOrWhiteSpace(simplified) ? (GetLong(segmentValue, "days")?.ToString(CultureInfo.InvariantCulture) ?? "") : simplified;
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("火花分段没有展示文本");

            var tokens = level.Split('|', StringSplitOptions.RemoveEmptyEntries);
            var color = tokens.Length > 0 ? tokens[0] : "";
            var relation = tokens.Length > 1 ? tokens[1] : "normal";
            var tone = "muted";
            if (state == 1 && color == "normal")
            {
                tone = relation == "couple" ? "heart" : "flame";
            }

            row.HasSpark = true;
            row.State = state;
            row.Level = level;
            row.StatusText = text.Trim();
            row.SimplifiedText = simplified.Trim();
            row.Tone = tone;
            row.Days = GetLong(segmentValue, "days");
            row.RealDays = GetLong(segmentValue, "real_days");
            row.RecoverDays = GetInt(segmentValue, "recover_days");
            row.RecoverNeedDays = GetInt(segmentValue, "recover_need_days");
            row.RecoverDeadlineDays = GetInt(segmentValue, "recover_ddl");
        }
    }

    public static AccountProfile? ParseProfile(byte[] jsonBytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes);
            var user = FindUserObject(doc.RootElement);
            if (user is null) return null;
            var nickname = GetString(user.Value, "nickname").Trim();
            if (nickname.Length == 0) return null;
            var avatar = ExtractAvatarUrl(user.Value);
            GetString(user.Value, "uid"); // UID is intentionally not persisted in the prototype state file.
            return new AccountProfile
            {
                Nickname = nickname,
                UserId = null,
                AvatarUrl = avatar,
                SavedAt = DateTimeOffset.Now
            };
        }
        catch
        {
            return null;
        }
    }

    private static JsonElement? FindUserObject(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object && user.TryGetProperty("nickname", out _)) return user;
        var queue = new Queue<JsonElement>();
        queue.Enqueue(root);
        var visited = 0;
        while (queue.Count > 0 && visited++ < 2500)
        {
            var node = queue.Dequeue();
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("nickname", out var nick) && nick.ValueKind == JsonValueKind.String &&
                    node.TryGetProperty("avatar_thumb", out _))
                {
                    return node;
                }
                foreach (var p in node.EnumerateObject())
                {
                    if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) queue.Enqueue(p.Value);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array) queue.Enqueue(item);
                }
            }
        }
        return null;
    }

    private static string? ExtractAvatarUrl(JsonElement user)
    {
        foreach (var key in new[] { "avatar_thumb", "avatar_medium", "avatar_larger", "avatar_300x300", "avatar" })
        {
            if (!user.TryGetProperty(key, out var avatar) || avatar.ValueKind != JsonValueKind.Object) continue;
            if (!avatar.TryGetProperty("url_list", out var urls) || urls.ValueKind != JsonValueKind.Array) continue;
            foreach (var url in urls.EnumerateArray())
            {
                if (url.ValueKind == JsonValueKind.String && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var parsed) &&
                    parsed.Scheme == Uri.UriSchemeHttps)
                {
                    return parsed.ToString();
                }
            }
        }
        return null;
    }

    private static bool IsPlausibleName(string value)
    {
        if (value.Length is < 1 or > 80) return false;
        foreach (var ch in value)
        {
            if (char.IsControl(ch)) return false;
        }
        return true;
    }

    private static string DecodeUtf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static string GetString(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";
    }

    private static long? GetLong(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var el) && el.TryGetInt64(out var value) ? value : null;
    }

    private static int? GetInt(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var el) && el.TryGetInt32(out var value) ? value : null;
    }

    private static ulong ReadVarint(byte[] data, ref int pos, int end)
    {
        ulong value = 0;
        var shift = 0;
        while (pos < end && shift <= 63)
        {
            var b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
            shift += 7;
        }
        throw new InvalidDataException("varint 越界");
    }

    private static List<ProtoField> ReadFields(byte[] data, int offset, int length)
    {
        var fields = new List<ProtoField>();
        var pos = offset;
        var end = checked(offset + length);
        if (end > data.Length) throw new InvalidDataException("protobuf 切片越界");
        while (pos < end)
        {
            var tag = ReadVarint(data, ref pos, end);
            var number = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (number <= 0) throw new InvalidDataException("protobuf 字段号非法");
            switch (wire)
            {
                case 0:
                    fields.Add(new ProtoField(number, wire, ReadVarint(data, ref pos, end), Array.Empty<byte>()));
                    break;
                case 1:
                    if (pos + 8 > end) throw new InvalidDataException("fixed64 越界");
                    fields.Add(new ProtoField(number, wire, 0, data[pos..(pos + 8)]));
                    pos += 8;
                    break;
                case 2:
                    var len = ReadVarint(data, ref pos, end);
                    if (len > (ulong)(end - pos)) throw new InvalidDataException("length-delimited 越界");
                    var size = (int)len;
                    fields.Add(new ProtoField(number, wire, 0, data[pos..(pos + size)]));
                    pos += size;
                    break;
                case 5:
                    if (pos + 4 > end) throw new InvalidDataException("fixed32 越界");
                    fields.Add(new ProtoField(number, wire, 0, data[pos..(pos + 4)]));
                    pos += 4;
                    break;
                default:
                    throw new InvalidDataException($"不支持的 protobuf wire type {wire}");
            }
        }
        return fields;
    }
}
