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
    public async Task<ChatReply> StreamAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token)
    {
        var client = new AnthropicClient { ApiKey = apiKey };
        var messages = new List<BetaMessageParam>();
        foreach (var t in turns)
            messages.Add(t.Role == "assistant" ? new BetaAssistantMessageParam { Content = t.Content } : new BetaUserMessageParam { Content = UserContent(t) });
        var parameters = new MessageCreateParams
        {
            Model = model.Id,
            MaxTokens = 64000,
            System = system,
            Messages = messages,
        };
        var betas = new List<Anthropic.Core.ApiEnum<string, Anthropic.Models.Beta.AnthropicBeta>>();
        if (UsesFallbacks) { betas.Add(Anthropic.Models.Beta.AnthropicBeta.ServerSideFallback2026_07_01); parameters = parameters with { Fallbacks = new Default() }; }
        if (options.WebSearch) parameters = parameters with { Tools = [new BetaWebSearchTool20260209()] };
        if (betas.Count > 0) parameters = parameters with { Betas = betas };
        var text = new StringBuilder(); long input = 0, output = 0; string? stop = null;
        try
        {
            await foreach (var e in client.Beta.Messages.CreateStreaming(parameters, token).WithCancellation(token))
            {
                if (e.TryPickStart(out var start)) input = start.Message.Usage.InputTokens;
                else if (e.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var piece)) { text.Append(piece.Text); progress.Report(text.ToString()); }
                else if (e.TryPickDelta(out var md)) { output = md.Usage.OutputTokens; if (md.Delta.StopReason is { } reason) stop = reason.ToString(); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "Claude"), ex); }
        string? note = stop?.Contains("refusal", StringComparison.OrdinalIgnoreCase) == true ? "Claude declined this request." :
            stop?.Contains("max_tokens", StringComparison.OrdinalIgnoreCase) == true ? "The reply reached its length limit." : null;
        return new ChatReply(text.ToString(), new ChatUsage(input, output, model.Cost(input, output)), note);
    }
}

/// <summary>OpenAI models through OpenAI's official .NET SDK (Chat Completions, streaming).</summary>
public sealed class OpenAIChatBackend(string apiKey, CloudModel model) : IChatBackend
{
    public string Label => model.Label;
    public bool IsCloud => true;
    public bool SupportsImages => true;
    public bool SupportsPdfs => true;
    public bool SupportsWebSearch => false; // framework only: Chat Completions web search is not wired up yet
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
        var client = new ChatClient(model.Id, new ApiKeyCredential(apiKey));
        var messages = new List<OChat> { new SystemChatMessage(system) };
        messages.AddRange(turns.Select(Message));
        var text = new StringBuilder(); long input = 0, output = 0; string? finish = null;
        try
        {
            await foreach (var update in client.CompleteChatStreamingAsync(messages, new ChatCompletionOptions(), token).WithCancellation(token))
            {
                foreach (var part in update.ContentUpdate) if (part.Text is { Length: > 0 } piece) { text.Append(piece); progress.Report(text.ToString()); }
                if (update.Usage is { } usage) { input = usage.InputTokenCount; output = usage.OutputTokenCount; }
                if (update.FinishReason is { } reason) finish = reason.ToString();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new IOException(ChatText.Friendly(ex, "OpenAI"), ex); }
        string? note = finish?.Contains("Length", StringComparison.OrdinalIgnoreCase) == true ? "The reply reached its length limit." :
            finish?.Contains("Filter", StringComparison.OrdinalIgnoreCase) == true ? "OpenAI's content filter stopped this reply." :
            options.WebSearch ? "Web search isn't available for OpenAI models in RustyLlama yet; answered without it." : null;
        return new ChatReply(text.ToString(), input + output > 0 ? new ChatUsage(input, output, model.Cost(input, output)) : null, note);
    }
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
