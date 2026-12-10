using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using WoodFinish.Core;

namespace WoodFinish.AI;

/// <summary>Text of a finished answer and what it cost.</summary>
internal sealed class ClaudeReply
{
    public string Text = "";
    public AiUsage Usage = new();
}

/// <summary>
/// The one place that talks to the Anthropic SDK: builds the client and the request, streams the answer,
/// checks why it stopped and turns SDK exceptions into readable <see cref="AiException"/>s.
/// Every request uses the beta messages endpoint so one code path serves all models.
/// </summary>
internal static class ClaudeRunner
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>Models for which a request declined by the safety classifiers is re-served by a fallback model.</summary>
    private static readonly HashSet<string> FallbackModels = new(StringComparer.Ordinal)
    {
        "claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5",
    };

    /// <summary>The client is cheap, and the key may have changed in Settings since the last call.</summary>
    private static AnthropicClient CreateClient()
    {
        string? key = SettingsStore.ResolveApiKey(App.Settings);
        // Without a key the SDK looks up its own credentials (an `ant auth login` profile).
        return key != null ? new AnthropicClient { ApiKey = key } : new AnthropicClient();
    }

    public static string ModelId()
    {
        string model = (App.Settings.ClaudeModel ?? "").Trim();
        return model.Length == 0 ? "claude-opus-5-5" : model;
    }

    /// <summary>Maps the setting to the SDK's enum, falling back to the nearest value the enum has.</summary>
    public static Effort EffortFor(string? setting)
    {
        return (setting ?? "").Trim().ToLowerInvariant() switch
        {
            "low" => Effort.Low,
            "medium" => Effort.Medium,
            "high" => Effort.High,
            "xhigh" => Effort.Xhigh,
            "max" => Effort.Max,
            _ => Effort.Medium,
        };
    }

    /// <summary>
    /// Request skeleton: model, token limit, effort and, for models that support it, the refusal fallback.
    /// No thinking, sampling parameters or assistant prefill are sent: current models reject some of them.
    /// </summary>
    private static MessageCreateParams Build(string model, long maxTokens, Effort effort, string system,
        List<BetaContentBlockParam> content, Dictionary<string, JsonElement>? schema)
    {
        BetaOutputConfig output = schema == null
            ? new BetaOutputConfig { Effort = effort }
            : new BetaOutputConfig { Effort = effort, Format = new BetaJsonOutputFormat { Schema = schema } };

        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = maxTokens,
            System = system,
            OutputConfig = output,
            Messages = [new BetaUserMessageParam { Content = content }],
        };

        if (FallbackModels.Contains(model))
        {
            parameters = new MessageCreateParams
            {
                Model = model,
                MaxTokens = maxTokens,
                System = system,
                OutputConfig = output,
                Messages = [new BetaUserMessageParam { Content = content }],
                Betas = [FallbackBeta],
                Fallbacks = new Default(),
            };
        }
        return parameters;
    }

    public static MessageCreateParams BuildGeneration(string system, List<BetaContentBlockParam> content,
        Dictionary<string, JsonElement> schema) =>
        Build(ModelId(), 32000, EffortFor(App.Settings.ClaudeEffort), system, content, schema);

    public static MessageCreateParams BuildTest() =>
        Build(ModelId(), 1024, Effort.Low, "Answer in one short sentence.",
            new List<BetaContentBlockParam> { new BetaTextBlockParam { Text = "Reply with the single word: ready." } }, null);

    // ---- sending ------------------------------------------------------------------------------

    /// <summary>Streams the answer, joins the text deltas and checks why the model stopped.</summary>
    public static async Task<ClaudeReply> StreamAsync(MessageCreateParams parameters, CancellationToken ct)
    {
        return await Guard(async () =>
        {
            AnthropicClient client = CreateClient();
            var text = new StringBuilder();
            var usage = new AiUsage { Model = ModelId() };
            string stopReason = "";
            string stopExplanation = "";

            await foreach (BetaRawMessageStreamEvent ev in client.Beta.Messages.CreateStreaming(parameters, ct))
            {
                if (ev.TryPickStart(out BetaRawMessageStartEvent? start))
                {
                    string served = Wire(start.Message.Model);
                    if (served.Length > 0) usage.Model = served;
                }
                else if (ev.TryPickContentBlockStart(out BetaRawContentBlockStartEvent? blockStart))
                {
                    // After a server-side fallback the answer starts over with the fallback model.
                    if (blockStart.ContentBlock.TryPickBetaFallback(out _)) text.Clear();
                }
                else if (ev.TryPickContentBlockDelta(out BetaRawContentBlockDeltaEvent? blockDelta))
                {
                    if (blockDelta.Delta.TryPickText(out BetaTextDelta? piece)) text.Append(piece.Text);
                }
                else if (ev.TryPickDelta(out BetaRawMessageDeltaEvent? delta))
                {
                    string reason = Wire(delta.Delta.StopReason);
                    if (reason.Length > 0) stopReason = reason;
                    string explanation = StopExplanation(delta.Delta.StopDetails);
                    if (explanation.Length > 0) stopExplanation = explanation;
                    usage.InputTokens = ToLong(delta.Usage.InputTokens, usage.InputTokens);
                    usage.OutputTokens = ToLong(delta.Usage.OutputTokens, usage.OutputTokens);
                }
            }

            CheckStop(stopReason, stopExplanation);
            string answer = text.ToString().Trim();
            if (answer.Length == 0) throw new AiException("Claude sent an empty answer. Please try again.");
            return new ClaudeReply { Text = answer, Usage = usage };
        });
    }

    /// <summary>Sends one small request without streaming and returns the answer text.</summary>
    public static async Task<ClaudeReply> CreateAsync(MessageCreateParams parameters, CancellationToken ct)
    {
        return await Guard(async () =>
        {
            AnthropicClient client = CreateClient();
            BetaMessage message = await client.Beta.Messages.Create(parameters, ct);

            string stopReason = Wire(message.StopReason);
            CheckStop(stopReason, StopExplanation(message.StopDetails));

            var text = new StringBuilder();
            foreach (BetaContentBlock block in message.Content)
            {
                if (block.TryPickText(out BetaTextBlock? t)) text.Append(t.Text);
            }

            string served = Wire(message.Model);
            return new ClaudeReply
            {
                Text = text.ToString().Trim(),
                Usage = new AiUsage
                {
                    Model = served.Length > 0 ? served : ModelId(),
                    InputTokens = ToLong(message.Usage.InputTokens, 0),
                    OutputTokens = ToLong(message.Usage.OutputTokens, 0),
                },
            };
        });
    }

    /// <summary>A refusal or a cut-off answer is not usable: say so instead of parsing half a document.</summary>
    private static void CheckStop(string stopReason, string explanation)
    {
        if (stopReason == "refusal")
        {
            string detail = explanation.Length > 0 ? " Reason given: " + explanation : "";
            throw new AiException("Claude declined to answer this request." + detail +
                " Try rewording the project notes or your extra instructions.");
        }
        if (stopReason == "max_tokens")
        {
            throw new AiException("Claude's answer was cut off because it became too long. " +
                "Try with fewer photos or a smaller project (fewer parts), or a lower effort in Settings.");
        }
    }

    // ---- error mapping ------------------------------------------------------------------------

    private static async Task<T> Guard<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (AiException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user, or the HTTP client gave up waiting. Callers treat cancellation as "cancelled".
            throw;
        }
        catch (AnthropicUnauthorizedException e)
        {
            throw new AiException("Claude did not accept the API key, or no credentials were found. " +
                "Add a valid API key in Settings, run `ant auth login`, or set the ANTHROPIC_API_KEY environment variable.", e);
        }
        catch (AnthropicRateLimitException e)
        {
            throw new AiException("Claude is rate limiting this account right now. Wait a minute and try again.", e);
        }
        catch (AnthropicNotFoundException e)
        {
            throw new AiException($"Claude could not find the model \"{ModelId()}\". Check the model name in Settings. " + Short(e.Message), e);
        }
        catch (AnthropicBadRequestException e)
        {
            throw new AiException("Claude rejected the request: " + Short(e.Message) +
                $" (model: {ModelId()}; check the model name in Settings.)", e);
        }
        catch (Anthropic5xxException e)
        {
            throw new AiException("The Claude service has a problem or is overloaded. Try again in a few minutes.", e);
        }
        catch (AnthropicSseException e)
        {
            throw new AiException("The connection to Claude broke while the answer was streaming: " + Short(e.Message), e);
        }
        catch (AnthropicServiceException e)
        {
            throw new AiException("Claude answered with an error: " + Short(e.Message), e);
        }
        catch (AnthropicIOException e)
        {
            throw new AiException("Could not reach Claude. Check the internet connection and try again.", e);
        }
        catch (HttpRequestException e)
        {
            throw new AiException("Could not reach Claude. Check the internet connection and try again.", e);
        }
        catch (Exception e)
        {
            throw new AiException("Talking to Claude failed: " + Short(e.Message), e);
        }
    }

    private static string Short(string message)
    {
        message = (message ?? "").Trim();
        return message.Length <= 600 ? message : message.Substring(0, 600) + "...";
    }

    // ---- small helpers for SDK values whose exact type varies ---------------------------------

    /// <summary>The wire value of an SDK enum or string wrapper ("refusal", "claude-opus-5-5"), or "" when there is none.</summary>
    private static string Wire(object? value)
    {
        if (value == null) return "";
        try
        {
            JsonElement element = JsonSerializer.SerializeToElement(value, value.GetType());
            if (element.ValueKind == JsonValueKind.String) return element.GetString() ?? "";
        }
        catch (Exception)
        {
            // Fall through to ToString.
        }
        return (value.ToString() ?? "").Trim('"');
    }

    /// <summary>The human-readable explanation of a refusal, when the API gave one.</summary>
    private static string StopExplanation(object? stopDetails)
    {
        if (stopDetails == null) return "";
        try
        {
            JsonElement element = JsonSerializer.SerializeToElement(stopDetails, stopDetails.GetType());
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty("explanation", out JsonElement explanation) &&
                explanation.ValueKind == JsonValueKind.String)
                return explanation.GetString() ?? "";
        }
        catch (Exception)
        {
            // No explanation available.
        }
        return "";
    }

    /// <summary>A token count that the SDK declares as long or as nullable long, with a fallback for "not reported".</summary>
    private static long ToLong(object? value, long fallback) =>
        value == null ? fallback : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
}
