using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Groundfly.Core;

// Test-only ablation at the wire boundary. The client still checks every
// proposal and click. After setup the model gets the same image, original
// request, frame number, receipts and its own action, but no occupied cells,
// page status, turn, result or local explanation for a rejected proposal.
sealed class ImageTrial(IRealtimeWire inner,Func<string,bool> withhold) : IRealtimeWire
{
    static readonly JsonSerializerOptions Json=new() { Encoder=JavaScriptEncoder.Create(UnicodeRanges.All) };
    public string? QwenModel => inner.QwenModel;
    public Task<string> ReceiveAsync(CancellationToken ct) => inner.ReceiveAsync(ct);

    public Task SendAsync(string json,CancellationToken ct)
    {
        var packet=JsonNode.Parse(json)!;
        if ((string?)packet["type"]=="conversation.item.create" && packet["item"] is { } item &&
            (string?)item["type"]=="message")
        {
            var input=item["content"]![0]!;
            var text=(string)input["text"]!;
            if (withhold(text))
            {
                var message=JsonNode.Parse(text)!.AsObject();
                if (!message.Remove("facts")) throw new InvalidOperationException("Missing observation");
                input["text"]=message.ToJsonString(Json);
                json=packet.ToJsonString();
            }
        }
        return inner.SendAsync(json,ct);
    }
}
