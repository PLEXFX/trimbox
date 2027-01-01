using System.Buffers.Binary;

namespace ScreenboxTrim.Engine;

/// <summary>
/// Reads only the track list of an MP4-family (mp4, m4v, mov, 3gp) or Matroska (mkv, webm) file, to tell a sound-only
/// file in a video container from a video. It reads headers and seeks past everything else, so it is quick enough to
/// run before the window opens. Cover art is not a track in either format. Anything unclear (another format, a
/// damaged or half-written file) counts as not sound-only, so the file is treated as a video, as before.
/// </summary>
public static class TrackSniffer
{
    /// <summary>The most boxes or elements looked at, so a strange file cannot hold up the window.</summary>
    private const int Budget = 4096;

    public static bool IsAudioOnly(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            var head = new byte[8];
            if (file.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8) return false;
            file.Position = 0;
            var tracks = new Tracks { Left = Budget };
            bool complete = BinaryPrimitives.ReadUInt32BigEndian(head) == Ebml ? Matroska(file, tracks) : Mp4(file, tracks);
            // Only a track list that was read to its end can say there is no picture
            return complete && tracks.Audio && !tracks.Video;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private sealed class Tracks
    {
        public bool Audio, Video;
        public int Left;
    }

    // ---------- MP4: moov > trak > mdia > hdlr ----------

    private const uint Moov = 0x6D6F6F76, Trak = 0x7472616B, Mdia = 0x6D646961, Hdlr = 0x68646C72;
    private const uint Vide = 0x76696465, Soun = 0x736F756E;

    private static bool Mp4(Stream file, Tracks tracks)
    {
        var header = new byte[16];
        // Top level: skip ftyp, mdat and the rest by their sizes until moov, which can be at either end
        while (tracks.Left-- > 0)
        {
            if (!Box(file, file.Length, header, out uint type, out long end)) return false;
            if (type == Moov) return Boxes(file, end, 1, tracks, header);
            file.Position = end;
        }
        return false;
    }

    private static bool Boxes(Stream file, long end, int depth, Tracks tracks, byte[] header)
    {
        // Fewer than 8 bytes left over is padding, not another box
        while (file.Position + 8 <= end)
        {
            if (tracks.Left-- <= 0) return false;
            if (!Box(file, end, header, out uint type, out long next)) return false;
            if ((depth == 1 && type == Trak) || (depth == 2 && type == Mdia))
            {
                if (!Boxes(file, next, depth + 1, tracks, header)) return false;
            }
            else if (depth == 3 && type == Hdlr)
            {
                // version and flags, a zero (QuickTime: "mhlr"), then the kind of track
                if (next - file.Position < 12 || file.ReadAtLeast(header.AsSpan(0, 12), 12, false) < 12) return false;
                uint kind = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
                if (kind == Vide) tracks.Video = true;
                else if (kind == Soun) tracks.Audio = true;
            }
            file.Position = next;
        }
        return true;
    }

    /// <summary>One box header. Leaves the position at the box's contents.</summary>
    private static bool Box(Stream file, long limit, byte[] header, out uint type, out long end)
    {
        type = 0; end = 0;
        long start = file.Position;
        if (start + 8 > limit || file.ReadAtLeast(header.AsSpan(0, 8), 8, false) < 8) return false;
        long size = BinaryPrimitives.ReadUInt32BigEndian(header);
        type = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        int length = 8;
        if (size == 1)
        {
            if (file.ReadAtLeast(header.AsSpan(8, 8), 8, false) < 8) return false;
            size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
            length = 16;
        }
        else if (size == 0) size = limit - start;
        if (size < length || size > limit - start) return false;
        end = start + size;
        return true;
    }

    // ---------- Matroska: Segment > Tracks > TrackEntry > TrackType ----------

    private const uint Ebml = 0x1A45DFA3, Segment = 0x18538067, TrackList = 0x1654AE6B, Cluster = 0x1F43B675;
    private const uint TrackEntry = 0xAE, TrackType = 0x83;

    private static bool Matroska(Stream file, Tracks tracks)
    {
        if (!Element(file, file.Length, out uint id, out long end, out bool open) || id != Ebml || open) return false;
        file.Position = end;
        // A file written as it was recorded may not say how long its segment is
        if (!Element(file, file.Length, out id, out long segmentEnd, out _) || id != Segment) return false;
        while (tracks.Left-- > 0)
        {
            if (!Element(file, segmentEnd, out id, out end, out open)) return false;
            if (id == TrackList) return !open && Entries(file, end, tracks);
            // The track list comes before the pictures and sound; without it there is nothing to go on
            if (id == Cluster || open) return false;
            file.Position = end;
        }
        return false;
    }

    private static bool Entries(Stream file, long end, Tracks tracks)
    {
        while (file.Position < end)
        {
            if (tracks.Left-- <= 0 || !Element(file, end, out uint id, out long next, out bool open) || open) return false;
            if (id == TrackEntry)
            {
                while (file.Position < next)
                {
                    if (tracks.Left-- <= 0 || !Element(file, next, out uint field, out long after, out bool unknown) || unknown) return false;
                    if (field == TrackType)
                    {
                        int kind = file.ReadByte();
                        if (kind == 1) tracks.Video = true;
                        else if (kind == 2) tracks.Audio = true;
                    }
                    file.Position = after;
                }
            }
            file.Position = next;
        }
        return true;
    }

    /// <summary>One element header. <paramref name="open"/>: its length is not written, so it runs to <paramref name="limit"/>.</summary>
    private static bool Element(Stream file, long limit, out uint id, out long end, out bool open)
    {
        id = 0; end = 0; open = false;
        int first = file.Position < limit ? file.ReadByte() : -1;
        if (first < 0x10) return false; // an id is at most 4 bytes
        for (int mask = 0x80, value = first; ; mask >>= 1)
        {
            if ((first & mask) != 0) { id = (uint)value; break; }
            int more = file.ReadByte();
            if (more < 0) return false;
            value = (value << 8) | more;
        }
        first = file.ReadByte();
        if (first <= 0) return false;
        int extra = 0, marker = 0x80;
        while ((first & marker) == 0) { marker >>= 1; extra++; }
        long size = first & (marker - 1);
        bool allOnes = size == marker - 1;
        for (int i = 0; i < extra; i++)
        {
            int more = file.ReadByte();
            if (more < 0) return false;
            size = (size << 8) | (uint)more;
            allOnes &= more == 0xFF;
        }
        if (allOnes) { open = true; end = limit; return true; }
        if (size > limit - file.Position) return false;
        end = file.Position + size;
        return true;
    }
}
