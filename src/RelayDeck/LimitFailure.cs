using System.Text.Json;

namespace RelayDeck;

// Claude can flush API metadata after the corresponding assistant message.
// Only conversation messages and queued prompts establish the order of turns.
internal sealed record LimitFailure(Guid Message,string Model)
{
    public static LimitFailure? Latest(Conversation session,string prompt="")
    {
        if(!session.Locate())return null;
        using var stream=new FileStream(session.FileName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        const int max=1024*1024;
        if(stream.Length>max)stream.Seek(-max,SeekOrigin.End);
        using var reader=new StreamReader(stream);
        if(stream.Position>0)reader.ReadLine();
        Guid? failed=null;
        string model="",latestPrompt="";
        while(reader.ReadLine() is {} line)
        {
            if(string.IsNullOrWhiteSpace(line))continue;
            using var doc=JsonDocument.Parse(line);
            var item=doc.RootElement;
            var type=item.Str("type");
            if(type is not ("assistant" or "user" or "api-request" or "queue-operation"))continue;
            if(!Guid.TryParse(item.Str("sessionId"),out var id) || id!=session.Id)return null;
            if(type=="api-request")
            {
                model=item.Field("params").Str("model");
                continue;
            }
            failed=null;
            if(type=="user" && item.Str("promptId") is {Length:>0} turn)latestPrompt=turn;
            if(type=="assistant" && item.Str("error")=="rate_limit" &&
                item.Field("isSidechain").ValueKind!=JsonValueKind.True &&
                item.Field("isApiErrorMessage").ValueKind==JsonValueKind.True &&
                item.Field("apiErrorIsTransient").ValueKind!=JsonValueKind.True &&
                Guid.TryParse(item.Str("uuid"),out var message))
                failed=message;
        }
        if(prompt!="" && latestPrompt!="" && prompt!=latestPrompt)return null;
        return failed is {} uuid ? new(uuid,model) : null;
    }
}
