using System;
using System.IO;
using System.Collections.Generic;

internal static class MobLogicMetadata
{
    private static readonly Dictionary<string, (int Width, int Height)> fixedBounds = new(StringComparer.Ordinal);
    internal static void ReadAssetBounds(string path, out int width, out int height)
    {
        if (!fixedBounds.TryGetValue(path, out var bounds))
        {
            var input = MyStream.readFile(path);
            if (input == null) { width = height = 0; return; }
            Read(input.r, 0, out width, out height);
            bounds = (width, height); fixedBounds[path] = bounds;
        }
        width = bounds.Width; height = bounds.Height;
    }
    internal static void Read(myReader input, sbyte format, out int width, out int height)
    {
        int count = input.readByte();
        if (count < 0) throw new InvalidDataException("Invalid mob sprite count.");
        Span<int> widths = stackalloc int[count], heights = stackalloc int[count];
        for (int i = 0; i < count; i++)
        {
            input.readByte();
            if (format is not (0 or 1)) { input.readShort(); input.readShort(); }
            else { input.readUnsignedByte(); input.readUnsignedByte(); }
            widths[i] = input.readUnsignedByte(); heights[i] = input.readUnsignedByte();
        }
        int frames = input.readShort();
        if (frames < 0) throw new InvalidDataException("Invalid mob frame count.");
        int minX = 0, minY = 0, maxX = 0, maxY = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            int commands = input.readByte();
            if (commands < 0 || commands > input.available() / 5) throw new InvalidDataException("Invalid mob commands.");
            for (int command = 0; command < commands; command++)
            {
                int x = input.readShort(), y = input.readShort(), info = input.readByte();
                if (frame != 0) continue;
                if ((uint)info >= (uint)count) throw new InvalidDataException("Invalid mob sprite index.");
                minX = System.Math.Min(minX, x); minY = System.Math.Min(minY, y);
                maxX = System.Math.Max(maxX, x + widths[info]); maxY = System.Math.Max(maxY, y + heights[info]);
            }
        }
        int sequence = input.readShort();
        if (sequence < 0 || sequence > input.available() / 2) throw new InvalidDataException("Invalid mob animation sequence.");
        input.SkipBytes(sequence * 2);
        width = maxX - minX; height = maxY - minY;
    }
}
