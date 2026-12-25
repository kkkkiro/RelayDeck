using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RelayDeck;

internal sealed record Readout(Identity? User, List<WindowLimit> Limits, string? Error = null, bool LoginNeeded = false,
    List<ResetGrant>? Grants = null,DateTimeOffset? DesktopReading=null,DateTimeOffset? WebReading=null);
internal sealed record Claude(string Exe, string? Script = null)
{
    internal string QueryFolder { get; init; } = Path.Combine(Preferences.Root,"Query");
    // No prompts, no tools, no transcript scanning. The CLI owns sign-in and network access.
    const string UsageRequest = """{"type":"control_request","request_id":"dashboard","request":{"subtype":"get_usage","skip_behaviors":true}}""";
    static readonly string[] UsageOptions = ["-p", "--input-format", "stream-json", "--output-format", "stream-json",
        "--verbose", "--safe-mode", "--no-session-persistence"];
    static readonly string[] Remove = [
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "ANTHROPIC_CUSTOM_HEADERS",
        "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_OAUTH_REFRESH_TOKEN", "CLAUDE_CODE_OAUTH_SCOPES",
        "CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR", "CLAUDE_CODE_API_KEY_FILE_DESCRIPTOR", "ANTHROPIC_API_KEY_FILE_DESCRIPTOR",
        "CLAUDE_CODE_PROJECT_DIR_NAME", "CLAUDE_CODE_USE_MANTLE", "CLAUDE_CODE_USE_ANTHROPIC_GOOGLE_CLOUD",
        "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "CLAUDE_CODE_USE_ANTHROPIC_AWS",
        "CLAUDE_CODE_USE_GATEWAY", "ANTHROPIC_PROFILE", "ANTHROPIC_CONFIG_DIR", "CLAUDE_CODE_PROFILE",
        "CLAUDE_CODE_API_KEY_HELPER_TTL_MS", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SESSION_ID",
        "CLAUDE_CODE_SIMPLE", "CLAUDE_CODE_SUBPROCESS", "CLAUDECODE", "CLAUDE_CODE_SSE_PORT", "CLAUDE_CODE_SESSION_ACCESS_TOKEN"
    ];

    public static Claude? Resolve(string selected)
    {
        if (!string.IsNullOrWhiteSpace(selected))
            return Path.IsPathFullyQualified(selected) && Path.GetExtension(selected).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                && File.Exists(selected) ? new(selected) : null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<string?> {
            Path.Combine(home, ".local", "bin"),
            Environment.GetEnvironmentVariable("NVM_SYMLINK"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links")
        };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        var dirs = candidates.Select(d => d?.Trim().Trim('"') ?? "").Where(d => Path.IsPathFullyQualified(d))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var dir in dirs)
        {
            var direct = Path.Combine(dir, "claude.exe");
            if (File.Exists(direct)) return new(direct);
            var npm = Path.Combine(dir, "node_modules", "@anthropic-ai", "claude-code");
            var native = Path.Combine(npm, "bin", "claude.exe");
            if (File.Exists(native)) return new(native);
            var script = Path.Combine(npm, "cli.js");
            if (File.Exists(script))
            {
                var node = dirs.Select(d => Path.Combine(d,"node.exe")).FirstOrDefault(File.Exists);
                if (node != null) return new(node, script);
            }
        }
        return null;
    }

    // Desktop and CLI must start with the same account. Keep this process-local so
    // two Desktop windows (and their independently launched SDKs) can coexist.
    internal static void SetAccount(ProcessStartInfo start,string? config)
    {
        foreach(var key in Remove)start.Environment.Remove(key);
        if(config==null)start.Environment.Remove("CLAUDE_CONFIG_DIR");
        else start.Environment["CLAUDE_CONFIG_DIR"]=config;
    }

    internal ProcessStartInfo Options(Profile? profile, string folder, bool background, params string[] arguments)
    {
        var p = new ProcessStartInfo(Exe) {
            UseShellExecute = false, WorkingDirectory = folder, CreateNoWindow = background,
            RedirectStandardOutput = background, RedirectStandardError = background, RedirectStandardInput = background
        };
        if (Script != null) p.ArgumentList.Add(Script);
        foreach (var argument in arguments) p.ArgumentList.Add(argument);
        SetAccount(p,profile?.Directory);
        if (background)
        {
            p.StandardInputEncoding = new UTF8Encoding(false);
            p.StandardOutputEncoding = new UTF8Encoding(false);
            p.StandardErrorEncoding = new UTF8Encoding(false);
            p.Environment["DISABLE_AUTOUPDATER"] = "1";
            p.Environment["DISABLE_TELEMETRY"] = "1";
            p.Environment["DISABLE_ERROR_REPORTING"] = "1";
        }
        return p;
    }

    // Only terminate a child we started specifically for a read. Login and coding terminals keep running.
    async Task<string> Read(Profile? profile, string? stdin, string[] args, CancellationToken token, int seconds = 22)
    {
        var cwd = QueryFolder;
        Directory.CreateDirectory(cwd);
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = Options(profile, cwd, true, args) };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        if (!process.Start()) throw new IOException("CLI 시작 실패");
        using var registration = cts.Token.Register(() => {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            if (stdin != null) await process.StandardInput.WriteLineAsync(stdin.AsMemory(), cts.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            return output.Trim();
        }
        catch
        {
            cts.Cancel();
            throw;
        }
    }

    public async Task<string> Version(CancellationToken token)
    {
        var text = await Read(null, null, ["--version"], token);
        var v = text.Split(' ')[0];
        return System.Version.TryParse(v, out _) ? v : "";
    }

    public async Task<Readout> Check(Profile p, CancellationToken token)
    {
        if (!Directory.Exists(p.Directory)) return new(null, [], "설정 폴더를 찾을 수 없습니다.");
        var text = await Read(p, null, ["auth", "status"], token);
        using var doc = JsonDocument.Parse(text);
        var status = doc.RootElement;
        string actual = status.Str("configDirectory");
        if (actual.Length > 0 && !Preferences.Same(actual, p.Directory))
            return new(null, [], "설정 경로가 다릅니다. Claude Code를 확인하세요.");
        if (status.Field("loggedIn").ValueKind == JsonValueKind.False) return new(null, [], "로그인이 필요합니다.", true);
        if (status.Field("loggedIn").ValueKind != JsonValueKind.True) return new(null, [], "로그인 상태를 확인할 수 없습니다.");
        if (!status.Str("authMethod").Equals("claude.ai", StringComparison.OrdinalIgnoreCase))
            return new(null, [], "Claude 구독 계정으로 로그인하세요.", true);
        return new(new(status.Str("email"), status.Str("subscriptionType"), status.Str("orgId")), []);
    }

    public async Task<Readout> Fetch(Profile p, CancellationToken token)
    {
        Readout? auth = null;
        try
        {
            auth = await Check(p, token);
            if (auth.User == null) return auth;
            string raw = await Read(p, UsageRequest, UsageOptions, token);
            var limits = UsageLimits.Parse(raw,out var grants);
            return auth with { Limits=limits, Grants=grants, Error=limits.Count==0 ? "한도 응답 없음 · 터미널에서 /usage 확인" : null };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(auth?.User, [], "조회 시간 초과 · 다시 시도하세요."); }
        catch (Exception) when (!token.IsCancellationRequested) { return new(auth?.User, [], "조회 실패 · CLI와 네트워크를 확인하세요."); }
    }

    // One question to a model, answered in the shape of the schema. No tools, no MCP servers, nothing of the
    // person's own setup (CLAUDE.md, plugins, hooks) and no saved session: the model can only read and answer.
    // Null when there was no usable answer.
    public async Task<JsonElement?> Ask(Profile p,string model,string system,string question,string schema,CancellationToken token)
    {
        string raw = await Read(p, question, ["-p", "--model", model, "--safe-mode", "--tools", "", "--strict-mcp-config",
            "--no-session-persistence", "--output-format", "json", "--system-prompt", system, "--json-schema", schema], token, 180);
        string last = raw.Split('\n').LastOrDefault(line => line.TrimStart().StartsWith('{')) ?? "";
        try
        {
            using var doc = JsonDocument.Parse(last);
            var answer = doc.RootElement;
            return answer.Field("is_error").ValueKind == JsonValueKind.False && answer.Field("structured_output").ValueKind == JsonValueKind.Object
                ? answer.Field("structured_output").Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    public Task Login(Profile p,Action<string> open,Action failed,CancellationToken token)
    {
        string cwd = QueryFolder;
        Directory.CreateDirectory(cwd);
        return BrowserLogin.Run(Options(p,cwd,false,"auth","login"),open,failed,token);
    }

    public Process Open(Profile p, string folder, params string[] arguments)
    {
        if (!Directory.Exists(folder) || !Directory.Exists(p.Directory)) throw new DirectoryNotFoundException();
        return Process.Start(Options(p, folder, false, arguments)) ?? throw new IOException();
    }
}
