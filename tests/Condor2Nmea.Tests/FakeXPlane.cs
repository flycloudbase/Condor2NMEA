using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Condor2Nmea.Core.XPlane;

namespace Condor2Nmea.Tests;

/// <summary>Answers RREF requests like X-Plane: little endian, values bundled, sent back to the address of the request.</summary>
internal sealed class FakeXPlane : IDisposable
{
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly Dictionary<int, (string Path, int Hz, DateTime Next, IPEndPoint To)> _subscriptions = new();

    public FakeXPlane(int port = 0)
    {
        _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        _ = Receive();
        _ = Send();
    }

    public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    public int SubscriptionCount { get { lock (_lock) return _subscriptions.Count; } }

    /// <summary>Datarefs that exist; others are never answered.</summary>
    public Dictionary<string, Func<double>> Values { get; } = new();

    public void Set(string path, double value) { lock (_lock) Values[path] = () => value; }

    public void SetText(string path, string text, int length, int offset = 0)
    {
        for (var i = 0; i < length; i++)
            Set($"{path}[{offset + i}]", i < text.Length ? text[i] : 0);
    }

    private async Task Receive()
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(_cts.Token); }
            catch (Exception) { return; }
            if (r.Buffer.Length != 413 || Encoding.ASCII.GetString(r.Buffer, 0, 5) != "RREF\0")
                continue;
            var hz = BinaryPrimitives.ReadInt32LittleEndian(r.Buffer.AsSpan(5));
            var index = BinaryPrimitives.ReadInt32LittleEndian(r.Buffer.AsSpan(9));
            var path = Encoding.ASCII.GetString(r.Buffer, 13, 400).Split('\0')[0];
            lock (_lock)
            {
                if (hz == 0) _subscriptions.Remove(index);
                else _subscriptions[index] = (path, hz, default, r.RemoteEndPoint);
            }
        }
    }

    private async Task Send()
    {
        while (!_cts.IsCancellationRequested)
        {
            var packets = new List<(byte[] Data, IPEndPoint To)>();
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                var due = _subscriptions.Where(s => s.Value.Next <= now && Values.ContainsKey(s.Value.Path)).OrderBy(s => s.Key).ToList();
                foreach (var part in due.Chunk(180))
                {
                    var data = new byte[5 + part.Length * 8];
                    Encoding.ASCII.GetBytes("RREF,", data);
                    for (var i = 0; i < part.Length; i++)
                    {
                        var (index, s) = part[i];
                        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(5 + i * 8), index);
                        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(9 + i * 8), (float)Values[s.Path]());
                        _subscriptions[index] = s with { Next = now.AddSeconds(1.0 / s.Hz) };
                    }
                    packets.Add((data, part[0].Value.To));
                }
            }
            try
            {
                foreach (var (data, to) in packets)
                    await _udp.SendAsync(data, to, _cts.Token);
                await Task.Delay(15, _cts.Token);
            }
            catch (Exception) { return; }
        }
    }

    /// <summary>A glider at 1500 m near Bad Tölz, 30° right bank, with a tow plane 400 m north of it.</summary>
    public void LoadGliderFlight()
    {
        Set(XPlaneDatarefs.Latitude, 47.76);
        Set(XPlaneDatarefs.Longitude, 11.56);
        Set(XPlaneDatarefs.Elevation, 1500);
        Set(XPlaneDatarefs.HeightAboveGround, 812.4);
        Set(XPlaneDatarefs.VelocityX, 25);
        Set(XPlaneDatarefs.VelocityZ, 0);
        Set(XPlaneDatarefs.LocalHeading, 89);
        Set(XPlaneDatarefs.TrueHeading, 90);
        Set(XPlaneDatarefs.ClimbRate, 2);
        Set(XPlaneDatarefs.TrueAirspeed, 30);
        Set(XPlaneDatarefs.IndicatedAirspeed, 54);
        Set(XPlaneDatarefs.Pitch, 2.9);
        Set(XPlaneDatarefs.Roll, 30);
        Set(XPlaneDatarefs.GLoad, 1.15);
        Set(XPlaneDatarefs.OnGround, 0);
        Set(XPlaneDatarefs.HasFlaps, 1);
        Set(XPlaneDatarefs.FlapDetents, 5);
        Set(XPlaneDatarefs.FlapHandle, 0.4);
        Set(XPlaneDatarefs.WindDirection, 270);
        Set(XPlaneDatarefs.WindSpeed, 5);
        Set(XPlaneDatarefs.WindVertical, 3);
        Set(XPlaneDatarefs.ZuluTime, 45_000);
        Set(XPlaneDatarefs.LocalTime, 52_200);
        Set(XPlaneDatarefs.LocalDate, 180);
        Set(XPlaneDatarefs.Jettison, 0);
        Set(XPlaneDatarefs.Com1, 122_805);
        SetText(XPlaneDatarefs.Registration, "D-1234", XPlaneDatarefs.RegistrationLength);
        SetText(XPlaneDatarefs.AircraftName, "Schleicher ASK 21", XPlaneDatarefs.AircraftNameLength);
        Set(XPlaneDatarefs.TargetCount, 2);
        for (var slot = 0; slot < XPlaneDatarefs.TargetSlots; slot++)
            Set($"{XPlaneDatarefs.TargetId}[{slot}]", 0);
        SetTarget(5, 0x3E1234, "DEABC", 47.7636, 11.56, 1550); // gap: slots 1–4 are not in use
    }

    public void SetTarget(int slot, int id, string callsign, double lat, double lon, double altitude)
    {
        Set($"{XPlaneDatarefs.TargetId}[{slot}]", id);
        SetText(XPlaneDatarefs.TargetCallsign, callsign, XPlaneDatarefs.CallsignLength, slot * XPlaneDatarefs.CallsignLength);
        Set($"{XPlaneDatarefs.TargetLatitude}[{slot}]", lat);
        Set($"{XPlaneDatarefs.TargetLongitude}[{slot}]", lon);
        Set($"{XPlaneDatarefs.TargetElevation}[{slot}]", altitude);
        Set($"{XPlaneDatarefs.TargetClimbRate}[{slot}]", 393.7); // 2 m/s
        Set($"{XPlaneDatarefs.TargetSpeed}[{slot}]", 35);
        Set($"{XPlaneDatarefs.TargetTrack}[{slot}]", -90);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
    }
}
