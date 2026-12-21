using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Assets.src.g;

internal class ImageSource
{
	public sbyte version;

	public string id;

	public static MyVector vSource = new MyVector();

	public static MyVector vRms = new MyVector();

	public ImageSource(string ID, sbyte version)
	{
		id = ID;
		this.version = version;
	}

	public static void checkRMS()
	{
		if (!PresentationState.Active)
		{
			PresentationState.ImageSourcesNeedRefresh = true;
			Service.gI().imageSource(new MyVector());
			return;
		}
		MyVector myVector = new MyVector();
		sbyte[] array = Rms.loadRMS("ImageSource");
		if (array == null)
		{
			Service.gI().imageSource(myVector);
			return;
		}
		vRms = new MyVector();
		try
		{
			ReadOnlySpan<byte> bytes = MemoryMarshal.Cast<sbyte, byte>(array.AsSpan());
			int offset = 0;
			int num = ReadShort(bytes, ref offset);
			for (int i = 0; i < num; i++)
			{
				int length = ReadShort(bytes, ref offset);
				if (length < 0 || length >= bytes.Length - offset) throw new InvalidDataException("Invalid image source cache.");
				string id = Encoding.UTF8.GetString(bytes.Slice(offset, length));
				offset += length;
				vRms.addElement(new ImageSource(id, unchecked((sbyte)bytes[offset++])));
			}
		}
		catch (Exception ex)
		{
			ex.StackTrace.ToString();
		}
		Res.outz("vS size= " + vSource.size() + " vRMS size= " + vRms.size());
		Service.gI().imageSource(myVector);
	}

	public static sbyte getVersionRMSByID(string id)
	{
		for (int i = 0; i < vRms.size(); i++)
		{
			if (id.Equals(((ImageSource)vRms.elementAt(i)).id))
			{
				return ((ImageSource)vRms.elementAt(i)).version;
			}
		}
		return -1;
	}

	public static sbyte getCurrVersionByID(string id)
	{
		for (int i = 0; i < vSource.size(); i++)
		{
			if (id.Equals(((ImageSource)vSource.elementAt(i)).id))
			{
				return ((ImageSource)vSource.elementAt(i)).version;
			}
		}
		return -1;
	}

	public static bool isExistID(string id)
	{
		for (int i = 0; i < vRms.size(); i++)
		{
			if (id.Equals(((ImageSource)vRms.elementAt(i)).id))
			{
				return true;
			}
		}
		return false;
	}

	public static void saveRMS()
	{
		try
		{
			int count = vSource.size();
			if ((uint)count > short.MaxValue) throw new InvalidDataException("Image source cache is too large.");
			long totalLength = 2;
			for (int i = 0; i < vSource.size(); i++)
			{
				ImageSource source = (ImageSource)vSource.elementAt(i);
				int byteCount = Encoding.UTF8.GetByteCount(source.id);
				if ((uint)byteCount > short.MaxValue) throw new InvalidDataException("Image source id is too long.");
				totalLength = checked(totalLength + 3L + byteCount);
			}
			if (totalLength > int.MaxValue) throw new InvalidDataException("Image source cache is too large.");

			sbyte[] encoded = new sbyte[(int)totalLength];
			Span<byte> bytes = MemoryMarshal.Cast<sbyte, byte>(encoded.AsSpan());
			int offset = 0;
			WriteShort(bytes, ref offset, count);
			for (int i = 0; i < count; i++)
			{
				ImageSource source = (ImageSource)vSource.elementAt(i);
				int byteCount = Encoding.UTF8.GetByteCount(source.id);
				WriteShort(bytes, ref offset, byteCount);
				Encoding.UTF8.GetBytes(source.id.AsSpan(), bytes.Slice(offset, byteCount));
				offset += byteCount;
				bytes[offset++] = unchecked((byte)source.version);
			}
			Rms.saveRMS("ImageSource", encoded);
		}
		catch (Exception ex)
		{
			ex.StackTrace.ToString();
		}
	}

	private static int ReadShort(ReadOnlySpan<byte> bytes, ref int offset)
	{
		if (offset + 2 > bytes.Length) throw new InvalidDataException("Truncated image source cache.");
		int value = (bytes[offset] << 8) | bytes[offset + 1];
		offset += 2;
		return value;
	}

	private static void WriteShort(Span<byte> output, ref int offset, int value)
	{
		if ((uint)value > short.MaxValue) throw new InvalidDataException("Image source cache is too large.");
		output[offset++] = (byte)(value >> 8);
		output[offset++] = (byte)value;
	}
}
