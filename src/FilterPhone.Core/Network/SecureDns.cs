using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FilterPhone.Core.Network;

/// <summary>
/// The light mode's site filtering: Chrome resolves every name through this PC's own DNS-over-HTTPS address on the
/// FilterPhone server (server: api/doh.py), which answers from the same filtering DNS the phones use, with this
/// PC's blocks from the dashboard. A blocked site resolves to 0.0.0.0, so Chrome fails at once.
/// </summary>
public static partial class SecureDns
{
    /// <summary>
    /// True when <paramref name="template"/> is exactly <c>https://&lt;api host&gt;/dns-query/&lt;id&gt;-&lt;signature&gt;</c>
    /// on the product's own API host — the only DNS address the service ever gives Chrome.
    /// </summary>
    public static bool IsValidTemplate(string? template, Uri apiBase)
    {
        ArgumentNullException.ThrowIfNull(apiBase);
        if (string.IsNullOrEmpty(template) || template.Length > 200
            || !Uri.TryCreate(template, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.Equals(apiBase.Host, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort
            || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            return false;
        }
        return TemplatePath().IsMatch(uri.AbsolutePath);
    }

    /// <summary>A DNS query (RFC 1035) for an A record, with the given id, recursion desired.</summary>
    public static byte[] Query(string name, ushort id)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var labels = name.TrimEnd('.').Split('.');
        using var ms = new MemoryStream();
        Span<byte> head = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(head, id);
        BinaryPrimitives.WriteUInt16BigEndian(head[2..], 0x0100);     // RD
        BinaryPrimitives.WriteUInt16BigEndian(head[4..], 1);          // QDCOUNT
        ms.Write(head);
        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                throw new ArgumentException("Invalid DNS name.", nameof(name));
            }
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);
        ms.Write([0, 1, 0, 1]);                                        // QTYPE A, QCLASS IN
        return ms.ToArray();
    }

    /// <summary>
    /// The IPv4 addresses in a DNS response that answers query <paramref name="id"/>; null when the message is not
    /// such a response (wrong id, not a response, malformed). An error code (e.g. NXDOMAIN) gives an empty list.
    /// </summary>
    public static IReadOnlyList<IPAddress>? Answers(ReadOnlySpan<byte> msg, ushort id)
    {
        if (msg.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(msg) != id || (msg[2] & 0x80) == 0)
        {
            return null;
        }
        var qd = BinaryPrimitives.ReadUInt16BigEndian(msg[4..]);
        var an = BinaryPrimitives.ReadUInt16BigEndian(msg[6..]);
        var i = 12;
        try
        {
            for (var q = 0; q < qd; q++)
            {
                i = SkipName(msg, i) + 4;
            }
            var found = new List<IPAddress>();
            for (var a = 0; a < an; a++)
            {
                i = SkipName(msg, i);
                if (i + 10 > msg.Length)
                {
                    return null;
                }
                var type = BinaryPrimitives.ReadUInt16BigEndian(msg[i..]);
                var length = BinaryPrimitives.ReadUInt16BigEndian(msg[(i + 8)..]);
                i += 10;
                if (i + length > msg.Length)
                {
                    return null;
                }
                if (type == 1 && length == 4)
                {
                    found.Add(new IPAddress(msg.Slice(i, 4)));
                }
                i += length;
            }
            return found;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static int SkipName(ReadOnlySpan<byte> msg, int i)
    {
        for (var hops = 0; hops < 128; hops++)
        {
            if (i >= msg.Length)
            {
                throw new FormatException("name past end");
            }
            var n = msg[i];
            if (n == 0)
            {
                return i + 1;
            }
            if ((n & 0xC0) == 0xC0)
            {
                return i + 2;
            }
            if ((n & 0xC0) != 0)
            {
                throw new FormatException("bad label");
            }
            i += 1 + n;
        }
        throw new FormatException("name too long");
    }

    [GeneratedRegex("^/dns-query/[1-9][0-9]{0,9}-[a-z2-7]{26}$")]
    private static partial Regex TemplatePath();
}
