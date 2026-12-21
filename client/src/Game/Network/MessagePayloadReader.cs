using System;
using System.IO;
using System.Runtime.InteropServices;

internal static class MessagePayloadReader
{
	internal static readonly Message Discarded = new Message((sbyte)0, Array.Empty<sbyte>());
	internal static void DiscardPayload(Stream source, int length)
	{
		Span<byte> scratch = stackalloc byte[1024];
		while (length > 0)
		{
			int read = source.Read(scratch[..System.Math.Min(length, scratch.Length)]);
			if (read <= 0) throw new EndOfStreamException();
			length -= read;
		}
	}

	internal static Message ReadHiddenResource(Stream source, int length, bool encrypted, sbyte[] key, ref sbyte cursor)
	{
		if (length < 1) throw new InvalidDataException("Empty resource packet.");
		Span<byte> prefix = stackalloc byte[1024];
		ReadDecoded(source, prefix[..1], encrypted, key, ref cursor);
		int used = 1;
		if (prefix[0] == 2)
		{
			if (length < 3) throw new InvalidDataException("Truncated resource name.");
			ReadDecoded(source, prefix.Slice(1, 2), encrypted, key, ref cursor);
			int name = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(prefix[1..]);
			used = 3 + name + 4;
			if (used > length) throw new InvalidDataException("Truncated resource framing.");
			if (used + 8 > prefix.Length)
			{
				byte[] larger = new byte[used + 8]; prefix[..3].CopyTo(larger); prefix = larger;
			}
			ReadDecoded(source, prefix.Slice(3, name + 4), encrypted, key, ref cursor);
			int payload = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(prefix[(3 + name)..]);
			if (payload < 0 || payload > length - used) throw new InvalidDataException("Invalid resource payload.");
			int peek = System.Math.Min(payload, 8);
			ReadDecoded(source, prefix.Slice(used, peek), encrypted, key, ref cursor);
			string resourceName = System.Text.Encoding.UTF8.GetString(prefix.Slice(3, name));
			if (IsPresentationResource(resourceName, prefix.Slice(used, peek)))
			{
				int remaining = length - used - peek;
				DiscardPayload(source, remaining);
				if (encrypted) cursor = (sbyte)((cursor + remaining % key.Length) % key.Length);
				PresentationState.ResourcesSkipped();
				return Discarded;
			}
			used += peek;
		}
		sbyte[] result = new sbyte[length];
		Span<byte> bytes = MemoryMarshal.AsBytes(result.AsSpan()); prefix[..used].CopyTo(bytes);
		ReadDecoded(source, bytes[used..], encrypted, key, ref cursor);
		return new Message((sbyte)-74, result);
	}
	internal static bool IsPresentationResource(string name, ReadOnlySpan<byte> bytes)
	{
		if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".cpx", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
			name.EndsWith(".adv", StringComparison.OrdinalIgnoreCase) || name.Contains("/fonts/", StringComparison.OrdinalIgnoreCase)) return true;
		return bytes.Length >= 8 && bytes[0] == 137 && bytes.Slice(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8) ||
			bytes.Length >= 4 && (bytes[..4].SequenceEqual("CPX3"u8) || bytes[..4].SequenceEqual("RIFF"u8) || bytes[..4].SequenceEqual("OTTO"u8));
	}
	internal static Message ReadHiddenCaptcha(Stream source, int length, bool encrypted, sbyte[] key, ref sbyte cursor)
	{
		if (length < 1) throw new InvalidDataException("Empty captcha packet.");
		Span<byte> header = stackalloc byte[3];
		ReadDecoded(source, header[..1], encrypted, key, ref cursor);
		if (header[0] != 0)
		{
			var control = new sbyte[length]; var bytes = MemoryMarshal.AsBytes(control.AsSpan());
			bytes[0] = header[0]; ReadDecoded(source, bytes[1..], encrypted, key, ref cursor);
			return new Message((sbyte)-85, control);
		}
		if (length < 5) throw new InvalidDataException("Truncated captcha framing.");
		ReadDecoded(source, header[1..], encrypted, key, ref cursor);
		int imageLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(header[1..]);
		if (imageLength > length - 5) throw new InvalidDataException("Invalid captcha image length.");
		CaptchaImageTransport staging = CaptchaImageTransport.TryCreate(imageLength);
		try
		{
			Span<byte> scratch = stackalloc byte[1024];
			for (int remaining = imageLength; remaining > 0;)
			{
				int count = System.Math.Min(remaining, scratch.Length);
				ReadDecoded(source, scratch[..count], encrypted, key, ref cursor);
				if (staging != null && !staging.TryWrite(scratch[..count])) staging = null;
				remaining -= count;
			}
			var result = new sbyte[length - imageLength];
			ReadDecoded(source, MemoryMarshal.AsBytes(result.AsSpan(3)), encrypted, key, ref cursor);
			var message = new Message((sbyte)-85, result);
			message.AttachCaptchaImage(staging); staging = null;
			return message;
		}
		finally { staging?.Dispose(); }
	}
	internal static void StripHiddenCaptcha(Message message)
	{
		myReader reader = message.reader();
		var bytes = reader.RemainingBytes;
		if (bytes.Length == 0 || bytes[0] != 0) return;
		if (bytes.Length < 5) return;
		int imageLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes[1..]);
		if (imageLength > bytes.Length - 5) return;
		if (imageLength == 0) return;
		CaptchaImageTransport staging = CaptchaImageTransport.FromBytes(bytes.Slice(3, imageLength));
		try
		{
			var result = new sbyte[bytes.Length - imageLength];
			bytes[(3 + imageLength)..].CopyTo(MemoryMarshal.AsBytes(result.AsSpan(3)));
			message.ReplaceIncomingData(result);
			message.AttachCaptchaImage(staging); staging = null;
		}
		finally { staging?.Dispose(); }
	}
	private static void ReadDecoded(Stream stream, Span<byte> bytes, bool encrypted, sbyte[] key, ref sbyte cursor)
	{
		stream.ReadExactly(bytes);
		if (!encrypted) return;
		for (int i = 0; i < bytes.Length; i++)
		{
			bytes[i] ^= unchecked((byte)key[cursor]); cursor = (sbyte)((cursor + 1) % key.Length);
		}
	}
	internal static Message ReadHiddenMob(Stream source, int length, bool encrypted, sbyte[] key, ref sbyte cursor)
	{
		if (length < 12) throw new InvalidDataException("Truncated mob reply.");
		Span<byte> header = stackalloc byte[7]; ReadDecoded(source, header, encrypted, key, ref cursor);
		int metadata = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[3..]);
		if (metadata < 0 || metadata > length - 12) throw new InvalidDataException("Invalid mob metadata length.");
		var prefix = new byte[11 + metadata]; header.CopyTo(prefix);
		ReadDecoded(source, prefix.AsSpan(7), encrypted, key, ref cursor);
		int pixels = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(prefix.AsSpan(7 + metadata));
		if (pixels < 0 || pixels > length - prefix.Length - 1) throw new InvalidDataException("Invalid mob image length.");
		DiscardPayload(source, pixels);
		if (encrypted) cursor = (sbyte)((cursor + pixels % key.Length) % key.Length);
		var result = new sbyte[length - pixels];
		Span<byte> bytes = MemoryMarshal.AsBytes(result.AsSpan()); prefix.AsSpan(0, 7 + metadata).CopyTo(bytes);
		ReadDecoded(source, bytes[prefix.Length..], encrypted, key, ref cursor);
		return new Message((sbyte)11, result);
	}
	internal static void StripHiddenMob(Message message)
	{
		var bytes = message.reader().RemainingBytes;
		if (bytes.Length < 12) return;
		int metadata = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes[3..]);
		if (metadata < 0 || metadata > bytes.Length - 12) return;
		int prefix = 11 + metadata, pixels = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes[(7 + metadata)..]);
		if (pixels <= 0 || pixels > bytes.Length - prefix - 1) return;
		var result = new sbyte[bytes.Length - pixels]; Span<byte> tail = MemoryMarshal.AsBytes(result.AsSpan());
		bytes[..(7 + metadata)].CopyTo(tail); bytes[(prefix + pixels)..].CopyTo(tail[prefix..]);
		message.ReplaceIncomingData(result);
	}
	internal static sbyte[] ReadPayload(Stream source, int length)
	{
		if (source == null) throw new ArgumentNullException(nameof(source));
		if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));

		sbyte[] payload = new sbyte[length];
		Span<byte> destination = MemoryMarshal.AsBytes(payload.AsSpan());
		int offset = 0;
		while (offset < destination.Length)
		{
			int read = source.Read(destination.Slice(offset));
			if (read <= 0) throw new EndOfStreamException();
			offset += read;
		}

		return payload;
	}
}
