using System;
using System.Buffers.Binary;
using System.IO;

internal sealed class StreamingWav
{
    internal readonly string Path;
    internal readonly int Rate, Channels, DecodedChannels, DataStart, DataLength, SourceFrames, Frames;
    internal StreamingWav(string path, int presentationGeneration, WaveAudioEngine.LoadToken loadToken = default)
    {
        loadToken.Check();
        PresentationState.CheckGeneration(presentationGeneration);
        Path = path;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        Span<byte> header = stackalloc byte[12]; stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8)) throw new InvalidDataException(path);
        Span<byte> chunk = stackalloc byte[8], format = stackalloc byte[16];
        int bits = 0;
        while (stream.Position + 8 <= stream.Length)
        {
            loadToken.Check();
            stream.ReadExactly(chunk); int length = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
            long start = stream.Position;
            if (length < 0 || start + length > stream.Length) throw new InvalidDataException(path);
            if (chunk[..4].SequenceEqual("fmt "u8) && length >= 16)
            {
                stream.ReadExactly(format);
                if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1) throw new InvalidDataException(path);
                Channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
                Rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
            }
            else if (chunk[..4].SequenceEqual("data"u8)) { DataStart = checked((int)start); DataLength = length; break; }
            stream.Position = start + length + (length & 1);
        }
        if (Rate <= 0 || Channels is not (1 or 2) || bits != 16 || DataLength <= 0 || DataLength % (Channels * 2) != 0)
            throw new InvalidDataException(path);
        SourceFrames = DataLength / (Channels * 2);
        Frames = checked((int)((long)SourceFrames * 44100 / Rate));
        DecodedChannels = Channels;
        if (Channels == 2)
        {
            stream.Position = DataStart; Span<byte> block = stackalloc byte[4096]; int remaining = DataLength;
            bool identical = true;
            while (remaining > 0 && identical)
            {
                PresentationState.CheckGeneration(presentationGeneration);
                loadToken.Check();
                int count = System.Math.Min(block.Length, remaining); stream.ReadExactly(block[..count]); remaining -= count;
                for (int i = 0; i < count; i += 4)
                    if (block[i] != block[i + 2] || block[i + 1] != block[i + 3]) { identical = false; break; }
            }
            if (identical) DecodedChannels = 1;
        }
    }
    internal sealed class Cursor : IDisposable
    {
        internal const int BufferBytes = 8192;
        private readonly StreamingWav source;
        private readonly FileStream stream;
        private readonly byte[] window = new byte[BufferBytes];
        private int first = -1, count;
        internal Cursor(StreamingWav source)
        {
            this.source = source;
            stream = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        }
        private short Sample(int frame, int channel)
        {
            if (first < 0 || frame < first || frame >= first + count)
            {
                int capacity = window.Length / (source.Channels * 2);
                first = frame / capacity * capacity; count = System.Math.Min(capacity, source.SourceFrames - first);
                stream.Position = source.DataStart + (long)first * source.Channels * 2;
                stream.ReadExactly(window.AsSpan(0, count * source.Channels * 2));
            }
            return BinaryPrimitives.ReadInt16LittleEndian(window.AsSpan(((frame - first) * source.Channels + channel) * 2, 2));
        }
        internal void ReadFrame(int frame, out short left, out short right)
        {
            double position = (double)frame * source.Rate / 44100;
            int before = System.Math.Min((int)position, source.SourceFrames - 1), after = System.Math.Min(before + 1, source.SourceFrames - 1);
            double fraction = position - before;
            int a = Sample(before, 0), ar = source.DecodedChannels == 1 ? a : Sample(before, 1);
            int b = Sample(after, 0), br = source.DecodedChannels == 1 ? b : Sample(after, 1);
            left = (short)(a + (b - a) * fraction); right = (short)(ar + (br - ar) * fraction);
        }
        public void Dispose() => stream.Dispose();
    }
}
