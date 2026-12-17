using System.Text.RegularExpressions;

namespace MultiConverter.Services;

public sealed record BatchRenameOptions(
    string FindText,
    string ReplaceText,
    string AppendPattern)
{
    public static readonly BatchRenameOptions Empty = new(string.Empty, string.Empty, string.Empty);

    public bool HasAnyRule =>
        !string.IsNullOrEmpty(FindText) || !string.IsNullOrEmpty(AppendPattern);
}

public static partial class FileNameTransformer
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    [GeneratedRegex(@"#(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberTagRegex();

    public static bool HasNumberTag(string? pattern) =>
        !string.IsNullOrEmpty(pattern) && NumberTagRegex().IsMatch(pattern);

    public static string TransformStem(string originalStem, BatchRenameOptions? options, int batchIndex)
    {
        if (options is null || !options.HasAnyRule)
            return originalStem;

        string stem = originalStem;

        // 1. Find & Replace (empty ReplaceText deletes FindText)
        if (!string.IsNullOrEmpty(options.FindText))
        {
            stem = stem.Replace(options.FindText, options.ReplaceText ?? string.Empty, StringComparison.Ordinal);
        }

        // 2. Append suffix with optional #01 / #001 numbering tags (0-based: 00, 01, 02...)
        if (!string.IsNullOrEmpty(options.AppendPattern))
        {
            int safeIndex = Math.Max(0, batchIndex);
            string expanded = NumberTagRegex().Replace(options.AppendPattern, match =>
            {
                int width = match.Groups[1].Length;
                return safeIndex.ToString($"D{width}");
            });

            if (options.AppendPattern.StartsWith('#')
                && !string.IsNullOrEmpty(stem)
                && !stem.EndsWith('_')
                && !stem.EndsWith('-'))
            {
                stem = $"{stem}_{expanded}";
            }
            else
            {
                stem = $"{stem}{expanded}";
            }
        }

        // 3. Sanitize invalid filename characters
        foreach (char invalid in InvalidFileNameChars)
        {
            if (stem.IndexOf(invalid) >= 0)
                stem = stem.Replace(invalid.ToString(), string.Empty, StringComparison.Ordinal);
        }

        stem = stem.TrimEnd(' ', '.');

        return string.IsNullOrWhiteSpace(stem) ? originalStem : stem;
    }

    public static string TransformFileName(
        string originalFileName,
        string targetFormat,
        BatchRenameOptions? options,
        int batchIndex)
    {
        string originalStem = Path.GetFileNameWithoutExtension(originalFileName);
        string newStem = TransformStem(originalStem, options, batchIndex);
        string ext = string.IsNullOrWhiteSpace(targetFormat)
            ? Path.GetExtension(originalFileName).TrimStart('.').ToLowerInvariant()
            : targetFormat.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(ext) ? newStem : $"{newStem}.{ext}";
    }
}
