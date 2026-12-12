using System.Text.RegularExpressions;

namespace AloneVpn.Ipc;

public enum NoteKind
{
    Paragraph,
    Heading,
    Bullet,
}

/// <summary>One line of a release's description, ready to be shown as plain text.</summary>
public sealed record NoteLine(NoteKind Kind, string Text);

/// <summary>
/// What a release says about itself, split into what changed for the person
/// using the program and what, if anything, has to be done on the VPN server
/// before or after updating.
/// </summary>
public sealed partial record ReleaseNotes(string Version, IReadOnlyList<NoteLine> Changes, IReadOnlyList<NoteLine> ServerSteps)
{
    public bool NeedsServerChange => ServerSteps.Count > 0;

    /// <summary>
    /// Reads the Markdown text of a release. The convention the project's
    /// releases follow: everything under a heading that starts with "Sunucu"
    /// (or "Server") describes work on the VPN server; a release without such
    /// a heading needs none. The text comes from the network, so it is only
    /// ever turned into plain lines: nothing in it is followed or run.
    /// </summary>
    public static ReleaseNotes Parse(string version, string? markdown)
    {
        var changes = new List<NoteLine>();
        var server = new List<NoteLine>();
        var target = changes;

        var text = markdown ?? "";
        if (text.Length > MaxCharacters)
            text = text[..MaxCharacters];

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.All(c => c is '-' or '=' or '*' or '_'))
                continue; // blank lines and rules

            if (line.StartsWith('#'))
            {
                var title = Inline(line.TrimStart('#'));
                if (title.Length == 0)
                    continue;
                if (IsServerHeading(title))
                {
                    target = server; // the window gives this part its own title
                    continue;
                }

                target = changes;
                Add(target, NoteKind.Heading, title);
                continue;
            }

            if ((line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)
                                                                  || line.StartsWith("+ ", StringComparison.Ordinal))
                && Inline(line[2..]) is { Length: > 0 } item)
            {
                Add(target, NoteKind.Bullet, item);
                continue;
            }

            if (Inline(line) is { Length: > 0 } paragraph)
                Add(target, NoteKind.Paragraph, paragraph);
        }

        return new ReleaseNotes(version, changes, server);
    }

    private const int MaxCharacters = 8000;
    private const int MaxLines = 80;
    private const int MaxLineLength = 600;

    private static void Add(List<NoteLine> lines, NoteKind kind, string text)
    {
        if (lines.Count >= MaxLines)
            return;
        lines.Add(new NoteLine(kind, text.Length > MaxLineLength ? text[..MaxLineLength] + "…" : text));
    }

    private static bool IsServerHeading(string title) =>
        title.StartsWith("Sunucu", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("Server", StringComparison.OrdinalIgnoreCase);

    /// <summary>Drops the Markdown that would only show as stray characters: emphasis marks, code ticks, link targets.</summary>
    private static string Inline(string text)
    {
        text = Links().Replace(text, "$1");
        text = text.Replace("**", "").Replace("__", "").Replace("`", "");
        return text.Trim();
    }

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Links();
}
