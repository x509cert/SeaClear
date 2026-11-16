using System.IO;
using System.Text.RegularExpressions;

namespace DiveClear.App;

internal static class LlmPromptTemplate
{
    internal static string FilePath => Path.Combine(AppContext.BaseDirectory, "LlmPrompt.md");

    internal static PromptDocument Load(string path, IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, IReadOnlyList<PromptBlock>> sections, bool video)
    {
        string template = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(template))
            throw new InvalidDataException($"The AI prompt template is empty: {path}");
        var lines = new List<string>();
        bool? videoSection = null;
        foreach (string line in template.ReplaceLineEndings("\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed is "{{#video}}" or "{{#photo}}")
            {
                if (videoSection is not null)
                    throw new InvalidDataException("AI prompt template conditions cannot be nested.");
                videoSection = trimmed == "{{#video}}";
            }
            else if (trimmed is "{{/video}}" or "{{/photo}}")
            {
                if (videoSection is null || videoSection != (trimmed == "{{/video}}"))
                    throw new InvalidDataException($"Mismatched AI prompt template condition: {trimmed}");
                videoSection = null;
            }
            else if (videoSection is null || videoSection == video)
                lines.Add(line);
        }
        if (videoSection is not null)
            throw new InvalidDataException("Unclosed AI prompt template condition.");

        var blocks = new List<PromptBlock>();
        for (int i = 0; i < lines.Count;)
        {
            string line = lines[i++].Trim();
            if (line.Length == 0)
                continue;
            if (sections.TryGetValue(line, out var section))
            {
                blocks.AddRange(section);
                continue;
            }
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var code = new List<string>();
                while (i < lines.Count && lines[i].Trim() != "```")
                    code.Add(lines[i++]);
                if (i == lines.Count)
                    throw new InvalidDataException("Unclosed code fence in the AI prompt template.");
                i++;
                blocks.Add(new PromptCode(Expand(string.Join("\n", code))));
                continue;
            }
            int level = line.TakeWhile(c => c == '#').Count();
            if (level is >= 1 and <= 6 && line.Length > level && line[level] == ' ')
            {
                blocks.Add(new PromptHeading(level, Expand(line[(level + 1)..])));
                continue;
            }
            var item = ListItem(line);
            if (item is not null)
            {
                var items = new List<string> { Expand(item.Value.Text) };
                while (i < lines.Count && ListItem(lines[i].Trim()) is { } next && next.Numbered == item.Value.Numbered)
                {
                    items.Add(Expand(next.Text));
                    i++;
                }
                blocks.Add(new PromptList(items, item.Value.Numbered));
                continue;
            }
            var paragraph = new List<string> { line };
            while (i < lines.Count && lines[i].Trim() is { Length: > 0 } next
                && !next.StartsWith('#') && !next.StartsWith("```", StringComparison.Ordinal)
                && ListItem(next) is null && !sections.ContainsKey(next))
            {
                paragraph.Add(next);
                i++;
            }
            blocks.Add(new PromptParagraph(Expand(string.Join(" ", paragraph))));
        }
        return new(blocks);

        string Expand(string text) => Regex.Replace(text, @"\{\{([^{}\r\n]+)\}\}", match =>
            values.TryGetValue(match.Groups[1].Value, out string? value) ? value
                : throw new InvalidDataException($"Unknown or misplaced AI prompt placeholder: {match.Value}"));
    }

    private static (string Text, bool Numbered)? ListItem(string line)
    {
        if (line.StartsWith("- ", StringComparison.Ordinal))
            return (line[2..], false);
        int digits = line.TakeWhile(char.IsAsciiDigit).Count();
        return digits > 0 && line.AsSpan(digits).StartsWith(". ", StringComparison.Ordinal)
            ? (line[(digits + 2)..], true) : null;
    }
}
