using System.Text.Json.Nodes;

namespace AdvisorAccuracyCode;

/// <summary>
/// Reads values out of JSON that this mod did not write itself (SpireAdvisor's replies, files on disk) without
/// throwing on a missing key or an unexpected type.
/// </summary>
internal static class JsonRead
{
    public static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue(out bool b) && b;

    public static bool TryLong(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue v)
        {
            return false;
        }

        // A value parsed from text converts to any number type; one built in code only to its own type.
        if (v.TryGetValue(out long l))
        {
            value = l;
            return true;
        }

        if (v.TryGetValue(out int i))
        {
            value = i;
            return true;
        }

        return false;
    }

    public static bool TryInt(JsonNode? node, out int value)
    {
        value = 0;
        if (!TryLong(node, out long l) || l < int.MinValue || l > int.MaxValue)
        {
            return false;
        }

        value = (int)l;
        return true;
    }

    /// <summary>A finite number.</summary>
    public static bool TryNumber(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue v)
        {
            return false;
        }

        if (v.TryGetValue(out double d))
        {
            value = d;
        }
        else if (v.TryGetValue(out float f))
        {
            value = f;
        }
        else if (TryLong(node, out long l))
        {
            value = l;
        }
        else
        {
            return false;
        }

        return double.IsFinite(value);
    }
}
