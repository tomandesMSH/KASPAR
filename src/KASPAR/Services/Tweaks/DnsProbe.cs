using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace KASPAR.Services.Tweaks;

/// <summary>Asks a DNS server directly, whatever servers Windows uses.</summary>
internal static class DnsProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>True if one of the servers answers. Some networks only allow their own.</summary>
    public static async Task<bool> AnswersAsync(IEnumerable<string> servers)
    {
        var answers = await Task.WhenAll(servers.Select(BestTimeAsync));
        return answers.Any(a => a is not null);
    }

    /// <summary>The shortest of three answers, because a single one can be slow by chance. Null if there was none.</summary>
    public static async Task<TimeSpan?> BestTimeAsync(string server)
    {
        TimeSpan? best = null;
        for (var i = 0; i < 3; i++)
        {
            var time = await AskAsync(new IPEndPoint(IPAddress.Parse(server), 53), Timeout);
            if (time is not null && (best is null || time < best))
            {
                best = time;
            }
        }
        return best;
    }

    /// <summary>How long the server takes to answer, or null if it does not.</summary>
    internal static async Task<TimeSpan?> AskAsync(IPEndPoint server, TimeSpan timeout)
    {
        var id = (ushort)Random.Shared.Next(ushort.MaxValue + 1);
        try
        {
            using var udp = new UdpClient(server.AddressFamily);
            udp.Connect(server); // from now on only packets of this server arrive
            using var stop = new CancellationTokenSource(timeout);
            var watch = Stopwatch.StartNew();
            await udp.SendAsync(Question(id), stop.Token).ConfigureAwait(false);
            while (true)
            {
                var reply = await udp.ReceiveAsync(stop.Token).ConfigureAwait(false);
                if (IsAnswer(reply.Buffer, id))
                {
                    return watch.Elapsed;
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A standard question for the IPv4 address of example.com, a name reserved for uses like this.</summary>
    private static byte[] Question(ushort id)
    {
        byte[] question =
        [
            0, 0, // the id
            1, 0, // recursion desired
            0, 1, 0, 0, 0, 0, 0, 0, // one question and nothing else
            7, .. "example"u8, 3, .. "com"u8, 0,
            0, 1, 0, 1, // type A, class internet
        ];
        BinaryPrimitives.WriteUInt16BigEndian(question, id);
        return question;
    }

    /// <summary>A reply to our question that has at least one answer and no error code.</summary>
    private static bool IsAnswer(byte[] reply, ushort id) =>
        reply.Length >= 12
        && BinaryPrimitives.ReadUInt16BigEndian(reply) == id
        && (reply[2] & 0x80) != 0
        && (reply[3] & 0x0F) == 0
        && BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(6)) > 0;
}
