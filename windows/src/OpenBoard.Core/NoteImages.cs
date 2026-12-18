using System.Text.RegularExpressions;

namespace OpenBoard.Core;

public static partial class NoteImages
{
    public static readonly string[] SupportedExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"];

    public static string AttachmentsDir(string storePath)
    {
        var folder = Path.GetDirectoryName(storePath);
        return Path.Combine(string.IsNullOrEmpty(folder) ? "." : folder, "attachments");
    }

    public static string SaveLocalCopy(string storePath, string sourceFile)
    {
        var ext = Path.GetExtension(sourceFile).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext)) throw new ArgumentException("Unsupported image format.", nameof(sourceFile));
        var dir = AttachmentsDir(storePath);
        Directory.CreateDirectory(dir);
        var fileName = $"{Guid.NewGuid():N}{ext}";
        var destination = Path.Combine(dir, fileName);
        File.Copy(sourceFile, destination, overwrite: false);
        return $"attachments/{fileName}";
    }

    /// <summary>
    /// Extracts only local attachment image paths under the store's attachments directory.
    /// Remote URLs (http/https) and path traversal segments are strictly ignored.
    /// </summary>
    public static List<(string Alt, string FullPath)> ExtractLocalImages(string storePath, string markdown)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(markdown)) return result;
        var root = Path.GetFullPath(AttachmentsDir(storePath));
        foreach (Match match in ImagePattern().Matches(markdown))
        {
            var alt = match.Groups[1].Value.Trim();
            var raw = match.Groups[2].Value.Trim();
            if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }
            var normalized = raw.Replace('\\', '/');
            if (!normalized.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase)) continue;
            var fileName = normalized["attachments/".Length..];
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/')
                || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || !SupportedExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase)) continue;
            var fullPath = Path.GetFullPath(Path.Combine(root, fileName));
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(fullPath)) result.Add((alt, fullPath));
        }
        return result;
    }

    [GeneratedRegex(@"!\[([^\]]*)\]\(([^)\s]+)\)", RegexOptions.Compiled)]
    private static partial Regex ImagePattern();
}
