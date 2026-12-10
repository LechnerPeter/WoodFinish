using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Anthropic.Models.Beta.Messages;
using WoodFinish.Core;
using WoodFinish.Model;
using WoodFinish.UI;

namespace WoodFinish.AI;

/// <summary>A Claude request failed. The message can be shown to the user as is and never contains the API key.</summary>
public sealed class AiException : Exception
{
    public AiException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Token counts of one request, for showing what it cost.</summary>
public sealed class AiUsage
{
    /// <summary>Model that produced the answer (may differ from the requested one after a fallback).</summary>
    public string Model = "";
    public long InputTokens;
    public long OutputTokens;
}

/// <summary>What Claude planned for the project. The entries are new objects with fresh ids and Source = PlanSource.Ai.</summary>
public sealed class PlanResult
{
    /// <summary>Build steps in working order.</summary>
    public List<WorkTask> Tasks = new();

    /// <summary>
    /// Things to buy besides boards: hardware, glue, finish, abrasives, missing tools.
    /// Boards are not included: the app derives those exactly from the cut plan.
    /// </summary>
    public List<ShoppingItem> Shopping = new();

    /// <summary>Tools the build needs, each marked as owned (with the inventory tool id) or not.</summary>
    public List<ToolNeed> Tools = new();

    /// <summary>Two or three sentences on the approach Claude chose, shown above the lists.</summary>
    public string Summary = "";

    public AiUsage Usage = new();
}

/// <summary>A photo offered to Claude for the web page.</summary>
public sealed class WebPhotoInfo
{
    public string PhotoId = "";

    /// <summary>Image file on disk.</summary>
    public string AbsolutePath = "";

    /// <summary>URL path the image will have on the website, e.g. "/images/garden-table/glue-up.jpg".</summary>
    public string WebPath = "";

    public string Caption = "";

    /// <summary>Title of the task the photo documents, when it belongs to one.</summary>
    public string TaskTitle = "";
}

public sealed class WebPageRequest
{
    public Project Project = new();
    public IReadOnlyList<MaterialDef> Materials = Array.Empty<MaterialDef>();

    /// <summary>Photos that may be placed on the page.</summary>
    public List<WebPhotoInfo> Photos = new();

    /// <summary>URL path of the 3D render of the model on the website, or empty when there is none.</summary>
    public string RenderWebPath = "";

    /// <summary>Current English page body when the page already exists (Claude then updates it instead of starting over).</summary>
    public string ExistingEn = "";

    public string ExistingDe = "";

    /// <summary>Markdown body of another page on the user's site, as a model for tone, structure and image markup.</summary>
    public string StyleExample = "";

    /// <summary>Attach downscaled copies of the photos so Claude can see what they show.</summary>
    public bool SendPhotos = true;
}

public sealed class WebPageResult
{
    public string TitleEn = "";
    public string TitleDe = "";

    /// <summary>Page body in Markdown without front matter.</summary>
    public string MarkdownEn = "";

    public string MarkdownDe = "";
    public AiUsage Usage = new();
}

/// <summary>
/// All Claude calls of the app, through the official Anthropic C# SDK.
/// Call from the main thread and await. Reads the model and effort from App.Settings and the API key
/// from SettingsStore (stored key first, then the ANTHROPIC_API_KEY environment variable; with neither,
/// the SDK's own credential lookup is used, which picks up an `ant auth login` profile).
/// </summary>
public static class ClaudeService
{
    /// <summary>At most this many photos are attached to a web page request.</summary>
    private const int MaxPhotosSent = 20;

    /// <summary>True when an API key is stored or ANTHROPIC_API_KEY is set. False does not rule out an `ant auth login` profile.</summary>
    public static bool HasApiKey => SettingsStore.ResolveApiKey(App.Settings) != null;

    /// <summary>Sends one tiny request to check credentials and model. Returns a one-line confirmation naming the model.</summary>
    public static async Task<string> TestAsync(CancellationToken ct = default)
    {
        ClaudeReply reply = await ClaudeRunner.CreateAsync(ClaudeRunner.BuildTest(), ct);
        string model = reply.Usage.Model.Length > 0 ? reply.Usage.Model : ClaudeRunner.ModelId();
        return $"Connected: {model} answered.";
    }

    /// <summary>
    /// Plans the build: ordered tasks, the shopping list apart from boards, and the tools list,
    /// based on the parts, materials, cut plan, the user's tool and supply stock, and the project's goals and notes.
    /// </summary>
    public static async Task<PlanResult> GeneratePlanAsync(Project project, IReadOnlyList<MaterialDef> materials,
        Inventory inventory, string extraInstructions, CancellationToken ct = default)
    {
        if (!project.Parts.Any(p => p.Kind != PartKind.Ignored))
            throw new AiException("The project has no parts yet. Import a model first so there is something to plan.");

        string facts = ClaudeFacts.PlanFacts(project, materials, inventory, extraInstructions);
        var content = new List<BetaContentBlockParam>
        {
            new BetaTextBlockParam { Text = "Facts about the project and the workshop (JSON, lengths in mm):\n\n" + facts },
            new BetaTextBlockParam
            {
                Text = "Plan the build now: tasks in working order, the shopping list without boards and sheets, " +
                       "the tools list and a short summary.",
            },
        };

        var parameters = ClaudeRunner.BuildGeneration(ClaudePrompts.PlanSystem, content, ClaudeSchemas.Plan());
        ClaudeReply reply = await ClaudeRunner.StreamAsync(parameters, ct);
        return ClaudeMapping.ToPlan(reply.Text, project, inventory, reply.Usage);
    }

    /// <summary>Writes (or updates) the project's web page in English and German.</summary>
    public static async Task<WebPageResult> GenerateWebPageAsync(WebPageRequest request, CancellationToken ct = default)
    {
        var content = new List<BetaContentBlockParam>
        {
            new BetaTextBlockParam
            {
                Text = "Facts about the project (JSON, lengths in mm, money in EUR). Use only these facts:\n\n" +
                       ClaudeFacts.WebFacts(request),
            },
        };

        if (!string.IsNullOrWhiteSpace(request.ExistingEn) || !string.IsNullOrWhiteSpace(request.ExistingDe))
        {
            content.Add(new BetaTextBlockParam
            {
                Text = "The page already exists. Update it as described in your instructions.\n\n" +
                       "<existing_page_english>\n" + request.ExistingEn + "\n</existing_page_english>\n\n" +
                       "<existing_page_german>\n" + request.ExistingDe + "\n</existing_page_german>",
            });
        }

        if (!string.IsNullOrWhiteSpace(request.StyleExample))
        {
            content.Add(new BetaTextBlockParam
            {
                Text = "Style example: another page from this website. Use it for tone, structure and image markup only.\n\n" +
                       "<style_example>\n" + request.StyleExample + "\n</style_example>",
            });
        }

        if (request.SendPhotos) await AddPhotosAsync(content, request.Photos);

        content.Add(new BetaTextBlockParam
        {
            Text = "Write the page now, in English and in German, as the structured answer.",
        });

        var parameters = ClaudeRunner.BuildGeneration(ClaudePrompts.WebSystem, content, ClaudeSchemas.WebPage());
        ClaudeReply reply = await ClaudeRunner.StreamAsync(parameters, ct);
        return ClaudeMapping.ToWebPage(reply.Text, reply.Usage);
    }

    /// <summary>
    /// Attaches the photos that exist on disk, each preceded by a text block naming its web path and caption,
    /// so Claude can tie what it sees to the path it must use in the markup.
    /// </summary>
    private static async Task AddPhotosAsync(List<BetaContentBlockParam> content, List<WebPhotoInfo> photos)
    {
        var candidates = photos.Where(p => ClaudeFacts.Exists(p.AbsolutePath)).ToList();

        // Decoding and shrinking big photos takes a moment: keep it off the main thread.
        var encoded = await Task.Run(() =>
        {
            var list = new List<(WebPhotoInfo Photo, byte[] Jpeg)>();
            foreach (WebPhotoInfo photo in candidates)
            {
                if (list.Count >= MaxPhotosSent) break;
                byte[]? jpeg = ImageUtil.ToJpegBytes(photo.AbsolutePath, 1024, 80);
                if (jpeg != null && jpeg.Length > 0) list.Add((photo, jpeg));
            }
            return list;
        });

        foreach ((WebPhotoInfo photo, byte[] jpeg) in encoded)
        {
            var label = new StringBuilder("Photo with web path ").Append(photo.WebPath);
            if (!string.IsNullOrWhiteSpace(photo.Caption)) label.Append(", caption: ").Append(photo.Caption);
            if (!string.IsNullOrWhiteSpace(photo.TaskTitle)) label.Append(", documents the task: ").Append(photo.TaskTitle);
            content.Add(new BetaTextBlockParam { Text = label.ToString() });
            content.Add(new BetaImageBlockParam { Source = JpegSource(jpeg) });
        }
    }

    /// <summary>
    /// A base64 JPEG image source. Built from its wire form so that it does not depend on which
    /// namespace the media type enum lives in.
    /// </summary>
    private static BetaBase64ImageSource JpegSource(byte[] jpeg)
    {
        var raw = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["type"] = System.Text.Json.JsonSerializer.SerializeToElement("base64"),
            ["media_type"] = System.Text.Json.JsonSerializer.SerializeToElement("image/jpeg"),
            ["data"] = System.Text.Json.JsonSerializer.SerializeToElement(Convert.ToBase64String(jpeg)),
        };
        return BetaBase64ImageSource.FromRawUnchecked(raw);
    }
}
