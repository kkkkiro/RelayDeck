using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RelayDeck;

// Claude Code posts its hook input here over loopback, because starting a helper process for
// every tool call costs far more than a request to a dashboard that is already running.
// The request body is parsed in memory and dropped. It is never logged or written to disk.
internal sealed class GuideServer : IDisposable
{
    const int MaxBody=32*1024*1024;
    static readonly byte[] Nothing="{}"u8.ToArray();
    readonly HttpListener listener;
    readonly ModelGuides guides;
    readonly Func<bool> enabled;
    readonly string path;
    long requests,contexts,prompts;

    public string Url { get; }
    // Counts only, for the guide window. No session or content is remembered here.
    public (long Requests,long Contexts,long Prompts) Served=>
        (Interlocked.Read(ref requests),Interlocked.Read(ref contexts),Interlocked.Read(ref prompts));

    GuideServer(HttpListener listener,string url,ModelGuides guides,Func<bool> enabled)
    {
        this.listener=listener;
        this.guides=guides;
        this.enabled=enabled;
        Url=url;
        path=new Uri(url).AbsolutePath;
        _=Accept();
    }

    static int FreePort()
    {
        var probe=new TcpListener(IPAddress.Loopback,0);
        probe.Start();
        try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }
    }

    // An address this class made: loopback, a port and a 48-digit path token.
    internal static bool Own(string? url)=>url!=null &&
        System.Text.RegularExpressions.Regex.IsMatch(url,@"^http://127\.0\.0\.1:[1-9]\d{3,4}/[0-9a-f]{48}/hook\z");

    // Loopback only, on a port and a path token chosen at random. A Desktop session keeps the address it
    // started with, so the dashboard asks for its last one again and gets a new one only if that port is taken.
    public static GuideServer Start(ModelGuides guides,Func<bool>? enabled=null,string? last=null)
    {
        string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        for(int attempt=Own(last) ? -1 : 0;;attempt++)
        {
            string prefix=attempt<0 ? last![..^4] : $"http://127.0.0.1:{FreePort()}/{token}/";
            var listener=new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
                return new(listener,prefix+"hook",guides,enabled ?? (()=>true));
            }
            catch(HttpListenerException) when(attempt<4) { listener.Close(); } // The port was taken in between.
        }
    }

    async Task Accept()
    {
        try
        {
            while(listener.IsListening)
            {
                var context=await listener.GetContextAsync().ConfigureAwait(false);
                _=Task.Run(()=>Handle(context));
            }
        }
        catch(Exception e) when(e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
    }

    static async Task<byte[]?> Body(HttpListenerRequest request,CancellationToken token)
    {
        if(request.ContentLength64>MaxBody)return null;
        using var buffer=new MemoryStream(request.ContentLength64>0 ? (int)request.ContentLength64 : 16*1024);
        var chunk=new byte[81920];
        int read;
        while((read=await request.InputStream.ReadAsync(chunk,token).ConfigureAwait(false))>0)
        {
            if(buffer.Length+read>MaxBody)return null;
            buffer.Write(chunk,0,read);
        }
        return buffer.ToArray();
    }

    async Task Handle(HttpListenerContext context)
    {
        int status=200;
        byte[] answer=Nothing;
        try
        {
            var request=context.Request;
            if(request.Url?.AbsolutePath!=path)status=404;
            else if(request.HttpMethod!="POST")status=405;
            else
            {
                Interlocked.Increment(ref requests);
                // The wait is bounded here as well, in case the listener's own read does not watch the token.
                using var time=new CancellationTokenSource(2500);
                if(enabled() && await Body(request,time.Token).WaitAsync(time.Token).ConfigureAwait(false) is {} body)
                {
                    using var input=JsonDocument.Parse(body);
                    var reply=guides.Reply(input.RootElement);
                    if(reply.Context)Interlocked.Increment(ref contexts);
                    if(reply.Prompt)Interlocked.Increment(ref prompts);
                    answer=Encoding.UTF8.GetBytes(reply.Json);
                }
            }
        }
        catch(Exception) { answer=Nothing; } // Any failure answers {} so the session is never held up.
        try
        {
            var response=context.Response;
            response.StatusCode=status;
            response.ContentType="application/json";
            response.ContentLength64=status==200 ? answer.Length : 0;
            if(status==200)await response.OutputStream.WriteAsync(answer).ConfigureAwait(false);
            response.Close();
        }
        catch(Exception) { try { context.Response.Abort(); } catch(Exception) { } }
    }

    public void Dispose()
    {
        try { listener.Close(); }
        catch(Exception e) when(e is HttpListenerException or ObjectDisposedException) { }
    }
}
