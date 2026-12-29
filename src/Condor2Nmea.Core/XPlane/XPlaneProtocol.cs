using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Condor2Nmea.Core.XPlane;

/// <summary>
/// X-Plane's built-in UDP interface (no plugin needed): a client asks for datarefs with "RREF" packets and X-Plane
/// sends their values to the address the request came from. All numbers are little endian.
/// </summary>
public static class XPlaneProtocol
{
    public const int DefaultPort = 49000;
    public const int RequestLength = 5 + 4 + 4 + 400;

    /// <summary>
    /// "RREF\0", int frequency [1/s], int index, char[400] dataref. X-Plane answers with <paramref name="index"/>.
    /// Frequency 0 ends the subscription.
    /// </summary>
    public static byte[] BuildRequest(int frequency, int index, string dataref)
    {
        if (dataref.Length >= 400)
            throw new ArgumentException("Dataref name too long", nameof(dataref));
        var packet = new byte[RequestLength];
        Encoding.ASCII.GetBytes("RREF", packet);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(5), frequency);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(9), index);
        Encoding.ASCII.GetBytes(dataref, packet.AsSpan(13));
        return packet;
    }

    /// <summary>
    /// Parses "RREF" + one separator byte ("," in X-Plane 11/12) + n × (int index, float value).
    /// Null if it is a different packet.
    /// </summary>
    public static List<(int Index, float Value)>? ParseReply(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 5 || !packet[..4].SequenceEqual("RREF"u8))
            return null;
        var body = packet[5..];
        var result = new List<(int, float)>(body.Length / 8);
        for (; body.Length >= 8; body = body[8..])
            result.Add((BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadSingleLittleEndian(body[4..])));
        return result;
    }

    /// <summary>One "dataref=value" line, the form in which values are recorded, replayed and shown in the monitor.</summary>
    public static string Line(string dataref, float value) =>
        dataref + "=" + value.ToString("R", CultureInfo.InvariantCulture);
}
