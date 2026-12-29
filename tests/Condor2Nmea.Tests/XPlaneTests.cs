using System.Net;
using System.Net.Sockets;
using System.Text;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Core.Model;
using Condor2Nmea.Core.Nmea;
using Condor2Nmea.Core.XPlane;
using Condor2Nmea.Runtime;

namespace Condor2Nmea.Tests;

public class XPlaneTests
{
    private static readonly DateTime T0 = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

    private static string Lines(params (string Path, double Value)[] values) =>
        string.Join('\n', values.Select(v => XPlaneProtocol.Line(v.Path, (float)v.Value)));

    private static FlightSnapshot Decode(params (string Path, double Value)[] values)
    {
        var state = new FlightState();
        Assert.True(new XPlaneDecoder().Apply(Lines(values), state, T0));
        return state.Snapshot(T0);
    }

    // ------------------------------------------------------------------ protocol

    [Fact]
    public void RequestHasTheLayoutXPlaneExpects()
    {
        var p = XPlaneProtocol.BuildRequest(10, 0x0102, "sim/time/zulu_time_sec");
        Assert.Equal(413, p.Length);
        Assert.Equal(new byte[] { (byte)'R', (byte)'R', (byte)'E', (byte)'F', 0, 10, 0, 0, 0, 2, 1, 0, 0 }, p[..13]);
        Assert.Equal("sim/time/zulu_time_sec", Encoding.ASCII.GetString(p, 13, 400).TrimEnd('\0'));
    }

    [Fact]
    public void ReplyWithSeveralValuesIsParsed()
    {
        var packet = "RREF,"u8.ToArray().Concat(BitConverter.GetBytes(7)).Concat(BitConverter.GetBytes(1.5f))
            .Concat(BitConverter.GetBytes(8)).Concat(BitConverter.GetBytes(-2f)).Concat(new byte[] { 1, 2 }).ToArray();
        Assert.Equal(new[] { (7, 1.5f), (8, -2f) }, XPlaneProtocol.ParseReply(packet)!);
        Assert.Null(XPlaneProtocol.ParseReply("DATA*12345678"u8));
        Assert.Null(XPlaneProtocol.ParseReply("RR"u8));
    }

    [Fact]
    public void SubscriptionIndicesAreUnique()
    {
        var all = XPlaneDatarefs.OwnAircraft.Concat(XPlaneDatarefs.TargetOverview)
            .Concat(Enumerable.Range(1, 63).SelectMany(XPlaneDatarefs.TargetDetails)).ToList();
        Assert.Equal(all.Count, all.Select(d => d.Index).Distinct().Count());
        Assert.Equal(all.Count, all.Select(d => d.Path).Distinct().Count());
    }

    // ------------------------------------------------------------------ own aircraft

    [Fact]
    public void ConvertsUnitsAndSigns()
    {
        var s = Decode((XPlaneDatarefs.Latitude, 47.5), (XPlaneDatarefs.Longitude, 11.5), (XPlaneDatarefs.Elevation, 1500),
            (XPlaneDatarefs.IndicatedAirspeed, 54), (XPlaneDatarefs.TrueAirspeed, 30), (XPlaneDatarefs.ClimbRate, 2),
            (XPlaneDatarefs.Roll, 30), (XPlaneDatarefs.WindDirection, 270), (XPlaneDatarefs.WindSpeed, 5), (XPlaneDatarefs.Com1, 122805));
        Assert.Equal(DataSource.XPlane, s.PositionSource);
        Assert.Equal(1500, s.BaroAltitude!.Value, 3);
        Assert.Equal(27.78, s.Airspeed!.Value, 2);
        Assert.Equal(30, s.Bank!.Value, 3); // right wing down stays positive
        Assert.Equal(270, s.WindDirection!.Value, 3);
        Assert.Equal(122.805, s.RadioFrequency!.Value, 3);
        Assert.Equal(2, s.TeVario!.Value, 3);
        Assert.Null(s.MacCready);
        Assert.Null(s.NettoVario); // experimental, off by default
    }

    [Theory]
    [InlineData(0, -20, 0)]   // −z = north
    [InlineData(20, 0, 90)]   // +x = east
    [InlineData(0, 20, 180)]
    [InlineData(-20, 0, 270)]
    public void TrackComesFromTheVelocityVector(double vx, double vz, double track)
    {
        var s = Decode((XPlaneDatarefs.VelocityX, vx), (XPlaneDatarefs.VelocityZ, vz),
            (XPlaneDatarefs.LocalHeading, 10), (XPlaneDatarefs.TrueHeading, 10));
        Assert.Equal(track, s.Track!.Value, 3);
        Assert.Equal(20, s.GroundSpeed!.Value, 3);
    }

    [Fact]
    public void TrackIsCorrectedForTheAxesOfTheScenery() =>
        Assert.Equal(1.5, Decode((XPlaneDatarefs.VelocityX, 0), (XPlaneDatarefs.VelocityZ, -20),
            (XPlaneDatarefs.LocalHeading, 359), (XPlaneDatarefs.TrueHeading, 0.5 + 360)).Track!.Value, 2);

    [Fact]
    public void WaterIsUnknownUntilThereWasSomeOnBoard()
    {
        var state = new FlightState();
        var decoder = new XPlaneDecoder();
        decoder.Apply(Lines((XPlaneDatarefs.Jettison, 0)), state, T0);
        Assert.Null(state.Snapshot(T0).WaterBallast);
        decoder.Apply(Lines((XPlaneDatarefs.Jettison, 120)), state, T0.AddSeconds(1));
        decoder.Apply(Lines((XPlaneDatarefs.Jettison, 0)), state, T0.AddSeconds(2));
        Assert.Equal(0, state.Snapshot(T0.AddSeconds(2)).WaterBallast);
    }

    [Theory]
    [InlineData(1, 5, 0.0, 0)]
    [InlineData(1, 5, 0.4, 2)]
    [InlineData(1, 5, 0.58, 3)]  // between two notches
    [InlineData(1, 5, 1.0, 5)]
    [InlineData(0, 5, 0.4, null)] // glider without flaps
    [InlineData(1, 0, 0.4, null)]
    public void FlapHandleBecomesTheNumberOfTheNotch(double equipped, double detents, double handle, int? expected) =>
        Assert.Equal(expected, Decode((XPlaneDatarefs.HasFlaps, equipped), (XPlaneDatarefs.FlapDetents, detents),
            (XPlaneDatarefs.FlapHandle, handle)).Flaps);

    [Fact]
    public void IdsOfRealAircraftKeepTheirMeaning()
    {
        Assert.Equal(0x3E1234u, XPlaneDecoder.AircraftId(0x3E1234, 5));
        // bit 31 marks a real id; the reply is a float, so the last 7 bits are lost and replaced by the slot
        var marked = (float)unchecked((int)(0x3E1234u | 0x80000000u));
        Assert.True(marked < 0);
        Assert.Equal(0x3E1200u | 5, XPlaneDecoder.AircraftId(marked, 5));
        Assert.Equal(0x3E1200u | 6, XPlaneDecoder.AircraftId(marked, 6));
        Assert.Equal(0x3E1200u | 5, XPlaneDecoder.AircraftId(0x3E1234u | 0x80000000u, 5)); // read as unsigned number
        Assert.Equal(0u, XPlaneDecoder.AircraftId(0, 5));
        Assert.Equal(0u, XPlaneDecoder.AircraftId(-1, 5));
    }

    [Theory]
    [InlineData(180, 43_200, 50_400, 6, 30)]  // UTC+2 at noon
    [InlineData(180, 82_800, 3_600, 6, 29)]   // UTC+2 just after local midnight
    [InlineData(180, 7_200, 72_000, 7, 1)]    // UTC−6 in the evening
    [InlineData(180, 3_600, 50_400, 6, 30)]   // UTC+13
    public void LocalDateBecomesUtcDate(int day, double zulu, double local, int month, int dayOfMonth) =>
        Assert.Equal(new DateOnly(2026, month, dayOfMonth), XPlaneDecoder.UtcDate(2026, day, zulu, local));

    [Fact]
    public void VarioIsTotalEnergyCompensated()
    {
        // pull-up without lift: speed turns into height, energy stays the same
        const double g = 9.80665;
        var vario = new TotalEnergyVario();
        double height = 0, max = 0, maxClimb = 0;
        const double v0 = 50;
        for (var i = 0; i <= 100; i++)
        {
            var v = v0 - 2.0 * i * 0.1;            // 2 m/s² slower
            var climb = v * 2.0 / g;               // dh/dt = −v·dv/dt / g
            height += climb * 0.1;
            maxClimb = Math.Max(maxClimb, climb);
            var te = vario.Update(T0.AddSeconds(i * 0.1), v, climb);
            if (i > 50) max = Math.Max(max, Math.Abs(te));
        }
        Assert.True(maxClimb > 10);
        Assert.True(max < 0.15, $"TE vario shows {max:F2} m/s in a pull-up");
    }

    [Fact]
    public void VarioDoesNotJumpAfterAPause()
    {
        var vario = new TotalEnergyVario();
        vario.Update(T0, 20, 1);
        Assert.Equal(-1, vario.Update(T0.AddSeconds(30), 50, -1), 6);
    }

}

/// <summary>The whole bridge against a simulated X-Plane (own class: xUnit runs classes in parallel).</summary>
public class XPlaneBridgeTests
{

    [Fact]
    public async Task BridgeSendsXPlaneFlightToTheFlightComputer()
    {
        using var sim = new FakeXPlane();
        sim.LoadGliderFlight();
        var tcpPort = FreeTcpPort();
        var settings = Settings(sim.Port, tcpPort);
        await using var engine = new BridgeEngine(settings);
        engine.Start();
        var lines = await ReadUntil(tcpPort, l =>
            l.Any(x => x.StartsWith("$PFLAA")) && l.Any(x => x.StartsWith("$PCBC,INFO") && x.Contains("ASK 21")) && l.Any(x => x.StartsWith("$PCBC,DATA")));

        Assert.All(lines, l => Assert.NotNull(NmeaLine.TryParse(l)));
        var rmc = NmeaLine.TryParse(lines.Last(l => l.StartsWith("$GPRMC")))!;
        Assert.StartsWith("1230", rmc[0]);
        Assert.Equal("4745.60", rmc[2][..7]);
        Assert.Equal(91, double.Parse(rmc[7], System.Globalization.CultureInfo.InvariantCulture), 1);
        Assert.Contains(lines, l => l.StartsWith("$LXWP0,Y,108.0,1500.0,2.00,,,,,,90,270,18.0"));

        var flaa = NmeaLine.TryParse(lines.Last(l => l.StartsWith("$PFLAA")))!;
        Assert.InRange(flaa.Double(1)!.Value, 390, 410);  // north
        Assert.Equal(50, flaa.Double(3)!.Value, 2.0); // above
        Assert.Equal("3E1234", flaa[5]);
        Assert.Equal("270", flaa[6]);
        Assert.Equal("35", flaa[8]);
        Assert.Equal("2.0", flaa[9]);
        Assert.Equal("0", flaa[10]);                      // type unknown, not "glider"
        Assert.Contains(lines, l => l.StartsWith("$PCBC,INFO,1,X-Plane,") && l.Contains(",D-1234,Schleicher ASK 21,"));

        await engine.StopAsync();
        await WaitFor(() => sim.SubscriptionCount < 60); // only unanswered ones may remain
    }

    [Fact]
    public async Task TowPlaneNextToTheGliderIsNotTakenForTheOwnAircraft()
    {
        using var sim = new FakeXPlane();
        sim.LoadGliderFlight();
        sim.SetTarget(5, 0x3E1234, "DEABC", 47.7605, 11.56, 1505); // 55 m ahead
        await using var engine = new BridgeEngine(Settings(sim.Port, FreeTcpPort()));
        engine.Start();
        await WaitFor(() => engine.Traffic.PilotCount == 1);
        await Task.Delay(2500);
        var now = DateTime.UtcNow;
        var target = Assert.Single(engine.Traffic.GetTargets(now, engine.State.Snapshot(now)));
        Assert.Equal("DEABC", target.Pilot.DisplayName);
        Assert.Null(engine.Traffic.CurrentOwnShip(engine.State.Snapshot(now).Position));
    }

    [Fact]
    public async Task TrafficWithMarkedRealIdsIsReported()
    {
        using var sim = new FakeXPlane();
        sim.LoadGliderFlight();
        sim.SetTarget(5, unchecked((int)(0x3E1234u | 0x80000000u)), "DEABC", 47.7636, 11.56, 1550);
        sim.Set(XPlaneDatarefs.TargetCount, 0);
        await using var engine = new BridgeEngine(Settings(sim.Port, FreeTcpPort()));
        engine.Start();
        await WaitFor(() => engine.Traffic.PilotCount == 1);
        var now = DateTime.UtcNow;
        Assert.Equal(0x3E1205u, Assert.Single(engine.Traffic.GetTargets(now, engine.State.Snapshot(now))).HexId);
    }

    [Fact]
    public async Task SubscribesAgainWhenXPlaneStartsLater()
    {
        int port;
        using (var reserve = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            port = ((IPEndPoint)reserve.Client.LocalEndPoint!).Port;
        await using var engine = new BridgeEngine(Settings(port, FreeTcpPort()));
        engine.Start();
        await Task.Delay(1000);
        Assert.Equal(ChannelState.Waiting, engine.Sources.Single().Stats.Snapshot(DateTime.UtcNow).State);
        using var sim = new FakeXPlane(port);
        sim.LoadGliderFlight();
        await WaitFor(() => engine.State.Snapshot(DateTime.UtcNow).Position is not null);
    }

    [Fact]
    public async Task OutputsForUnchangedCondorNmeaGetGeneratedSentences()
    {
        using var sim = new FakeXPlane();
        sim.LoadGliderFlight();
        var port = FreeTcpPort();
        var settings = Settings(sim.Port, port);
        settings.Outputs[0].Preset = ProfilePreset.Raw;
        await using var engine = new BridgeEngine(settings);
        engine.Start();
        var lines = await ReadUntil(port, l => l.Any(x => x.StartsWith("$GPGGA")) && l.Any(x => x.StartsWith("$LXWP0")));
        Assert.DoesNotContain(lines, l => l.StartsWith("$PFLA"));
    }

    [Fact]
    public async Task RecordingIsReplayedEvenWithCondorSelected()
    {
        await using var engine = new BridgeEngine(new AppSettings { Outputs = new() }, Samples.Path("xplane12-synthetic.c2nrec"), 5);
        engine.Start();
        await WaitFor(() => engine.Traffic.PilotCount > 0 && engine.State.Snapshot(DateTime.UtcNow).TeVario is not null);
        Assert.Equal(DataSource.XPlane, engine.State.Snapshot(DateTime.UtcNow).PositionSource);
    }

    [Fact]
    public void SettingsWithoutSimulatorStayWithCondor()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{ "Udp": { "Port": 55278 } }""", SettingsStore.JsonOptions)!;
        Assert.Equal(SimulatorKind.Condor, s.Simulator);
        Assert.Equal(49000, s.XPlane.Port);
    }

    // ------------------------------------------------------------------ helpers

    private static AppSettings Settings(int xplanePort, int tcpPort) => new()
    {
        Simulator = SimulatorKind.XPlane,
        XPlane = new XPlaneSettings { Port = xplanePort },
        Outputs = new() { new OutputSettings { Port = tcpPort, Preset = ProfilePreset.Cloudbase } },
    };

    private static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task<List<string>> ReadUntil(int port, Func<List<string>, bool> done)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = new TcpClient();
        while (!client.Connected)
        {
            try { await client.ConnectAsync(IPAddress.Loopback, port, cts.Token); }
            catch (SocketException) { await Task.Delay(50, cts.Token); }
        }
        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
        var lines = new List<string>();
        while (!done(lines))
            lines.Add(await reader.ReadLineAsync(cts.Token) ?? throw new IOException("closed"));
        return lines;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "timeout");
            await Task.Delay(50);
        }
    }
}
