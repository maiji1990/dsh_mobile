namespace DshMobile.Runtime.Guest;

/// <summary>Advisory only. Never used to select a provider or to grant permission.</summary>
public sealed record GuestSandboxProbe(string Bubblewrap, string Landlock)
{
    // Load the same packages as the installed Linux provider, without resolving from the workspace.
    internal const string Script = """
        import { spawnSync } from 'node:child_process';
        const root = 'file:///opt/dshapp/runtime/node_modules/@deepseek-ai/';
        function classify(e) {
          return ({ENOENT:'missing', EACCES:'denied', EPERM:'denied', ETIMEDOUT:'timeout',
            ERR_MODULE_NOT_FOUND:'module', MODULE_NOT_FOUND:'module'})[e?.code] ?? 'error';
        }
        async function check(backend) {
          try {
            const bw = backend === 'bwrap';
            const launcher = bw ? '/usr/bin/bwrap' : (await import(root+'node-addon-system/lib/index.js')).launcherPath();
            const args = bw ? [...(await import(root+'dsh-util-bwrap/lib/index.js')).bwrapProfileArgs(
              {mode:'read-only',workspaceRoot:'/'}),'--','true'] : ['--probe'];
            const p = spawnSync(launcher,args,{encoding:'utf8',timeout:5000,maxBuffer:16384,
              env:{PATH:'/usr/local/bin:/usr/bin:/bin',LANG:'C'}});
            if (p.error) return classify(p.error);
            if (p.signal) return p.signal === 'SIGSYS' ? 'sigsys' : 'signal';
            if (p.status !== 0) {
              if (/not implemented|not supported|unsupported|ENOSYS/i.test(p.stderr)) return 'unsupported';
              if (/permission denied|operation not permitted/i.test(p.stderr)) return 'denied';
              return 'rejected';
            }
            return !bw && /partially enforced/.test(p.stdout) ? 'partial' : 'full';
          } catch(e) { return classify(e); }
        }
        console.log('DSH_SANDBOX_V1 '+await check('bwrap')+' '+await check('landlock'));
        """;

    public static async Task<GuestSandboxProbe> CheckAsync(IGuestProcess process, CancellationToken ct)
    {
        var result = await process.ExecuteAsync("/usr/local/bin/node",
            ["--input-type=module", "-e", Script],
            new GuestExecutionOptions(Environment: new Dictionary<string, string> { ["NODE_OPTIONS"] = "", ["NODE_PATH"] = "" },
                Timeout: TimeSpan.FromSeconds(18), MaxOutputLines: 8), ct).ConfigureAwait(false);
        return Parse(result);
    }

    internal static GuestSandboxProbe Parse(GuestProcessResult result)
    {
        static bool Known(string s) => s is "full" or "missing" or "module" or "denied" or "timeout" or "signal"
            or "sigsys" or "unsupported" or "error" or "rejected";
        if (result.Error?.StartsWith(ProotGuestProcess.Timeout, StringComparison.Ordinal) == true)
            return new("timeout", "timeout");
        var rows = result.Output.Split('\n').Where(s => s.StartsWith("DSH_SANDBOX_V1 ", StringComparison.Ordinal)).ToArray();
        if (result.Ok && result.ExitCode == 0 && rows.Length == 1 &&
            rows[0].TrimEnd('\r').Split(' ') is [_, var bw, var ll] && Known(bw) && (Known(ll) || ll == "partial"))
            return new(bw, ll);
        return new("error", "error");
    }

    public string Code => Bubblewrap == "full" ? "BWRAP_OK" : Landlock switch
    {
        "full" => "LANDLOCK_OK",
        "partial" => "LANDLOCK_PARTIAL",
        _ when Bubblewrap is "error" or "timeout" || Landlock is "error" or "timeout" => "SANDBOX_UNKNOWN",
        _ => "SANDBOX_UNAVAILABLE"
    };
}
