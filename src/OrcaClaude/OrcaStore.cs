using System.Text;
using System.Text.Json;

namespace RelayDeck;

// Shared by RelayDeck, which writes the account list, and the launcher that Orca starts instead of Claude Code.
// The files hold account names, folders and remaining limits. They never hold a token or conversation text.
internal sealed record OrcaLimit(string Name,double Left,DateTimeOffset? Resets,bool Common=true)
{
    // A window that has reset since the last check is full again.
    public double At(DateTimeOffset now)=>Resets is {} end && end<=now ? 100 : Left;
}
internal sealed record OrcaAccount(string Id,string Name,string Home,List<OrcaLimit> Limits,DateTimeOffset? Checked,
    string? Login=null, // Where the sign-in is kept, if not in Home. Home is then one of the folders OrcaHome prepares.
    bool Hidden=false) // No longer offered, but sessions that started on it still use its folder.
{
    public double? Left(DateTimeOffset now)
    {
        var common=Limits.Where(l=>l.Common).ToArray();
        return common.Length==0 ? null : common.Min(l=>l.At(now));
    }
}
internal sealed record OrcaState(int Version,string Claude,string? Script,List<OrcaAccount> Accounts,string? App=null);

internal sealed class OrcaStore(string root)
{
    internal const string Auto="auto",Launcher="relaydeck-claude.exe";
    // Sent when a session continues on another account after a limit, here and in RelayDeck's own terminals.
    public const string ContinuePrompt =
        "방금 사용 한도로 중단된 작업을 같은 세션에서 이어서 진행하세요. 직전 요청과 현재 파일, 실행 결과를 확인해 " +
        "이미 끝낸 일은 반복하지 마세요. 실행 결과가 불분명한 결제, 게시, 삭제 등 되돌리기 어려운 작업은 " +
        "재시도하지 말고 사용자에게 확인하세요. 남은 요청이 없다면 중단하고 알려주세요.";
    static readonly JsonSerializerOptions Format=new(JsonSerializerDefaults.Web) {WriteIndented=true,
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    public string Root=>root;
    public string AccountsFile=>Path.Combine(root,"accounts.json");
    public string ChoiceFile=>Path.Combine(root,"choice.json");
    string SessionFile(Guid id)=>Path.Combine(root,"sessions",id.ToString("D")+".txt");

    public static void Write(string path,string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,text,new UTF8Encoding(false));
            for(int retry=0;;retry++)
            {
                try {File.Move(temp,path,true);break;}
                catch(Exception e) when(retry<5 && e is IOException or UnauthorizedAccessException){Thread.Sleep(10<<retry);}
            }
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    public OrcaState? Load()
    {
        try
        {
            var state=JsonSerializer.Deserialize<OrcaState>(File.ReadAllText(AccountsFile),Format);
            return state is {Version:1,Claude.Length:>0,Accounts:not null} && state.Accounts.All(a=>a is
                {Id.Length:>0,Name:not null,Limits:not null} && Path.IsPathFullyQualified(a.Home??"")) ? state : null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    public bool Save(OrcaState state)
    {
        string text=JsonSerializer.Serialize(state,Format);
        try {if(File.ReadAllText(AccountsFile)==text)return false;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        Write(AccountsFile,text);
        return true;
    }

    public string Choice
    {
        get
        {
            try
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(ChoiceFile));
                return doc.RootElement.TryGetProperty("next",out var next) && next.GetString() is {Length:>0} id ? id : Auto;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return Auto;}
        }
        set=>Write(ChoiceFile,JsonSerializer.Serialize(new {next=value,autoSwitch=AutoSwitch},Format));
    }
    // On unless it was turned off in Orca's panel.
    public bool AutoSwitch
    {
        get
        {
            try
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(ChoiceFile));
                return !doc.RootElement.TryGetProperty("autoSwitch",out var on) || on.ValueKind!=JsonValueKind.False;
            }
            catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return true;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return false;}
        }
    }
    // The session a launcher should reopen, written just before it is signalled. /clear can have replaced the one it started.
    string MoveFile(int launcher)=>Path.Combine(root,"moves",launcher+".txt");
    public void Move(int launcher,Guid session)=>Write(MoveFile(launcher),session.ToString("D"));
    public Guid? TakeMove(int launcher)
    {
        try
        {
            string text=File.ReadAllText(MoveFile(launcher));
            File.Delete(MoveFile(launcher));
            return Guid.TryParse(text,out var id) ? id : null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }
    public string HomeOf(string account)=>Path.Combine(root,"homes",account);
    public string HooksFolder=>Path.Combine(root,"claude-plugin");
    internal static string RestartSignal(int launcher)=>@"Local\RelayDeckOrca-"+launcher;

    public string? Bound(Guid id)
    {
        try {return File.ReadAllText(SessionFile(id)).Trim() is {Length:>0} account ? account : null;}
        catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return null;}
    }
    public void Bind(Guid id,string account)=>Write(SessionFile(id),account);

    static bool Ready(OrcaAccount a)=>!a.Hidden && File.Exists(Path.Combine(a.Login ?? a.Home,".credentials.json"));

    // A chosen account is used even when its limit is low. Auto takes the most room, then the earliest reset.
    // Accounts whose limits are unknown come after every account that is known to have room.
    public static OrcaAccount? Pick(OrcaState state,string choice,DateTimeOffset now)
    {
        if(choice!=Auto && state.Accounts.FirstOrDefault(a=>a.Id==choice) is {} chosen && Ready(chosen))return chosen;
        return state.Accounts.Where(Ready).OrderByDescending(a=>a.Left(now) ?? 0.5)
            .ThenBy(a=>a.Limits.Where(l=>l.Common && l.Resets>now).Min(l=>l.Resets) ?? DateTimeOffset.MaxValue).FirstOrDefault();
    }
}
