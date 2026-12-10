using System.Buffers.Binary;

namespace Saas.Application.Common;

/// <summary>
/// Takes the metadata out of an uploaded JPEG, PNG or WebP without re-encoding it: EXIF (GPS position, camera serial, time), XMP, IPTC,
/// comments and text chunks. A JPEG keeps its orientation (a minimal EXIF block holding only that tag), so phone photos still show upright,
/// and keeps its colour profile. Anything it can't parse is returned unchanged; the image decoders downstream still check the file.
/// </summary>
public static class ImageMetadata
{
    public static MemoryStream Strip(MemoryStream image)
    {
        var bytes = image.ToArray();
        var clean = Strip(bytes);
        if (ReferenceEquals(clean, bytes)) { image.Position = 0; return image; }
        var result = new MemoryStream(clean.Length); // written, not wrapped, so GetBuffer() works as it does on the original
        result.Write(clean);
        result.Position = 0;
        return result;
    }

    public static byte[] Strip(byte[] image)
    {
        try
        {
            return image switch
            {
                [0xFF, 0xD8, ..] => StripJpeg(image),
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => StripPng(image),
                [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => StripWebp(image),
                _ => image,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidDataException)
        {
            return image;
        }
    }

    private static byte[] StripJpeg(byte[] data)
    {
        var output = new MemoryStream(data.Length);
        output.Write(data, 0, 2);
        var pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF) throw new InvalidDataException();
            var marker = data[pos + 1];
            if (marker == 0xFF) { pos++; continue; }
            if (marker == 0xDA || marker == 0xD9) break; // start of scan (or end): the rest is image data, copied as is
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) { output.Write(data, pos, 2); pos += 2; continue; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 2));
            if (length < 2 || pos + 2 + length > data.Length) throw new InvalidDataException();
            var segment = data.AsSpan(pos, 2 + length);
            var body = data.AsSpan(pos + 4, length - 2);
            var keep = marker switch
            {
                0xE0 => true,                                   // JFIF
                0xE2 => body.StartsWith("ICC_PROFILE\0"u8),     // colour profile
                0xEE => true,                                   // Adobe (colour transform)
                0xE1 => false,                                  // EXIF / XMP: replaced by the orientation alone
                >= 0xE3 and <= 0xEF => false,                   // other application data (IPTC in APP13, maker data)
                0xFE => false,                                  // comment
                _ => true,                                      // tables, frame header, restart interval
            };
            if (marker == 0xE1 && body.StartsWith("Exif\0\0"u8) && Orientation(body[6..]) is { } orientation and not 1)
                output.Write(OrientationSegment(orientation));
            if (keep) output.Write(segment);
            pos += 2 + length;
        }
        output.Write(data, pos, data.Length - pos);
        return output.ToArray();
    }

    /// <summary>The Orientation tag (0x0112) of a TIFF block's first directory, or null.</summary>
    private static ushort? Orientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return null;
        var little = tiff[0] == 0x49 && tiff[1] == 0x49;
        if (!little && !(tiff[0] == 0x4D && tiff[1] == 0x4D)) return null;
        ushort U16(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        uint U32(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
        var ifd = U32(tiff[4..]);
        if (ifd + 2 > tiff.Length) return null;
        var count = U16(tiff[(int)ifd..]);
        for (var i = 0; i < count; i++)
        {
            var entry = (int)ifd + 2 + i * 12;
            if (entry + 12 > tiff.Length) return null;
            if (U16(tiff[entry..]) == 0x0112) return U16(tiff[(entry + 8)..]) is var v and >= 1 and <= 8 ? v : (ushort?)null;
        }
        return null;
    }

    /// <summary>An APP1 EXIF segment holding only the orientation (little-endian TIFF, one directory entry).</summary>
    private static byte[] OrientationSegment(ushort orientation)
    {
        byte[] body =
        [
            .. "Exif\0\0"u8,
            0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, // TIFF header, directory at 8
            0x01, 0x00,                                     // one entry
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,                         // no next directory
        ];
        var length = body.Length + 2;
        return [0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body];
    }

    private static readonly HashSet<string> PngDropped = ["tEXt", "zTXt", "iTXt", "eXIf", "tIME"];

    private static byte[] StripPng(byte[] data)
    {
        var output = new MemoryStream(data.Length);
        output.Write(data, 0, 8);
        var pos = 8;
        while (pos + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos));
            if (length < 0 || pos + 12 + length > data.Length) throw new InvalidDataException();
            var type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
            if (!PngDropped.Contains(type)) output.Write(data, pos, 12 + length);
            pos += 12 + length;
            if (type == "IEND") break;
        }
        return output.ToArray();
    }

    private static byte[] StripWebp(byte[] data)
    {
        // Only the extended format (VP8X) carries metadata chunks; a simple VP8 / VP8L file has none.
        if (data.Length < 30 || !data.AsSpan(12, 4).SequenceEqual("VP8X"u8)) return data;
        var output = new MemoryStream(data.Length);
        output.Write(data, 0, 12);
        var pos = 12;
        while (pos + 8 <= data.Length)
        {
            var type = System.Text.Encoding.ASCII.GetString(data, pos, 4);
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            var total = 8 + size + (size & 1);
            if (size < 0 || pos + 8 + size > data.Length) throw new InvalidDataException();
            total = Math.Min(total, data.Length - pos);
            if (type is not ("EXIF" or "XMP "))
            {
                var start = (int)output.Length;
                output.Write(data, pos, total);
                if (type == "VP8X") output.GetBuffer()[start + 8] &= unchecked((byte)~0x0C); // clear the EXIF and XMP flags
            }
            pos += total;
        }
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }
}
