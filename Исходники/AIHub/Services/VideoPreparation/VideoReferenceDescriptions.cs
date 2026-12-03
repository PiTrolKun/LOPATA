using System.Text.RegularExpressions;

namespace AIHub.Services.VideoPreparation;

internal sealed record VideoReferenceDescription(string ImageId, string Name, string Text);

internal static class VideoReferenceDescriptions
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Whitespace = new(@"\s+");
    private static string Key(string value) => Whitespace.Replace(value.Trim(), " ");

    internal static int[][] Find(IReadOnlyList<VideoReferenceDescription> entries) => entries
        .Select((entry, index) => (entry.ImageId, Key: Key(entry.Text), Index: index))
        .Where(entry => entry.Key.Length != 0)
        .GroupBy(entry => entry.Key, Comparer)
        .Where(group => group.Select(entry => entry.ImageId).Distinct(StringComparer.Ordinal).Skip(1).Any())
        .Select(group => group.Select(entry => entry.Index).ToArray()).ToArray();

    internal static VideoReferenceDescription[] Split(IReadOnlyList<VideoReferenceDescription> entries,
        Func<int, string> variant)
    {
        var result = entries.ToArray();
        var occupied = entries.Select(entry => Key(entry.Text)).ToHashSet(Comparer);
        var labels = new Dictionary<(int Group, string ImageId), string>();
        var number = 1;
        foreach (var (index, group) in Find(entries).SelectMany((indices, group) =>
                     indices.Select(index => (index, group))).OrderBy(entry => entry.index))
        {
            var entry = entries[index];
            var original = entry.Text.TrimEnd();
            if (!labels.TryGetValue((group, entry.ImageId), out var label))
            {
                do { label = " · " + variant(number++); } while (!occupied.Add(Key(original + label)));
                labels.Add((group, entry.ImageId), label);
            }
            result[index] = entry with { Text = original + label };
        }
        return result;
    }
}
