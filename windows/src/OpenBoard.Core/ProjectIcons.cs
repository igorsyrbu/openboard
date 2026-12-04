using System.Globalization;
using System.Text;

namespace OpenBoard.Core;

/// <summary>
/// Project icons. The data stores what the macOS app stores (an SF Symbol name, an emoji, or nothing), so
/// a store moves between the two apps unchanged. Windows draws a symbol name with the Segoe Fluent Icons
/// glyph that means the same thing; a name it doesn't know (older outline names) draws as its filled
/// sibling, else a folder.
/// </summary>
public static class ProjectIcons
{
    /// <summary>The Icon tab of the icon picker, in the macOS app's order.</summary>
    public static readonly string[] All =
    {
        "star.fill", "bookmark.fill", "heart.fill", "flag.fill", "bolt.fill", "triangle.fill", "asterisk", "bell.fill",
        "lightbulb.fill", "square.on.circle.fill", "square.grid.2x2.fill", "circle.grid.3x3.fill",
        "square.stack.3d.up.fill", "cylinder.split.1x2.fill", "tray.fill", "square.on.square.fill",
        "folder.fill", "tray.full.fill", "calendar", "envelope.fill", "checkmark.square.fill", "doc.fill", "book.fill",
        "ellipsis.bubble.fill", "person.2.fill", "apple.terminal.fill", "wrench.and.screwdriver.fill", "square.fill",
        "oval.fill", "circle.fill", "moon.fill", "sun.max.fill", "globe.americas.fill", "leaf.fill", "cloud.fill",
        "pawprint.fill", "basket.fill", "gift.fill", "bed.double.fill", "fork.knife", "dumbbell.fill", "airplane",
        "music.note", "paintpalette.fill", "video.fill", "bandage.fill", "chevron.left.forwardslash.chevron.right",
        "baseball.fill", "house.fill", "briefcase.fill", "cart.fill", "camera.fill", "gamecontroller.fill",
        "graduationcap.fill", "sparkles", "chart.bar.fill", "paintbrush.fill", "building.2.fill", "car.fill",
        "figure.run", "brain.head.profile", "flame.fill", "tag.fill", "key.fill", "lock.fill", "mappin",
        "cup.and.saucer.fill", "scissors", "wand.and.stars", "puzzlepiece.fill", "trophy.fill", "target", "hammer.fill",
        "globe", "laptopcomputer", "iphone", "headphones", "film.fill", "photo.fill", "newspaper.fill",
        "cross.case.fill", "stethoscope", "pills.fill", "dollarsign.circle.fill", "creditcard.fill", "banknote.fill",
        "chart.pie.fill", "link", "server.rack", "cpu.fill", "antenna.radiowaves.left.and.right", "network",
        "shield.fill", "eye.fill", "hand.raised.fill", "atom", "flask.fill", "tree.fill", "mountain.2.fill", "snowflake",
        "drop.fill", "bicycle", "sailboat.fill", "tram.fill", "shippingbox.fill", "list.bullet.clipboard.fill",
        "pencil", "note.text", "bubble.left.and.bubble.right.fill", "phone.fill", "face.smiling.inverse",
    };

    public const string DefaultIcon = "folder";
    public const string FolderGlyph = "";

    // Segoe Fluent Icons code points (https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font).
    private static readonly Dictionary<string, string> Glyphs = new()
    {
        ["star"] = "", ["bookmark"] = "", ["heart"] = "", ["flag"] = "", ["bolt"] = "",
        ["triangle"] = "", ["asterisk"] = "", ["bell"] = "", ["lightbulb"] = "",
        ["square.on.circle"] = "", ["square.grid.2x2"] = "", ["circle.grid.3x3"] = "",
        ["square.stack.3d.up"] = "", ["cylinder.split.1x2"] = "", ["tray"] = "",
        ["square.on.square"] = "", ["folder"] = FolderGlyph, ["tray.full"] = "", ["calendar"] = "",
        ["envelope"] = "", ["checkmark.square"] = "", ["doc"] = "", ["book"] = "",
        ["ellipsis.bubble"] = "", ["person.2"] = "", ["apple.terminal"] = "",
        ["wrench.and.screwdriver"] = "", ["square"] = "", ["oval"] = "", ["circle"] = "",
        ["moon"] = "", ["sun.max"] = "", ["globe.americas"] = "", ["leaf"] = "",
        ["cloud"] = "", ["pawprint"] = "", ["basket"] = "", ["gift"] = "", ["bed.double"] = "",
        ["fork.knife"] = "", ["dumbbell"] = "", ["airplane"] = "", ["music.note"] = "",
        ["paintpalette"] = "", ["video"] = "", ["bandage"] = "",
        ["chevron.left.forwardslash.chevron.right"] = "", ["baseball"] = "", ["house"] = "",
        ["briefcase"] = "", ["cart"] = "", ["camera"] = "", ["gamecontroller"] = "",
        ["graduationcap"] = "", ["sparkles"] = "", ["chart.bar"] = "", ["paintbrush"] = "",
        ["building.2"] = "", ["car"] = "", ["figure.run"] = "", ["brain.head.profile"] = "",
        ["flame"] = "", ["tag"] = "", ["key"] = "", ["lock"] = "", ["mappin"] = "",
        ["cup.and.saucer"] = "", ["scissors"] = "", ["wand.and.stars"] = "", ["puzzlepiece"] = "",
        ["trophy"] = "", ["target"] = "", ["hammer"] = "", ["globe"] = "",
        ["laptopcomputer"] = "", ["iphone"] = "", ["headphones"] = "", ["film"] = "",
        ["photo"] = "", ["newspaper"] = "", ["cross.case"] = "", ["stethoscope"] = "",
        ["pills"] = "", ["dollarsign.circle"] = "", ["creditcard"] = "", ["banknote"] = "",
        ["chart.pie"] = "", ["link"] = "", ["server.rack"] = "", ["cpu"] = "",
        ["antenna.radiowaves.left.and.right"] = "", ["network"] = "", ["shield"] = "",
        ["eye"] = "", ["hand.raised"] = "", ["atom"] = "", ["flask"] = "", ["tree"] = "",
        ["mountain.2"] = "", ["snowflake"] = "", ["drop"] = "", ["bicycle"] = "",
        ["sailboat"] = "", ["tram"] = "", ["shippingbox"] = "", ["list.bullet.clipboard"] = "",
        ["pencil"] = "", ["note.text"] = "", ["bubble.left.and.bubble.right"] = "", ["phone"] = "",
        ["face.smiling.inverse"] = "", ["face.smiling"] = "",
    };

    /// <summary>The Segoe Fluent Icons glyph for a stored symbol name.</summary>
    public static string Glyph(string icon)
    {
        if (string.IsNullOrEmpty(icon)) return FolderGlyph;
        var name = icon;
        foreach (var suffix in new[] { ".fill", ".inverse", ".circle" })
        {
            if (Glyphs.TryGetValue(name, out var glyph)) return glyph;
            if (name.EndsWith(suffix, StringComparison.Ordinal)) name = name[..^suffix.Length];
        }
        return Glyphs.TryGetValue(name, out var found) ? found : FolderGlyph;
    }

    /// <summary>A project icon is a symbol name or a single emoji. Symbol names are plain ASCII.</summary>
    public static bool IsEmoji(string icon)
    {
        if (string.IsNullOrEmpty(icon)) return false;
        var rune = icon.EnumerateRunes().First();
        return rune.Value > 0x7F && (EmojiCatalog.IsEmoji(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.OtherSymbol);
    }
}
