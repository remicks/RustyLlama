using System.Text.Json;
using RustyLlama;

internal static class ByteResponseDiagnosticTests
{
    internal static void Run(Action<bool,string> check)
    {
        const string valid="""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"synthetic answer"}}],"usage":{"prompt_tokens":3,"completion_tokens":4},"timings":{"predicted_per_second":42}}""";
        void Reject(string json, ByteResponseDetail expected, int context=8192)
        {
            using var doc=JsonDocument.Parse(json);
            ByteResponseDetail? detail=null;
            bool rejected=false;
            try { _=ModelServer.ValidateByteResponse(doc.RootElement,3,256,context,ref detail); }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { rejected=true; }
            check(rejected && detail==expected,"Response detail: "+expected);
        }
        using (var doc=JsonDocument.Parse(valid))
        {
            ByteResponseDetail? detail=ByteResponseDetail.ChoicesShape;
            var result=ModelServer.ValidateByteResponse(doc.RootElement,3,256,8192,ref detail);
            check(result.Status=="draft_unverified"&& result.Text=="synthetic answer"&&result.PromptTokens==3&&result.CompletionTokens==4&&result.TokensPerSecond==42&&detail is null,"Valid response unchanged and clears detail");
        }
        Reject("{}",ByteResponseDetail.ChoicesShape);
        Reject("""{"choices":{}}""",ByteResponseDetail.ChoicesShape);
        Reject("""{"choices":[]}""",ByteResponseDetail.ChoiceCount);
        Reject(valid.Replace("\"finish_reason\":\"stop\"","\"finish_reason\":123"),ByteResponseDetail.FinishReasonShape);
        Reject(valid.Replace("\"stop\"","\"length\""),ByteResponseDetail.FinishLength);
        Reject(valid.Replace("\"stop\"","\"PRIVATE_RUNTIME_VALUE\""),ByteResponseDetail.FinishNotStop);
        Reject(valid.Replace("\"role\":\"assistant\"","\"role\":null"),ByteResponseDetail.AssistantRole);
        Reject(valid.Replace("\"role\":\"assistant\",",""),ByteResponseDetail.MessageShape);
        Reject(valid.Replace("\"role\":\"assistant\",","\"role\":\"assistant\",\"tool_calls\":null,"),ByteResponseDetail.ToolCalls);
        Reject(valid.Replace("\"synthetic answer\"","123"),ByteResponseDetail.ContentShape);
        Reject(valid.Replace("synthetic answer",""),ByteResponseDetail.BlankContent);
        Reject(valid.Replace("synthetic answer",new string('x',65537)),ByteResponseDetail.ContentTooLarge);
        Reject(valid.Replace("synthetic answer","synthetic\\u0001answer"),ByteResponseDetail.ControlContent);
        Reject(valid.Replace("\"prompt_tokens\":3","\"prompt_tokens\":\"bad\""),ByteResponseDetail.UsageShape);
        Reject(valid.Replace("\"prompt_tokens\":3","\"prompt_tokens\":20"),ByteResponseDetail.PromptTokenMismatch);
        Reject(valid.Replace("\"completion_tokens\":4","\"completion_tokens\":257"),ByteResponseDetail.CompletionTokenRange);
        Reject(valid,ByteResponseDetail.ContextTokenLimit,6);
        Reject(valid.Replace("\"timings\":{\"predicted_per_second\":42}","\"timings\":null"),ByteResponseDetail.TimingsShape);
        var old=new ManagedByteFailureDiagnostic("id","BYTE_CANCELLED","generation_transport",true,DateTimeOffset.UnixEpoch,"verified");
        var jsonOld=JsonSerializer.Serialize(old,ManagedJobPipe.Wire);
        check(!jsonOld.Contains("responseDetail"),"Old diagnostics omit optional detail");
        var jsonNew=JsonSerializer.Serialize(old with { ResponseDetail=ByteResponseDetail.FinishLength.ToString() },ManagedJobPipe.Wire);
        using var wire=JsonDocument.Parse(jsonNew);
        check(wire.RootElement.GetProperty("responseDetail").GetString()=="FinishLength" && wire.RootElement.GetProperty("reason").GetString()=="BYTE_CANCELLED","Wire preserves legacy reason plus fixed detail");
    }
}
