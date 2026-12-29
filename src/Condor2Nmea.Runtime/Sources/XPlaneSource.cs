using System.Net;
using System.Net.Sockets;
using System.Text;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Core.XPlane;

namespace Condor2Nmea.Runtime.Sources;

/// <summary>
/// Reads X-Plane 12 through its built-in UDP interface: subscribes to the datarefs and receives their values.
/// X-Plane forgets subscriptions when it is restarted, so they are renewed whenever it stays silent.
/// </summary>
public sealed class XPlaneSource : InputSource
{
    /// <summary>More aircraft than this are not read in detail (keeps the load on X-Plane small).</summary>
    private const int MaxTargets = 30;
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MissingCheck = TimeSpan.FromSeconds(5);

    private readonly XPlaneSettings _settings;
    private readonly Dictionary<int, XPlaneDataref> _subscriptions = new();
    private readonly HashSet<int> _received = new();
    private readonly HashSet<int> _slots = new();

    public XPlaneSource(XPlaneSettings settings, IInputSink sink)
        : base($"X-Plane ({settings.Host}:{settings.Port})", sink) => _settings = settings;

    public override async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Receive(token).ConfigureAwait(false);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Stats.SetState(ChannelState.Error, ex.Message);
                Stats.OnError(ex.Message);
                Sink.Log(MonitorDirection.Error, Stats.Name, ex.Message);
                await DelaySafe(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            }
        }
        Stats.SetState(ChannelState.Stopped);
    }

    private async Task Receive(CancellationToken token)
    {
        var address = await Resolve(_settings.Host, token).ConfigureAwait(false);
        var xplane = new IPEndPoint(address, _settings.Port);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        if (OperatingSystem.IsWindows())
        {
            // While X-Plane is not running Windows would report every request as "connection reset" on the next receive
            const int SIO_UDP_CONNRESET = -1744830452;
            udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null);
        }

        _subscriptions.Clear();
        _received.Clear();
        _slots.Clear();
        var initial = XPlaneDatarefs.OwnAircraft.AsEnumerable();
        if (_settings.Traffic)
            initial = initial.Concat(XPlaneDatarefs.TargetOverview);
        foreach (var d in initial)
            _subscriptions[d.Index] = d;

        Stats.SetState(ChannelState.Waiting, $"Warte auf X-Plane ({xplane})");
        Sink.Log(MonitorDirection.Info, Stats.Name, $"Frage X-Plane auf {xplane} ab");
        var lastData = DateTime.MinValue;
        var missingChecks = 0;
        Task<UdpReceiveResult>? receive = null;
        try
        {
            await Request(udp, xplane, _subscriptions.Values.ToList(), token).ConfigureAwait(false);
            var lastRequest = DateTime.UtcNow;
            while (!token.IsCancellationRequested)
            {
                receive ??= udp.ReceiveAsync(token).AsTask();
                await Task.WhenAny(receive, Task.Delay(500, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var now = DateTime.UtcNow;
                if (receive.IsCompleted)
                {
                    var packet = await receive.ConfigureAwait(false);
                    receive = null;
                    if (packet.RemoteEndPoint.Address.Equals(address) && XPlaneProtocol.ParseReply(packet.Buffer) is { Count: > 0 } values)
                    {
                        lastData = now;
                        var added = Handle(values, now);
                        if (added.Count > 0)
                            await Request(udp, xplane, added, token).ConfigureAwait(false);
                    }
                }

                if (now - lastData > Silence && now - lastRequest > Silence)
                {
                    lastRequest = now;
                    missingChecks = 0;
                    await Request(udp, xplane, _subscriptions.Values.ToList(), token).ConfigureAwait(false);
                }
                else if (missingChecks < 3 && now - lastRequest > MissingCheck)
                {
                    // single requests can get lost; datarefs that do not exist never answer, so give up after a while
                    lastRequest = now;
                    missingChecks++;
                    var missing = _subscriptions.Values.Where(d => !_received.Contains(d.Index)).ToList();
                    await Request(udp, xplane, missing, token).ConfigureAwait(false);
                    if (missingChecks == 3 && missing.Count > 0)
                        Sink.Log(MonitorDirection.Info, Stats.Name, "Von X-Plane nicht beantwortet: " +
                            string.Join(", ", missing.Select(d => XPlaneDatarefs.SplitElement(d.Path).Name).Distinct()));
                }
            }
        }
        finally
        {
            Unsubscribe(udp, xplane);
        }
    }

    /// <summary>Passes the values on. Returns the subscriptions for aircraft that appeared.</summary>
    private List<XPlaneDataref> Handle(List<(int Index, float Value)> values, DateTime now)
    {
        var added = new List<XPlaneDataref>();
        var text = new StringBuilder();
        foreach (var (index, value) in values)
        {
            if (!_subscriptions.TryGetValue(index, out var d) || !float.IsFinite(value))
                continue;
            _received.Add(index);
            text.Append(XPlaneProtocol.Line(d.Path, value)).Append('\n');

            if (d.Path == XPlaneDatarefs.TargetCount)
                for (var slot = 1; slot < Math.Min(value, XPlaneDatarefs.TargetSlots); slot++)
                    AddTarget(slot, added);
            else if (value != 0 && XPlaneDatarefs.SplitElement(d.Path) is (XPlaneDatarefs.TargetId, var used))
                AddTarget(used, added);
        }
        if (text.Length > 0)
        {
            Stats.OnMessage(now);
            Sink.OnXPlaneValues(text.ToString());
        }
        return added;
    }

    private void AddTarget(int slot, List<XPlaneDataref> added)
    {
        if (_slots.Count >= MaxTargets || !_slots.Add(slot))
            return;
        foreach (var d in XPlaneDatarefs.TargetDetails(slot))
        {
            _subscriptions[d.Index] = d;
            added.Add(d);
        }
    }

    private static async Task Request(UdpClient udp, IPEndPoint xplane, IReadOnlyList<XPlaneDataref> datarefs, CancellationToken token)
    {
        for (var i = 0; i < datarefs.Count; i++)
        {
            var d = datarefs[i];
            await udp.SendAsync(XPlaneProtocol.BuildRequest(d.Frequency, d.Index, d.Path), xplane, token).ConfigureAwait(false);
            if (i % 40 == 39)
                await Task.Delay(20, token).ConfigureAwait(false); // do not overrun X-Plane's receive buffer
        }
    }

    /// <summary>Otherwise X-Plane keeps sending to the closed port until it is restarted.</summary>
    private void Unsubscribe(UdpClient udp, IPEndPoint xplane)
    {
        try
        {
            var i = 0;
            foreach (var d in _subscriptions.Values.Where(d => _received.Contains(d.Index)))
            {
                udp.Send(XPlaneProtocol.BuildRequest(0, d.Index, d.Path), xplane);
                if (++i % 40 == 0)
                    Thread.Sleep(5);
            }
        }
        catch (Exception)
        {
            // X-Plane or the network is gone, nothing to end
        }
    }

    private static async Task<IPAddress> Resolve(string host, CancellationToken token)
    {
        host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        if (IPAddress.TryParse(host, out var ip))
            return ip;
        var found = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, token).ConfigureAwait(false);
        return found.FirstOrDefault() ?? throw new IOException($"Computer „{host}“ nicht gefunden");
    }
}
