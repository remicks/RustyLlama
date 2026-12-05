using System.ClientModel;
using System.Text;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using OpenAI.Chat;
using OChat = OpenAI.Chat.ChatMessage;
using OpenAI.Models;
namespace RustyLlama;

/// <summary>Claude through Anthropic's official SDK (beta Messages endpoint, for refusal fallbacks and web search).</summary>
public sealed class AnthropicChatBackend(string apiKey, CloudModel model) : IChatBackend
{
    public string Label => model.Label;
    public bool IsCloud => true;
    public bool SupportsImages => true;
    public bool SupportsPdfs => true;
    public bool SupportsWebSearch => true;
    // Opus and Sonnet get server-side refusal fallbacks ("default" routes by refusal category); Haiku has none.
    private bool UsesFallbacks => model.Id.StartsWith("claude-opus", StringComparison.Ordinal) || model.Id.StartsWith("claude-sonnet", StringComparison.Ordinal);
    internal static List<BetaContentBlockParam> UserContent(ChatTurn turn)
    {
        var blocks = new List<BetaContentBlockParam>();
        foreach (var file in turn.Attachments ?? [])
        {
            if (file.IsImage) blocks.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(file.Data), MediaType = file.MediaType } });
            else if (file.IsPdf) blocks.Add(new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(file.Data) }, Title = file.Name });
            else blocks.Add(new BetaRequestDocumentBlock { Source = new BetaPlainTextSource { Data = file.Text }, Title = file.Name });
        }
        blocks.Add(new BetaTextBlockParam { Text = turn.Content.Length > 0 ? turn.Content : "(see attached files)" });
        return blocks;
    }
    /// <summary>Checks a key by listing models: free, and sends no messages.</summary>
    public static async Task TestKeyAsync(string apiKey, CancellationToken token)
    {
        try { await new AnthropicClient { ApiKey = apiKey }.Models.List(new Anthropic.Models.Models.ModelListParams(), token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "Claude"), ex); }
    }
    public async Task<ChatReply> StreamAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token)
    {
        var client = new AnthropicClient { ApiKey = apiKey };
        var messages = new List<BetaMessageParam>();
        foreach (var t in turns)
            messages.Add(t.Role == "assistant" ? new BetaAssistantMessageParam { Content = t.Content } : new BetaUserMessageParam { Content = UserContent(t) });
        var parameters = new MessageCreateParams
        {
            Model = model.Id,
            MaxTokens = options.MaxTokens is > 0 ? options.MaxTokens.Value : 64000,
            System = system,
            Messages = messages,
        };
        var betas = new List<Anthropic.Core.ApiEnum<string, Anthropic.Models.Beta.AnthropicBeta>>();
        if (UsesFallbacks) { betas.Add(Anthropic.Models.Beta.AnthropicBeta.ServerSideFallback2026_07_01); parameters = parameters with { Fallbacks = new Default() }; }
        if (options.WebSearch) parameters = parameters with { Tools = [new BetaWebSearchTool20260209()] };
        if (betas.Count > 0) parameters = parameters with { Betas = betas };
        var text = new StringBuilder(); long input = 0, output = 0; string? stop = null; int searches = 0; var reporter = new StreamReporter(progress);
        var sources = new List<WebSource>();
        try
        {
            await foreach (var e in client.Beta.Messages.CreateStreaming(parameters, token).WithCancellation(token))
            {
                if (e.TryPickStart(out var start)) input = start.Message.Usage.InputTokens;
                else if (e.TryPickContentBlockStart(out var blockStart))
                {
                    // Web search: the server runs the search, then streams its results before Claude writes about them.
                    if (blockStart.ContentBlock.TryPickBetaServerToolUse(out _)) options.Status?.Report("Searching the web");
                    else if (blockStart.ContentBlock.TryPickBetaWebSearchToolResult(out var found))
                    {
                        options.Status?.Report("Reading search results");
                        if (found.Content.TryPickBetaWebSearchResultBlocks(out var results))
                            foreach (var r in results) sources.Add(new WebSource(r.Title ?? "", r.Url));
                    }
                }
                else if (e.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var piece)) { text.Append(piece.Text); reporter.Update(text); }
                else if (e.TryPickDelta(out var md))
                {
                    output = md.Usage.OutputTokens;
                    if (md.Usage.ServerToolUse is { } tools) searches = (int)tools.WebSearchRequests;
                    if (md.Delta.StopReason is { } reason) stop = reason.ToString();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "Claude"), ex); }
        finally { reporter.Flush(text); }
        bool truncated = stop?.Contains("max_tokens", StringComparison.OrdinalIgnoreCase) == true;
        string? note = stop?.Contains("refusal", StringComparison.OrdinalIgnoreCase) == true ? "Claude declined this request." : truncated ? ReplyLimits.LengthNote : null;
        return new ChatReply(ChatText.WithSources(text.ToString(), sources), new ChatUsage(input, output, model.Cost(input, output), searches), note, sources, truncated);
    }
}

/// <summary>OpenAI models through OpenAI's official .NET SDK (Chat Completions, streaming).</summary>
public sealed class OpenAIChatBackend(string apiKey, CloudModel model) : IChatBackend
{
    public string Label => model.Label;
    public bool IsCloud => true;
    public bool SupportsImages => true;
    public bool SupportsPdfs => true;
    public bool SupportsWebSearch => true; // through the Responses API (see StreamWithWebSearchAsync)
    internal static OChat Message(ChatTurn turn)
    {
        if (turn.Role == "assistant") return new AssistantChatMessage(turn.Content);
        var parts = new List<ChatMessageContentPart>();
        foreach (var file in turn.Attachments ?? [])
        {
            if (file.IsImage) parts.Add(ChatMessageContentPart.CreateImagePart(BinaryData.FromBytes(file.Data), file.MediaType));
#pragma warning disable OPENAI001 // file parts are marked evaluation-only in the SDK
            else if (file.IsPdf) parts.Add(ChatMessageContentPart.CreateFilePart(BinaryData.FromBytes(file.Data), file.MediaType, file.Name));
#pragma warning restore OPENAI001
        }
        parts.Add(ChatMessageContentPart.CreateTextPart(ChatText.WithTextAttachments(turn) is { Length: > 0 } t ? t : "(see attached files)"));
        return new UserChatMessage(parts);
    }
    public async Task<ChatReply> StreamAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token)
    {
        if (options.WebSearch) return await StreamWithWebSearchAsync(system, turns, options, progress, token).ConfigureAwait(false);
        var client = new ChatClient(model.Id, new ApiKeyCredential(apiKey));
        var messages = new List<OChat> { new SystemChatMessage(system) };
        messages.AddRange(turns.Select(Message));
        var text = new StringBuilder(); long input = 0, output = 0; string? finish = null; var reporter = new StreamReporter(progress);
        var request = new ChatCompletionOptions();
        if (options.MaxTokens is > 0) request.MaxOutputTokenCount = options.MaxTokens;
        try
        {
            await foreach (var update in client.CompleteChatStreamingAsync(messages, request, token).WithCancellation(token))
            {
                foreach (var part in update.ContentUpdate) if (part.Text is { Length: > 0 } piece) { text.Append(piece); reporter.Update(text); }
                if (update.Usage is { } usage) { input = usage.InputTokenCount; output = usage.OutputTokenCount; }
                if (update.FinishReason is { } reason) finish = reason.ToString();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "OpenAI"), ex); }
        finally { reporter.Flush(text); }
        bool truncated = finish?.Contains("Length", StringComparison.OrdinalIgnoreCase) == true;
        string? note = truncated ? ReplyLimits.LengthNote :
            finish?.Contains("Filter", StringComparison.OrdinalIgnoreCase) == true ? "OpenAI's content filter stopped this reply." : null;
        return new ChatReply(text.ToString(), input + output > 0 ? new ChatUsage(input, output, model.Cost(input, output)) : null, note, Truncated: truncated);
    }
#pragma warning disable OPENAI001 // the Responses API is marked evaluation-only in the SDK; it is OpenAI's route for built-in web search
    /// <summary>Web search on OpenAI runs through the Responses API with its built-in web search tool.</summary>
    private async Task<ChatReply> StreamWithWebSearchAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token)
    {
        var client = new OpenAI.Responses.ResponsesClient(new ApiKeyCredential(apiKey));
        var items = new List<OpenAI.Responses.ResponseItem> { OpenAI.Responses.ResponseItem.CreateSystemMessageItem(system) };
        foreach (var t in turns)
        {
            if (t.Role == "assistant") { items.Add(OpenAI.Responses.ResponseItem.CreateAssistantMessageItem(t.Content)); continue; }
            var parts = new List<OpenAI.Responses.ResponseContentPart>();
            foreach (var f in t.Attachments ?? [])
            {
                if (f.IsImage) parts.Add(OpenAI.Responses.ResponseContentPart.CreateInputImagePart(BinaryData.FromBytes(f.Data), f.MediaType));
                else if (f.IsPdf) parts.Add(OpenAI.Responses.ResponseContentPart.CreateInputFilePart(BinaryData.FromBytes(f.Data), f.MediaType, f.Name));
            }
            parts.Add(OpenAI.Responses.ResponseContentPart.CreateInputTextPart(ChatText.WithTextAttachments(t) is { Length: > 0 } s ? s : "(see attached files)"));
            items.Add(OpenAI.Responses.ResponseItem.CreateUserMessageItem(parts));
        }
        var request = new OpenAI.Responses.CreateResponseOptions(model.Id, items);
        request.Tools.Add(OpenAI.Responses.ResponseTool.CreateWebSearchTool());
        if (options.MaxTokens is > 0) request.MaxOutputTokenCount = options.MaxTokens;
        var text = new StringBuilder(); long input = 0, output = 0; int searches = 0; var sources = new List<WebSource>(); var reporter = new StreamReporter(progress); bool truncated = false;
        try
        {
            var stream = await client.CreateResponseStreamingAsync(request, token).ConfigureAwait(false);
            await foreach (var update in stream.WithCancellation(token))
            {
                switch (update)
                {
                    case OpenAI.Responses.StreamingResponseWebSearchCallSearchingUpdate: options.Status?.Report("Searching the web"); searches++; break;
                    case OpenAI.Responses.StreamingResponseOutputTextDeltaUpdate delta: text.Append(delta.Delta); reporter.Update(text); break;
                    case OpenAI.Responses.StreamingResponseIncompleteUpdate incomplete:
                        truncated = true;
                        if (incomplete.Response.Usage is { } partial) { input = partial.InputTokenCount; output = partial.OutputTokenCount; }
                        break;
                    case OpenAI.Responses.StreamingResponseCompletedUpdate done:
                        if (done.Response.Usage is { } usage) { input = usage.InputTokenCount; output = usage.OutputTokenCount; }
                        foreach (var message in done.Response.OutputItems.OfType<OpenAI.Responses.MessageResponseItem>())
                            foreach (var part in message.Content)
                                foreach (var note in part.OutputTextAnnotations)
                                    if (note is OpenAI.Responses.UriCitationMessageAnnotation link) sources.Add(new WebSource(link.Title ?? "", link.Uri.ToString()));
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "OpenAI"), ex); }
        finally { reporter.Flush(text); }
        return new ChatReply(ChatText.WithSources(text.ToString(), sources), new ChatUsage(input, output, model.Cost(input, output), searches), truncated ? ReplyLimits.LengthNote : null, sources, truncated);
    }
#pragma warning restore OPENAI001
    /// <summary>Chat models the key can use, from OpenAI's model list.</summary>
    public static async Task<IReadOnlyList<CloudModel>> ListModelsAsync(string apiKey, CancellationToken token)
    {
        try
        {
            var result = await new OpenAIModelClient(new ApiKeyCredential(apiKey)).GetModelsAsync(token).ConfigureAwait(false);
            return CloudCatalog.OpenAIFromListing(result.Value.Select(m => m.Id));
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "OpenAI"), ex); }
    }
}
