using System.Text;
using EelDitor.Core.Html;

namespace EelDitor.App.Views;

/// <summary>A span of a large Markdown preview which can be rendered independently.</summary>
internal sealed record PreviewSection(HtmlElement Root, int FirstLine, int TableColumns, string Key)
{
    private const int SectionSize = 24;

    internal static int? SourceLine(HtmlElement node) =>
        int.TryParse(node.Attr("data-source-line"), out int line) ? line : null;

    internal static string ContentKey(HtmlElement root, int firstLine, int columns)
    {
        var key = new StringBuilder();
        key.Append(columns).Append('|');
        void Append(HtmlNode node)
        {
            if (node is HtmlText text)
            {
                key.Append('#').Append(text.Text.Length).Append(':').Append(text.Text);
                return;
            }
            var element = (HtmlElement)node;
            key.Append('<').Append(element.Name);
            foreach (var (name, value) in element.Attributes)
            {
                string part = name == "data-source-line" && SourceLine(element) is int line
                    ? (line - firstLine).ToString() : value;
                key.Append(' ').Append(name).Append('=').Append(part.Length).Append(':').Append(part);
            }
            key.Append('>');
            foreach (var child in element.Children) Append(child);
            key.Append("</").Append(element.Name).Append('>');
        }
        foreach (var node in root.Elements) Append(node);
        return key.ToString();
    }

    internal PreviewSection? EditPlainLine(int line, string before, string after)
    {
        var node = Root.Descendants().FirstOrDefault(e => SourceLine(e) == line && e.Name is "p" or "tr");
        static bool Plain(string text) => text.Length > 0 && char.IsLetter(text[0])
            && text.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or ',' or '!' or '?' or '…' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark);
        PreviewSection? Update(HtmlElement element, string oldText, string newText)
        {
            if (!Plain(newText) || element.Children is not [HtmlText existing] || existing.Text != oldText) return null;
            return ReplaceText(existing, newText);
        }

        PreviewSection ReplaceText(HtmlText existing, string newText)
        {
            // A previous render can still be enumerating this tree. Copy only the path to the changed text.
            HtmlNode Replace(HtmlNode candidate)
            {
                if (ReferenceEquals(candidate, existing)) return new HtmlText(newText);
                if (candidate is not HtmlElement parent) return candidate;
                HtmlElement? copy = null;
                for (int i = 0; i < parent.Children.Count; i++)
                {
                    var next = Replace(parent.Children[i]);
                    if (ReferenceEquals(next, parent.Children[i])) continue;
                    if (copy is null)
                    {
                        copy = new HtmlElement(parent.Name) { SourceOffset = parent.SourceOffset };
                        foreach (var (name, value) in parent.Attributes) copy.Attributes.Add(name, value);
                        copy.Children.AddRange(parent.Children);
                    }
                    copy.Children[i] = next;
                }
                return copy ?? parent;
            }
            var root = (HtmlElement)Replace(Root);
            return this with { Root = root, Key = ContentKey(root, FirstLine, TableColumns) };
        }
        if (node is null)
        {
            // A line within a fenced code block has no inline Markdown to reparse.
            if (after.TrimStart().StartsWith("```", StringComparison.Ordinal) || after.TrimStart().StartsWith("~~~", StringComparison.Ordinal))
                return null;
            foreach (var pre in Root.Descendants().Where(e => e.Name == "pre" && SourceLine(e) < line))
            {
                if (pre.Children is not [HtmlElement { Name: "code", Children: [HtmlText contents] }]) continue;
                var lines = contents.Text.Split('\n');
                int index = line - SourceLine(pre)!.Value - 1;
                if (index >= lines.Length - 1 || lines[index] != before) continue;
                lines[index] = after;
                return ReplaceText(contents, string.Join('\n', lines));
            }
            return null;
        }
        if (node.Name == "p") return Update(node, before.TrimEnd(' '), after.TrimEnd(' '));

        var oldRow = EelDitor.Markdown.MarkdownDocument.SplitRow(before, 0, EelDitor.Markdown.MdLineKind.TableBody);
        var newRow = EelDitor.Markdown.MarkdownDocument.SplitRow(after, 0, EelDitor.Markdown.MdLineKind.TableBody);
        var cells = node.Elements.ToArray();
        if (oldRow.Cells.Count != cells.Length || newRow.Cells.Count != cells.Length) return null;
        int changed = -1;
        for (int i = 0; i < cells.Length; i++)
        {
            if (before[oldRow.Cells[i].Start..oldRow.Cells[i].End] == after[newRow.Cells[i].Start..newRow.Cells[i].End]) continue;
            if (changed >= 0) return null;
            changed = i;
        }
        return changed < 0 ? null : Update(cells[changed],
            before[oldRow.Cells[changed].Start..oldRow.Cells[changed].End].Trim(),
            after[newRow.Cells[changed].Start..newRow.Cells[changed].End].Trim());
    }

    internal static IReadOnlyList<PreviewSection> SplitMarkdown(HtmlElement root)
    {
        var blocks = root.Elements.ToArray();
        static HtmlElement[] TableRows(HtmlElement table) => table.Elements
            .SelectMany(section => section.Name is "thead" or "tbody" or "tfoot" ? section.Elements : [section])
            .Where(row => row.Name == "tr").ToArray();

        var result = new List<PreviewSection>();
        var pending = new List<HtmlElement>();
        void AddSection(IEnumerable<HtmlElement> nodes, int columns = 0)
        {
            var section = new HtmlElement("#document");
            section.Children.AddRange(nodes);
            int firstLine = section.Descendants().Select(SourceLine).FirstOrDefault(line => line.HasValue)
                ?? (result.Count == 0 ? 1 : result[^1].FirstLine + 1);
            result.Add(new(section, firstLine, columns, ContentKey(section, firstLine, columns)));
        }

        foreach (var block in blocks)
        {
            if (block.Name == "table" && TableRows(block) is { Length: > SectionSize * 2 } rows)
            {
                if (pending.Count > 0) { AddSection(pending); pending.Clear(); }
                int columns = rows[0].Elements.Count();
                foreach (var batch in rows.Chunk(SectionSize))
                {
                    var table = new HtmlElement("table");
                    table.Children.AddRange(batch);
                    AddSection([table], columns);
                }
            }
            else
            {
                pending.Add(block);
                if (pending.Count == SectionSize) { AddSection(pending); pending.Clear(); }
            }
        }
        if (pending.Count > 0) AddSection(pending);
        return result;
    }
}
