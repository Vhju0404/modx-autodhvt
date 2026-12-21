using System;
using System.IO;
using System.Runtime.InteropServices;

internal static class MessageFrameWriter
{
	private const int HeaderLength = 3;
	private const int EncryptedChunkLength = 1024;

	internal static int Write(Stream output, sbyte command, sbyte[] data, bool encrypted, sbyte[] key, ref sbyte keyIndex)
	{
		if (output == null) throw new ArgumentNullException(nameof(output));

		int payloadLength = data == null ? 0 : data.Length;
		Span<byte> header = stackalloc byte[HeaderLength];
		if (encrypted)
		{
			header[0] = unchecked((byte)Transform(command, key, ref keyIndex));
			header[1] = unchecked((byte)Transform(unchecked((sbyte)(payloadLength >> 8)), key, ref keyIndex));
			header[2] = unchecked((byte)Transform(unchecked((sbyte)payloadLength), key, ref keyIndex));
		}
		else
		{
			header[0] = unchecked((byte)command);
			header[1] = unchecked((byte)payloadLength);
			header[2] = unchecked((byte)(payloadLength >> 8));
		}

		output.Write(header);
		if (payloadLength == 0)
		{
			return HeaderLength;
		}

		if (!encrypted)
		{
			output.Write(MemoryMarshal.AsBytes(data.AsSpan()));
			return HeaderLength + payloadLength;
		}

		Span<byte> encoded = stackalloc byte[EncryptedChunkLength];
		for (int offset = 0; offset < payloadLength;)
		{
			int count = System.Math.Min(encoded.Length, payloadLength - offset);
			for (int i = 0; i < count; i++)
			{
				encoded[i] = unchecked((byte)Transform(data[offset + i], key, ref keyIndex));
			}
			output.Write(encoded[..count]);
			offset += count;
		}

		return HeaderLength + payloadLength;
	}

	private static sbyte Transform(sbyte value, sbyte[] key, ref sbyte keyIndex)
	{
		sbyte index = keyIndex;
		keyIndex = unchecked((sbyte)(index + 1));
		sbyte result = unchecked((sbyte)((key[index] & 0xFF) ^ (value & 0xFF)));
		if (keyIndex >= key.Length)
		{
			keyIndex = unchecked((sbyte)(keyIndex % unchecked((sbyte)key.Length)));
		}
		return result;
	}
}
