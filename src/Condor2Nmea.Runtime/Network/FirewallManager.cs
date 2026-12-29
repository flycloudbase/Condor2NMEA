using System.Diagnostics;
using System.Text.Json;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Runtime.Elevation;

namespace Condor2Nmea.Runtime.Network;

/// <summary>Category of a Windows network ("Öffentlich", "Privat", "Domäne").</summary>
public sealed record NetworkProfileInfo(string InterfaceAlias, string Category)
{
    public bool IsPublic => Category.Equals("Public", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the Windows firewall does with incoming connections to the TCP outputs.</summary>
public sealed record FirewallStatus(IReadOnlyList<int> AllowedPorts, int BlockRules, IReadOnlyList<NetworkProfileInfo> Profiles)
{
    public static readonly FirewallStatus Unknown = new(Array.Empty<int>(), 0, Array.Empty<NetworkProfileInfo>());

    public IReadOnlyList<int> MissingPorts(IEnumerable<int> ports) => ports.Where(p => !AllowedPorts.Contains(p)).Distinct().ToList();

    /// <summary>All ports allowed by our own rule and no block rule for this program (Windows prefers block rules).</summary>
    public bool Allows(IEnumerable<int> ports) => MissingPorts(ports).Count == 0 && BlockRules == 0;

    public NetworkProfileInfo? ProfileOf(string interfaceAlias) =>
        Profiles.FirstOrDefault(p => p.InterfaceAlias.Equals(interfaceAlias, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Checks and creates the firewall rule that lets a phone or tablet in the WLAN connect to the TCP outputs.
/// <list type="bullet">
/// <item>Own rule: group = name of the program, inbound TCP on the output ports, all network profiles (also „Öffentlich“).</item>
/// <item>When the user dismissed Windows' first „Zugriff zulassen“ question, Windows created block rules for the
/// program. Block rules beat allow rules, so the fix removes them.</item>
/// </list>
/// Reading works without administrator rights; changing asks once (UAC).
/// </summary>
public static class FirewallManager
{
    public static string RuleGroup => Product.Name;
    public static string RuleName => Product.Name + " - Flugcomputer im Netzwerk";

    public static string ProgramPath => Environment.ProcessPath ?? "";

    public static string BuildCheckScript(string programPath) => $$"""
        $ErrorActionPreference = 'SilentlyContinue'
        $ports = @()
        foreach ($r in @(Get-NetFirewallRule -Group '{{RuleGroup}}' | Where-Object { "$($_.Enabled)" -eq 'True' -and "$($_.Direction)" -eq 'Inbound' -and "$($_.Action)" -eq 'Allow' })) {
          $f = $r | Get-NetFirewallPortFilter
          if ("$($f.Protocol)" -eq 'TCP') { $ports += @($f.LocalPort | ForEach-Object { "$_" }) }
        }
        $block = @(Get-NetFirewallApplicationFilter -Program {{ElevatedRunner.PsQuote(programPath)}} | Get-NetFirewallRule | Where-Object { "$($_.Enabled)" -eq 'True' -and "$($_.Direction)" -eq 'Inbound' -and "$($_.Action)" -eq 'Block' }).Count
        $profiles = @(Get-NetConnectionProfile | ForEach-Object { [pscustomobject]@{ Alias = "$($_.InterfaceAlias)"; Category = "$($_.NetworkCategory)" } })
        [pscustomobject]@{ Ports = @($ports); Block = $block; Profiles = @($profiles) } | ConvertTo-Json -Compress -Depth 4
        """;

    public static string BuildFixScript(IEnumerable<int> ports, string programPath) => $$"""
        $ErrorActionPreference = 'Stop'
        Get-NetFirewallRule -Group '{{RuleGroup}}' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        New-NetFirewallRule -DisplayName '{{RuleName}}' -Group '{{RuleGroup}}' -Direction Inbound -Action Allow -Protocol TCP -LocalPort {{string.Join(",", ports.Distinct().OrderBy(p => p))}} -Profile Any | Out-Null
        Get-NetFirewallApplicationFilter -Program {{ElevatedRunner.PsQuote(programPath)}} -ErrorAction SilentlyContinue | Get-NetFirewallRule | Where-Object { "$($_.Direction)" -eq 'Inbound' -and "$($_.Action)" -eq 'Block' } | Remove-NetFirewallRule
        'OK'
        exit 0
        """;

    /// <summary>Parses the JSON of <see cref="BuildCheckScript"/>. Single values and arrays are both accepted.</summary>
    public static FirewallStatus ParseStatus(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var ports = new List<int>();
        foreach (var item in Items(root, "Ports"))
            foreach (var part in item.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var range = part.Split('-');
                if (range.Length == 2 && int.TryParse(range[0], out var lo) && int.TryParse(range[1], out var hi) && hi - lo < 70000)
                    ports.AddRange(Enumerable.Range(lo, hi - lo + 1));
                else if (int.TryParse(part, out var p))
                    ports.Add(p);
            }
        var block = root.TryGetProperty("Block", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : 0;
        var profiles = Items(root, "Profiles")
            .Where(p => p.ValueKind == JsonValueKind.Object)
            .Select(p => new NetworkProfileInfo(
                p.TryGetProperty("Alias", out var a) ? a.ToString() : "",
                p.TryGetProperty("Category", out var c) ? c.ToString() : ""))
            .ToList();
        return new FirewallStatus(ports.Distinct().ToList(), block, profiles);

        static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
            !root.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? Enumerable.Empty<JsonElement>()
            : v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList()
            : new[] { v };
    }

    /// <summary>Reads the firewall state (no administrator rights). Null if PowerShell could not answer.</summary>
    public static async Task<FirewallStatus?> CheckAsync(CancellationToken token = default)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            // -EncodedCommand avoids every quoting problem of a multi-line script on the command line
            var script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + BuildCheckScript(ProgramPath);
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                         Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null)
                return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var output = await p.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var json = output.Trim();
            var start = json.IndexOf('{');
            return start < 0 ? null : ParseStatus(json[start..]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Creates the rule for <paramref name="ports"/> and removes block rules (one UAC prompt).</summary>
    /// <exception cref="OperationCanceledException">The user declined the UAC prompt.</exception>
    public static async Task FixAsync(IEnumerable<int> ports, CancellationToken token = default)
    {
        ElevatedResult result;
        try
        {
            result = await ElevatedRunner.RunPowerShellAsync(BuildFixScript(ports, ProgramPath), TimeSpan.FromMinutes(1), token)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("Die Firewall-Regel konnte nicht angelegt werden (keine Antwort).");
        }
        if (result.ExitCode != 0 || !result.Output.Contains("OK", StringComparison.Ordinal))
            throw new InvalidOperationException("Die Firewall-Regel konnte nicht angelegt werden: " + result.Output.Trim());
    }
}
