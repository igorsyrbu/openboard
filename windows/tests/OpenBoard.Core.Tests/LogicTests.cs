using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class MarkdownTests
{
    private static string Shown(string text, MdResult result)
    {
        var hidden = new bool[text.Length];
        foreach (var span in result.Spans.Where(span => span.Style.HasFlag(MdStyle.Hidden)))
        {
            for (var i = span.Start; i < span.Start + span.Length; i++) hidden[i] = true;
        }
        return new string(text.Where((_, index) => !hidden[index]).ToArray());
    }

    [Fact]
    public void HidesMarkersAwayFromTheCaret()
    {
        const string text = "# Title\n**bold** and _it_ and `code` and [link](https://example.com)";
        var unfocused = MarkdownStyler.Style(text, null);
        Assert.Equal("Title\nbold and it and code and link", Shown(text, unfocused));
        Assert.Equal(1, unfocused.Lines[0].HeadingLevel);
        Assert.Contains(unfocused.Spans, span => span.Link == "https://example.com");
        Assert.Contains(unfocused.Spans, span => span.Style.HasFlag(MdStyle.Bold) && text.Substring(span.Start, span.Length) == "bold");

        var editingFirstLine = MarkdownStyler.Style(text, 2);
        Assert.StartsWith("# Title\n", Shown(text, editingFirstLine));
    }

    [Fact]
    public void ListsBecomeSymbols()
    {
        const string text = "- [x] Done\n- [ ] Open\n- Item\n1. One\n> Quote\n---";
        var result = MarkdownStyler.Style(text, null);
        Assert.Equal(MdSymbol.Checked, result.Lines[0].Symbol);
        Assert.Equal(MdSymbol.Unchecked, result.Lines[1].Symbol);
        Assert.Equal(MdSymbol.Bullet, result.Lines[2].Symbol);
        Assert.Equal(MdSymbol.None, result.Lines[3].Symbol);
        Assert.True(result.Lines[4].IsQuote);
        Assert.True(result.Lines[5].IsRule);
        Assert.Contains(result.Spans, span => span.Style.HasFlag(MdStyle.Strike) && text.Substring(span.Start, span.Length) == "Done");
        var toggled = MarkdownStyler.ToggleCheck(text, result.Lines[1].Start, result.Lines[1].CheckIndex);
        Assert.StartsWith("- [x] Done\n- [x] Open", toggled);
    }

    [Fact]
    public void FencedCodeIsOneBlockWithColors()
    {
        var result = MarkdownStyler.Style(SeedData.AboutNotes, null);
        var block = result.Lines.Where(line => line.CodeBlock == 1).ToList();
        Assert.Equal(6, block.Count);
        Assert.Equal("yaml", block[0].Language);
        Assert.StartsWith("name: Release", result.CodeBlocks[1]);
        var keyLine = block[1];
        Assert.Contains(result.Spans, span => span.Color == MdColor.Teal && span.Start == keyLine.Start);
        Assert.Contains(result.Spans, span => span.Color == MdColor.Secondary && SeedData.AboutNotes.Substring(span.Start, span.Length) == "# every version tag");
    }

    [Fact]
    public void HighlighterKnowsKeywordsStringsAndComments()
    {
        var colors = SyntaxHighlighter.Colors("let x = \"a // b\" // note", "rust");
        Assert.Contains(colors, run => run.Offset == 0 && run.Color == MdColor.Pink);
        Assert.Contains(colors, run => run.Color == MdColor.Red && run.Length == 8);
        Assert.Contains(colors, run => run.Color == MdColor.Secondary && run.Offset == 17);
        Assert.Contains(SyntaxHighlighter.Colors("SELECT * from t", "sql"), run => run.Offset == 0 && run.Color == MdColor.Pink);
        Assert.Contains(SyntaxHighlighter.Colors("<div class=\"a\">", "html"), run => run.Color == MdColor.Orange);
    }

    [Fact]
    public void WrapsTheSelection()
    {
        var (text, start, length) = MarkdownStyler.Wrap("make bold", 5, 4, "**");
        Assert.Equal("make **bold**", text);
        Assert.Equal((7, 4), (start, length));
    }
}

public class BasicsTests
{
    [Fact]
    public void DayLabels()
    {
        try
        {
            Day.Now = () => new DateTime(2026, 6, 15, 10, 0, 0);
            Assert.Equal("Today", Day.Label("2026-06-15"));
            Assert.Equal("Tomorrow", Day.Label("2026-06-16"));
            Assert.Equal("Yesterday", Day.Label("2026-06-14"));
            Assert.True(Day.IsOverdue("2026-06-01"));
            Assert.Equal("2 work items", Day.Counted(2, "work item"));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void SettingsKeepMacRawValues()
    {
        var folder = Path.Combine(Path.GetTempPath(), "openboard-settings-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "settings.json");
        try
        {
            var settings = AppSettings.Load(path);
            Assert.Equal(WorkLayout.Kanban, settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
            settings.Set(SettingKey.LaunchPage, LaunchPage.LastProject);
            settings.Set(SettingKey.SidebarWidth, 280.0);
            Assert.Contains("\"lastProject\"", File.ReadAllText(path));
            var again = AppSettings.Load(path);
            Assert.Equal(280, again.Double(SettingKey.SidebarWidth));
            var test = AppSettings.ForTest(path, "workLayout=list,confirmDeletes=false,sidebarWidth=300");
            Assert.Equal(WorkLayout.List, test.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
            Assert.False(test.Bool(SettingKey.ConfirmDeletes));
            Assert.Equal(300, test.Double(SettingKey.SidebarWidth));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void IconsMapToFluentGlyphs()
    {
        Assert.Equal(ProjectIcons.Glyph("globe"), ProjectIcons.Glyph("globe.fill"));
        Assert.Equal(ProjectIcons.FolderGlyph, ProjectIcons.Glyph("no.such.symbol"));
        Assert.All(ProjectIcons.All, icon => Assert.NotEqual("", ProjectIcons.Glyph(icon)));
        Assert.True(ProjectIcons.IsEmoji("🚀"));
        Assert.False(ProjectIcons.IsEmoji("star.fill"));
        Assert.Contains("🚀", EmojiCatalog.Search("rocket"));
        Assert.Equal(8, EmojiCatalog.Categories.Count);
    }

    [Fact]
    public void ThemesBlend()
    {
        var project = new Project { Color = "blue", ThemeColors = new() { "#6E5BF0", "#C45BD8" }, ThemeIntensity = 50 };
        var theme = SpaceTheme.Of(project);
        Assert.True(theme.Stops.Length >= 2);
        Assert.Equal("#000000", Hsb.Mix("#000000", "#FFFFFF", 0).ToUpperInvariant());
    }
}

public class AppIconTests
{
    private static string Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "windows", "src"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("repository root");
    }

    [Fact]
    public void TheExecutableIconIsTheDefaultDrawnIcon()
    {
        var committed = File.ReadAllBytes(Path.Combine(Repository(), "windows", "src", "OpenBoard.App", "Assets", "OpenBoard.ico"));
        Assert.Equal(AppIconArt.Ico(AppIconStyle.Columns, AppIconLook.Light), committed);
    }

    [Fact]
    public void EveryStyleDrawsInBothLooks()
    {
        foreach (var style in Enum.GetValues<AppIconStyle>())
        {
            var light = AppIconArt.Render(style, AppIconLook.Light, 64);
            var dark = AppIconArt.Render(style, AppIconLook.Dark, 64);
            Assert.Equal(64 * 64 * 4, light.Length);
            Assert.NotEqual(light, dark);
            // Some pixels are opaque, and the corners stay clear for the rounded tile.
            Assert.Contains(light.Where((_, index) => index % 4 == 3), alpha => alpha == 255);
            Assert.Equal(0, light[3]);
        }
    }
}
