namespace OpenBoard.Core;

/// A new Claude Code session for a work item, opened in the Claude desktop app through its
/// `claude://code/new` link. The link fills in the prompt and the folder; the person confirms the
/// folder there and sends the prompt. The session reads, claims, and finishes the item with the
/// openboard command, so it needs no MCP server and no command-line sign-in.
public static class ClaudeSession
{
    /// The name the session claims the item under.
    public const string Agent = "claude";

    /// Windows cuts longer links short in places, so a link over this gives up title, never instructions.
    public const int MaxLinkLength = 2000;

    /// What the session is asked to do. The notes stay out of it: the session reads them, with the
    /// links, attachments, and history, through `show`.
    public static string Prompt(string identifier, string title, string executablePath, string? storePath = null)
    {
        var hasStore = !string.IsNullOrWhiteSpace(storePath);
        var command = $"\"{executablePath}\"" + (hasStore ? $" --store \"{storePath}\"" : "");
        return string.Join("\n",
            "Work on OpenBoard work item " + (title.Length == 0 ? identifier : $"{identifier}: {title}"),
            "",
            "OpenBoard is my local task board. Read and update the item with its command (no MCP server needed):",
            $"{command} show {identifier}",
            "",
            $"1. Claim it before you start: claim {identifier} --agent {Agent} (keep the claim key it prints)",
            "2. Do the work.",
            $"3. Add what you did: edit {identifier} --append-notes \"…\"",
            $"4. When it is finished: done {identifier}",
            "",
            "Run the command with help for the full guide." + (hasStore ? " Keep --store on every call." : ""));
    }

    /// The link itself. Without a folder the desktop app asks where to work.
    public static string Link(string prompt, string? folder = null)
    {
        var link = "claude://code/new?q=" + Uri.EscapeDataString(prompt);
        return string.IsNullOrWhiteSpace(folder) ? link : link + "&folder=" + Uri.EscapeDataString(folder.Trim());
    }

    /// The link for one work item, with its title shortened until the link fits `MaxLinkLength`.
    public static string For(string identifier, string title, string executablePath, string? folder, string? storePath = null)
    {
        var shown = string.Join(" ", title.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        while (true)
        {
            var link = Link(Prompt(identifier, shown, executablePath, storePath), folder);
            if (link.Length <= MaxLinkLength || shown.Length == 0) return link;
            shown = Shorten(shown);
        }
    }

    /// A quarter shorter, ending in an ellipsis, and never half of a surrogate pair.
    private static string Shorten(string text)
    {
        var body = text.TrimEnd('…');
        var length = Math.Min(body.Length * 3 / 4, body.Length - 1);
        if (length > 0 && char.IsHighSurrogate(body[length - 1])) length--;
        var kept = length <= 0 ? "" : body[..length].TrimEnd();
        return kept.Length == 0 ? "" : kept + "…";
    }
}
