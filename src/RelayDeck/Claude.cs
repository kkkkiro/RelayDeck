using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RelayDeck;

internal sealed record Readout(Identity? User, List<WindowLimit> Limits, string? Error = null, bool LoginNeeded = false);
internal sealed record Claude(string Exe, string? Script = null)
{
    internal string QueryFolder { get; init; } = Path.Combine(Preferences.Root,"Query");
    internal ProcessWindowStyle TerminalStyle { get; init; } = ProcessWindowStyle.Normal;
    // No prompts, no tools, no transcript scanning. The CLI owns sign-in and network access.
    const string UsageRequest = """{"type":"control_request","request_id":"dashboard","request":{"subtype":"get_usage","skip_behaviors":true}}""";
    static readonly string[] UsageOptions = ["-p", "--input-format", "stream-json", "--output-format", "stream-json",
        "--verbose", "--safe-mode", "--no-session-persistence"];
    static readonly string[] Remove = [
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "ANTHROPIC_CUSTOM_HEADERS",
        "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_OAUTH_REFRESH_TOKEN", "CLAUDE_CODE_OAUTH_SCOPES",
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

    internal ProcessStartInfo Options(Profile? profile, string folder, bool background, params string[] arguments)
    {
        var p = new ProcessStartInfo(Exe) {
            UseShellExecute = false, WorkingDirectory = folder, CreateNoWindow = background,
            WindowStyle = background ? ProcessWindowStyle.Hidden : TerminalStyle,
            RedirectStandardOutput = background, RedirectStandardError = background, RedirectStandardInput = background
        };
        if (Script != null) p.ArgumentList.Add(Script);
        foreach (var argument in arguments) p.ArgumentList.Add(argument);
        foreach (var key in Remove) p.Environment.Remove(key);
        p.Environment.Remove("CLAUDE_CONFIG_DIR");
        if (profile != null) p.Environment["CLAUDE_CONFIG_DIR"] = profile.Directory;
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

    // The Desktop helper hands control to the app and exits. It never owns a coding session.
    public async Task OpenDesktop(Profile profile,string folder,Guid? session,CancellationToken token)
    {
        if(!Directory.Exists(folder) || !Directory.Exists(profile.Directory))throw new DirectoryNotFoundException();
        string[] args=session is Guid id ? ["--desktop","--resume",id.ToString("D")] : ["--desktop"];
        // Claude rejects --desktop when stdout is redirected. CREATE_NO_WINDOW gives the
        // console executable its own invisible console, with no pipes or interactive shell.
        var start=Options(profile,folder,false,args);
        start.CreateNoWindow=true;
        start.WindowStyle=ProcessWindowStyle.Hidden;
        start.Environment["DISABLE_AUTOUPDATER"]="1";
        start.Environment["DISABLE_TELEMETRY"]="1";
        start.Environment["DISABLE_ERROR_REPORTING"]="1";
        token.ThrowIfCancellationRequested();
        using var helper=Process.Start(start) ?? throw new IOException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(22));
        try { await helper.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch(OperationCanceledException)
        {
            // Never terminate the Desktop app, even if the launcher times out.
            try { if(!helper.HasExited)helper.Kill(); } catch(InvalidOperationException){} catch(System.ComponentModel.Win32Exception){}
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Claude Desktop의 응답이 늦습니다. 앱에서 작업이 열렸는지 확인하세요.");
        }
        if(helper.ExitCode!=0)
            throw new InvalidOperationException("Claude Desktop을 열지 못했습니다. 앱 설치와 로그인, Claude Code 2.1.285 이상 여부를 확인하세요. 기존 대화가 열려 있으면 먼저 닫아 주세요.");
    }

    async Task<string> Read(Profile? profile, string? stdin, string[] args, CancellationToken token)
    {
        var cwd = QueryFolder;
        Directory.CreateDirectory(cwd);
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = Options(profile,cwd,true,args) };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(22));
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
            var limits = UsageLimits.Parse(raw);
            return limits.Count == 0 ? auth with { Error = "한도 응답 없음 · 터미널에서 /usage 확인" } : auth with { Limits = limits };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(auth?.User, [], "조회 시간 초과 · 다시 시도하세요."); }
        catch (Exception) when (!token.IsCancellationRequested) { return new(auth?.User, [], "조회 실패 · CLI와 네트워크를 확인하세요."); }
    }

    public Task Login(Profile p,Action<string> open,Action failed,CancellationToken token)
    {
        string cwd = QueryFolder;
        Directory.CreateDirectory(cwd);
        return BrowserLogin.Run(Options(p,cwd,true,"auth","login"),open,failed,token);
    }

    public Process Open(Profile p, string folder, params string[] arguments)
    {
        if (!Directory.Exists(folder) || !Directory.Exists(p.Directory)) throw new DirectoryNotFoundException();
        return Process.Start(Options(p, folder, false, arguments)) ?? throw new IOException();
    }
}
