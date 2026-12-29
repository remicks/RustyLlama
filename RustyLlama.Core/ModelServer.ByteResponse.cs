using System.Text;
using System.Text.Json;

namespace RustyLlama;

// Only these fixed labels may enter the existing in-memory failure diagnostic.
// Never copy exception messages, runtime JSON, content or token values to it.
internal enum ByteResponseDetail
{
    MalformedJson, ChoicesShape, ChoiceCount, FinishReasonShape, FinishLength, FinishNotStop,
    MessageShape, AssistantRole, ToolCalls, ContentShape, BlankContent, ContentTooLarge, ControlContent,
    UsageShape, PromptTokenMismatch, CompletionTokenRange, ContextTokenLimit, TimingsShape
}

public sealed partial class ModelServer
{
    internal static ManagedJobResponse ValidateByteResponse(JsonElement root, int promptTokens, int limit, int context,
        ref ByteResponseDetail? detail)
    {
        detail=ByteResponseDetail.ChoicesShape;
        var choices=root.GetProperty("choices");
        if(choices.GetArrayLength()!=1) { detail=ByteResponseDetail.ChoiceCount; throw new JsonException(); }
        detail=ByteResponseDetail.FinishReasonShape;
        var finish=choices[0].GetProperty("finish_reason").GetString();
        if(finish!="stop") { detail=finish=="length"?ByteResponseDetail.FinishLength:ByteResponseDetail.FinishNotStop; throw new JsonException(); }
        detail=ByteResponseDetail.MessageShape;
        var message=choices[0].GetProperty("message");
        var role=message.GetProperty("role").GetString();
        if(role!="assistant") { detail=ByteResponseDetail.AssistantRole; throw new JsonException(); }
        if(message.TryGetProperty("tool_calls",out _)) { detail=ByteResponseDetail.ToolCalls; throw new JsonException(); }
        detail=ByteResponseDetail.ContentShape;
        var output=message.GetProperty("content").GetString();
        // Preserve the old validation sequence: usage fields must parse before checking content.
        detail=ByteResponseDetail.UsageShape;
        var usage=root.GetProperty("usage");
        int input=usage.GetProperty("prompt_tokens").GetInt32(),completion=usage.GetProperty("completion_tokens").GetInt32();
        if(string.IsNullOrWhiteSpace(output)) { detail=ByteResponseDetail.BlankContent; throw new JsonException(); }
        if(Encoding.UTF8.GetByteCount(output)>65536) { detail=ByteResponseDetail.ContentTooLarge; throw new JsonException(); }
        if(output.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t'))) { detail=ByteResponseDetail.ControlContent; throw new JsonException(); }
        if(input<=0 || Math.Abs((long)input-promptTokens)>16) { detail=ByteResponseDetail.PromptTokenMismatch; throw new JsonException(); }
        if(completion<1 || completion>limit) { detail=ByteResponseDetail.CompletionTokenRange; throw new JsonException(); }
        if((long)input+completion>context) { detail=ByteResponseDetail.ContextTokenLimit; throw new JsonException(); }
        detail=ByteResponseDetail.TimingsShape;
        double? rate=null;
        if(root.TryGetProperty("timings",out var timings)&&timings.TryGetProperty("predicted_per_second",out var speed)&&
            speed.TryGetDouble(out var v)&&double.IsFinite(v)&&v>0) rate=v;
        detail=null;
        return new(1,"draft_unverified",Text:output,PromptTokens:input,CompletionTokens:completion,TokensPerSecond:rate);
    }
}
