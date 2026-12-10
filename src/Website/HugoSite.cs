using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using WoodFinish.UI;

namespace WoodFinish.Website;

/// <summary>A page that already exists in a section of the site.</summary>
public sealed class SitePageInfo
{
    public string Slug = "";
    public string Title = "";
    public int Weight;
    public string Date = "";
    public bool Draft;

    /// <summary>The front matter's image value, e.g. "/images/gartentisch-render.png".</summary>
    public string Image = "";

    /// <summary>True when "slug.de.md" exists next to "slug.md".</summary>
    public bool HasGerman;
}

/// <summary>An image to copy into the site.</summary>
public sealed class PageImage
{
    /// <summary>Image file on disk (JPG, PNG or WebP).</summary>
    public string SourcePath = "";

    /// <summary>
    /// File name inside "static/images/&lt;slug&gt;/", e.g. "glue-up.jpg". Photos are re-encoded as JPEG
    /// (so the name should end in .jpg); a name ending in .png is copied downscaled as PNG (renders, drawings).
    /// </summary>
    public string FileName = "";
}

public sealed class PageWriteRequest
{
    /// <summary>Root of the Hugo repo (the folder holding hugo.toml).</summary>
    public string RepoPath = "";

    /// <summary>Content section, e.g. "woodworking".</summary>
    public string Section = "woodworking";

    public string Slug = "";
    public string TitleEn = "";
    public string TitleDe = "";

    /// <summary>"yyyy-MM-dd".</summary>
    public string DateIso = "";

    public int Weight;
    public bool Draft;

    /// <summary>URL path of the card image for the section list, e.g. "/images/garden-table/render.png". May be empty.</summary>
    public string HeroImageWebPath = "";

    /// <summary>Markdown body without front matter. Null or empty: the English file is not written.</summary>
    public string? BodyEn;

    /// <summary>Null or empty: the German file is not written.</summary>
    public string? BodyDe;

    public List<PageImage> Images = new();

    /// <summary>Longest side of exported images in pixels.</summary>
    public int MaxImageSize = 1600;

    /// <summary>JPEG quality 1..100.</summary>
    public int JpegQuality = 85;
}

public sealed class PageWriteResult
{
    /// <summary>Every file written, relative to the repo root, with forward slashes (ready for git).</summary>
    public List<string> WrittenFiles = new();

    public List<string> Warnings = new();
}

/// <summary>
/// Reads and writes pages of the user's Hugo site (PaperMod theme, TOML front matter between +++ lines,
/// English in "slug.md", German in "slug.de.md", images under "static/images").
/// No scene-tree access: safe to call from a worker thread.
/// </summary>
public static class HugoSite
{
    private static readonly string[] ConfigFiles = { "hugo.toml", "hugo.yaml", "hugo.json", "config.toml", "config.yaml", "config.json" };

    /// <summary>True when the folder looks like a Hugo site (hugo.toml/config.toml and a content folder). Otherwise false with the reason.</summary>
    public static bool IsHugoRepo(string repoPath, out string reason)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            reason = $"The website folder \"{repoPath}\" does not exist. Choose the root folder of your Hugo website, the one that contains hugo.toml.";
            return false;
        }

        if (!ConfigFiles.Any(f => File.Exists(Path.Combine(repoPath, f))))
        {
            reason = $"\"{repoPath}\" is not a Hugo website: no hugo.toml (or other Hugo config file) is in it. Choose the root folder of your Hugo website.";
            return false;
        }

        if (!Directory.Exists(Path.Combine(repoPath, "content")))
        {
            reason = $"\"{repoPath}\" has no content folder. Choose the root folder of your Hugo website.";
            return false;
        }

        reason = "";
        return true;
    }

    /// <summary>Pages of "content/&lt;section&gt;/" (not _index), sorted by weight then title. Empty when the section does not exist.</summary>
    public static List<SitePageInfo> ListPages(string repoPath, string section)
    {
        var pages = new List<SitePageInfo>();
        if (string.IsNullOrWhiteSpace(repoPath) || !IsPlainName(section))
        {
            return pages;
        }

        string dir = Path.Combine(repoPath, "content", section);
        if (!Directory.Exists(dir))
        {
            return pages;
        }

        foreach (string file in Directory.GetFiles(dir, "*.md"))
        {
            string name = Path.GetFileName(file);
            if (name.StartsWith('_') || name.EndsWith(".de.md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string slug = name[..^3];
            var values = HugoFrontMatter.ReadValues(File.ReadAllText(file, Encoding.UTF8), out _);
            string title = values.GetValueOrDefault("title", "");
            pages.Add(new SitePageInfo
            {
                Slug = slug,
                Title = title.Length > 0 ? title : slug,
                Weight = int.TryParse(values.GetValueOrDefault("weight", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int weight) ? weight : 0,
                Date = FirstTenChars(values.GetValueOrDefault("date", "")),
                Draft = values.GetValueOrDefault("draft", "") == "true",
                Image = values.GetValueOrDefault("image", ""),
                HasGerman = File.Exists(Path.Combine(dir, slug + ".de.md")),
            });
        }

        return pages
            .OrderBy(p => p.Weight)
            .ThenBy(p => p.Title, StringComparer.InvariantCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Body of an existing page without its front matter, or null when the file does not exist.
    /// <paramref name="language"/> is "en" (slug.md) or "de" (slug.de.md).
    /// </summary>
    public static string? ReadPageBody(string repoPath, string section, string slug, string language)
    {
        string path = PagePath(repoPath, section, slug, language);
        if (!File.Exists(path))
        {
            return null;
        }

        HugoFrontMatter.Split(File.ReadAllText(path, Encoding.UTF8), out _, out string body);
        return NormalizeBody(body);
    }

    /// <summary>Weight that places a new page after all existing pages of the section (highest weight + 1, at least 1).</summary>
    public static int NextWeight(string repoPath, string section)
    {
        List<SitePageInfo> pages = ListPages(repoPath, section);
        return pages.Count == 0 ? 1 : Math.Max(1, pages.Max(p => p.Weight) + 1);
    }

    /// <summary>
    /// Exports the images into "static/images/&lt;slug&gt;/" and writes "content/&lt;section&gt;/&lt;slug&gt;.md" and
    /// "&lt;slug&gt;.de.md" with front matter (title, date, weight, draft, image). Existing files of this page are overwritten.
    /// Throws InvalidOperationException with a readable message when the repo or slug is unusable.
    /// </summary>
    public static PageWriteResult WritePage(PageWriteRequest request)
    {
        if (request == null)
        {
            throw new InvalidOperationException("No page was given to write.");
        }

        if (!IsHugoRepo(request.RepoPath, out string reason))
        {
            throw new InvalidOperationException(reason);
        }

        if (string.IsNullOrWhiteSpace(request.Slug))
        {
            throw new InvalidOperationException("The page has no file name. Give the page a title so a name can be made from it.");
        }

        string safeSlug = Slugify(request.Slug);
        if (request.Slug != safeSlug)
        {
            throw new InvalidOperationException($"The page name \"{request.Slug}\" is not URL-safe. Use \"{safeSlug}\" instead.");
        }

        if (!IsPlainName(request.Section))
        {
            throw new InvalidOperationException($"The section name \"{request.Section}\" is not valid. Use a plain folder name such as \"woodworking\".");
        }

        bool hasEn = !string.IsNullOrWhiteSpace(request.BodyEn);
        bool hasDe = !string.IsNullOrWhiteSpace(request.BodyDe);
        if (!hasEn && !hasDe)
        {
            throw new InvalidOperationException("Nothing to write: the English and the German text are both empty.");
        }

        string dateText = FormatDate(request.DateIso);

        var result = new PageWriteResult();
        string titleEn = FirstNonEmpty(request.TitleEn, request.TitleDe);
        string titleDe = FirstNonEmpty(request.TitleDe, request.TitleEn);
        if (titleEn.Length == 0)
        {
            result.Warnings.Add("The page has no title in either language. Hugo will show it without a title.");
        }

        foreach (PageImage image in request.Images)
        {
            WriteImage(request, image, result);
        }

        string contentDir = Path.Combine(request.RepoPath, "content", request.Section);
        if (hasEn)
        {
            string path = Path.Combine(contentDir, safeSlug + ".md");
            WriteMarkdown(path, titleEn, dateText, request, request.BodyEn!);
            result.WrittenFiles.Add($"content/{request.Section}/{safeSlug}.md");
        }

        if (hasDe)
        {
            string path = Path.Combine(contentDir, safeSlug + ".de.md");
            WriteMarkdown(path, titleDe, dateText, request, request.BodyDe!);
            result.WrittenFiles.Add($"content/{request.Section}/{safeSlug}.de.md");
        }

        return result;
    }

    /// <summary>URL-safe file name stem: lower case, a-z 0-9 and hyphens, umlauts transliterated (ä→ae, ö→oe, ü→ue, ß→ss).</summary>
    public static string Slugify(string text)
    {
        string lower = (text ?? "").ToLowerInvariant();
        try
        {
            // Precomposed first, so that umlauts typed as base letter plus combining dots are also transliterated.
            lower = lower.Normalize(NormalizationForm.FormC)
                .Replace("ä", "ae")
                .Replace("ö", "oe")
                .Replace("ü", "ue")
                .Replace("ß", "ss");
            lower = lower.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            // Text with unpaired surrogates cannot be normalized; the ASCII filter below still works on it.
        }

        var sb = new StringBuilder();
        bool pendingHyphen = false;
        foreach (char c in lower)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                if (pendingHyphen && sb.Length > 0)
                {
                    sb.Append('-');
                }

                pendingHyphen = false;
                sb.Append(c);
            }
            else
            {
                pendingHyphen = true;
            }
        }

        return sb.Length == 0 ? "page" : sb.ToString();
    }

    /// <summary>URL path of an exported image: "/images/&lt;slug&gt;/&lt;fileName&gt;".</summary>
    public static string WebImagePath(string slug, string fileName)
    {
        return $"/images/{slug}/{fileName}";
    }

    private static void WriteImage(PageWriteRequest request, PageImage image, PageWriteResult result)
    {
        if (!IsPlainName(image.FileName))
        {
            result.Warnings.Add($"Image \"{image.FileName}\" was not copied: it needs a plain file name.");
            return;
        }

        if (string.IsNullOrEmpty(image.SourcePath) || !File.Exists(image.SourcePath))
        {
            result.Warnings.Add($"Image file \"{image.SourcePath}\" was not found and was not copied.");
            return;
        }

        string target = Path.Combine(request.RepoPath, "static", "images", request.Slug, image.FileName);
        try
        {
            if (!ImageUtil.SaveResized(image.SourcePath, target, request.MaxImageSize, request.JpegQuality))
            {
                result.Warnings.Add($"Image \"{image.SourcePath}\" could not be read and was not copied.");
                return;
            }

            result.WrittenFiles.Add($"static/images/{request.Slug}/{image.FileName}");
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"Image \"{image.SourcePath}\" could not be copied: {ex.Message}");
        }
    }

    private static void WriteMarkdown(string path, string title, string dateText, PageWriteRequest request, string body)
    {
        // Keep front matter the user added by hand, placed after the keys the app writes.
        var preserved = new List<string>();
        if (File.Exists(path))
        {
            HugoFrontMatter.Split(File.ReadAllText(path, Encoding.UTF8), out List<string> oldFront, out _);
            foreach (HugoFrontMatter.Entry entry in HugoFrontMatter.Entries(oldFront))
            {
                if (entry.Key != null && HugoFrontMatter.OwnKeys.Contains(entry.Key))
                {
                    continue;
                }

                foreach (string line in entry.Lines)
                {
                    if (line.Trim().Length > 0)
                    {
                        preserved.Add(line.TrimEnd());
                    }
                }
            }
        }

        var sb = new StringBuilder();
        sb.Append("+++\n");
        sb.Append("title = ").Append(HugoFrontMatter.TomlString(title)).Append('\n');
        sb.Append("date = ").Append(dateText).Append('\n');
        sb.Append("weight = ").Append(request.Weight.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("draft = ").Append(request.Draft ? "true" : "false").Append('\n');
        if (!string.IsNullOrWhiteSpace(request.HeroImageWebPath))
        {
            sb.Append("image = ").Append(HugoFrontMatter.TomlString(request.HeroImageWebPath)).Append('\n');
        }

        foreach (string line in preserved)
        {
            sb.Append(line).Append('\n');
        }

        sb.Append("+++\n\n");
        sb.Append(NormalizeBody(body)).Append('\n');

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Midnight local time of the date with the local UTC offset, e.g. "2026-10-26T00:00:00+01:00".</summary>
    private static string FormatDate(string dateIso)
    {
        if (!DateTime.TryParseExact(dateIso ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
        {
            throw new InvalidOperationException($"The date \"{dateIso}\" is not in the form yyyy-MM-dd.");
        }

        var midnight = new DateTime(day.Year, day.Month, day.Day, 0, 0, 0, DateTimeKind.Unspecified);
        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(midnight);
        return new DateTimeOffset(midnight, offset).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    private static string PagePath(string repoPath, string section, string slug, string language)
    {
        string suffix = language switch
        {
            "en" => ".md",
            "de" => ".de.md",
            _ => throw new ArgumentException("The language must be \"en\" or \"de\".", nameof(language)),
        };
        if (!IsPlainName(section) || !IsPlainName(slug))
        {
            throw new ArgumentException("The section and page name must be plain names without folder separators.");
        }

        return Path.Combine(repoPath, "content", section, slug + suffix);
    }

    /// <summary>Trims the blank lines around a body and leaves exactly one final newline to add.</summary>
    private static string NormalizeBody(string body)
    {
        return body.Replace("\r\n", "\n").Trim('\n').TrimEnd();
    }

    private static bool IsPlainName(string name)
    {
        return !string.IsNullOrWhiteSpace(name)
            && name != "."
            && name != ".."
            && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && name.IndexOfAny(new[] { '/', '\\' }) < 0;
    }

    private static string FirstNonEmpty(string preferred, string fallback)
    {
        string first = (preferred ?? "").Trim();
        return first.Length > 0 ? first : (fallback ?? "").Trim();
    }

    private static string FirstTenChars(string value)
    {
        return value.Length >= 10 ? value[..10] : value;
    }
}
