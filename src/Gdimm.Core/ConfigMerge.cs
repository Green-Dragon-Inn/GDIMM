using System.Text.Json.Nodes;

namespace Gdimm.Core;

/// <summary>
/// The window and the command line can be open at the same time and both change config.json. Each knows the file as it was
/// when it last read or wrote it, so what it changed itself can be told from what the other one changed, and both are kept.
/// It knows nothing of what the keys mean. Where both changed the very same thing, the one that saves last has it.
/// </summary>
static class ConfigMerge
{
    /// <summary>Puts what differs between <paramref name="known"/> and <paramref name="mine"/> into <paramref name="theirs"/>.</summary>
    public static void Into(JsonObject theirs, JsonObject known, JsonObject mine)
    {
        foreach (var key in known.Select(p => p.Key).Union(mine.Select(p => p.Key)).ToList())
        {
            var (before, now) = (known[key], mine[key]);
            if (known.ContainsKey(key) == mine.ContainsKey(key) && JsonNode.DeepEquals(before, now)) continue;
            if (!mine.ContainsKey(key)) theirs.Remove(key);
            else if (now is JsonObject changed && theirs[key] is JsonObject other) Into(other, before as JsonObject ?? [], changed);
            else if (now is JsonArray list && theirs[key] is JsonArray otherList) theirs[key] = Lists(otherList, before as JsonArray ?? [], list);
            else theirs[key] = now?.DeepClone();
        }
    }

    /// <summary>My list in my order, without what they took out of it and with what they added at its end.</summary>
    static JsonArray Lists(JsonArray theirs, JsonArray known, JsonArray mine)
    {
        static List<string> Texts(JsonArray list) => [.. list.Select(n => n?.ToJsonString() ?? "null")];
        var (t, k, m) = (Texts(theirs), Texts(known), Texts(mine));
        return new JsonArray([.. m.Where(x => t.Contains(x) || !k.Contains(x)).Concat(t.Where(x => !k.Contains(x) && !m.Contains(x))).Select(x => JsonNode.Parse(x))]);
    }
}
