using System.Globalization;
using System.Text;

namespace Apps2WebOS.Core.Packaging;

public sealed record ArEntry(string Name, byte[] Data);

/// <summary>
/// Pure C# Unix 'ar' archive reader/writer for Debian / webOS .ipk containers.
/// </summary>
public static class ArArchive
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("!<arch>\n");

    public static IReadOnlyList<ArEntry> Read(Stream stream)
    {
        var magicBuf = new byte[8];
        ReadExact(stream, magicBuf);
        if (!magicBuf.AsSpan().SequenceEqual(Magic))
            throw new InvalidDataException("Not a valid ar / .ipk archive (missing !<arch>\\n header).");

        var entries = new List<ArEntry>();
        var headerBuf = new byte[60];

        while (true)
        {
            var read = ReadUpTo(stream, headerBuf);
            if (read == 0) break;
            if (read < 60)
                throw new InvalidDataException("Truncated ar entry header.");

            if (headerBuf[58] != (byte)'`' || headerBuf[59] != (byte)'\n')
                throw new InvalidDataException("Invalid ar entry header trailer.");

            var rawName = Encoding.ASCII.GetString(headerBuf, 0, 16).TrimEnd(' ');
            var sizeStr = Encoding.ASCII.GetString(headerBuf, 48, 10).Trim();
            if (!long.TryParse(sizeStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) || size < 0)
                throw new InvalidDataException($"Invalid ar entry size: '{sizeStr}'.");

            var name = rawName.TrimEnd('/');
            var data = new byte[size];
            if (size > 0)
                ReadExact(stream, data);

            // ar pads odd-sized entries with a single '\n' byte
            if ((size & 1) == 1)
            {
                var pad = stream.ReadByte();
                if (pad == -1) break;
            }

            entries.Add(new ArEntry(name, data));
        }

        return entries;
    }

    public static void Write(Stream stream, IEnumerable<ArEntry> entries)
    {
        stream.Write(Magic, 0, Magic.Length);
        var nowEpoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        foreach (var entry in entries)
        {
            var nameField = entry.Name.Length > 16 ? entry.Name[..16] : entry.Name;
            var header = string.Format(
                CultureInfo.InvariantCulture,
                "{0,-16}{1,-12}{2,-6}{3,-6}{4,-8}{5,-10}`\n",
                nameField,
                nowEpoch,
                0,
                0,
                "100644",
                entry.Data.Length);

            var headerBytes = Encoding.ASCII.GetBytes(header);
            if (headerBytes.Length != 60)
                throw new InvalidOperationException($"Constructed ar header had unexpected length {headerBytes.Length}.");

            stream.Write(headerBytes, 0, 60);
            stream.Write(entry.Data, 0, entry.Data.Length);
            if ((entry.Data.Length & 1) == 1)
                stream.WriteByte((byte)'\n');
        }
    }

    private static void ReadExact(Stream stream, byte[] buffer)
    {
        var total = ReadUpTo(stream, buffer);
        if (total != buffer.Length)
            throw new EndOfStreamException($"Expected {buffer.Length} bytes, got {total}.");
    }

    private static int ReadUpTo(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = stream.Read(buffer, offset, buffer.Length - offset);
            if (n == 0) break;
            offset += n;
        }
        return offset;
    }
}
