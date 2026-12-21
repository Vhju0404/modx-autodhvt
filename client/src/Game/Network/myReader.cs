using System;
using System.Runtime.InteropServices;
using System.Text;
public class myReader
{
	private static readonly UTF8Encoding utf8Encoding = new UTF8Encoding();

	public sbyte[] buffer;

	private int posRead;

	private int posMark;

	public myReader()
	{
	}

	public myReader(sbyte[] data)
	{
		buffer = data;
	}

	public myReader(string filename)
	{
		byte[] bytes = AssetCatalog.LoadDataBytes(filename);
		if (bytes == null) throw new Exception("Missing data asset: " + filename);
		buffer = (sbyte[])(object)bytes;
	}

	public sbyte readSByte()
	{
		if (posRead < buffer.Length)
		{
			return buffer[posRead++];
		}
		posRead = buffer.Length;
		throw new Exception(" loi doc sbyte eof ");
	}

	public sbyte readByte()
	{
		return readSByte();
	}

	public void mark(int readlimit)
	{
		posMark = posRead;
	}

	public void reset()
	{
		posRead = posMark;
	}

	public byte readUnsignedByte()
	{
		return convertSbyteToByte(readSByte());
	}

	public short readShort()
	{
		short num = 0;
		for (int i = 0; i < 2; i++)
		{
			num <<= 8;
			num |= (short)(0xFF & buffer[posRead++]);
		}
		return num;
	}

	public ushort readUnsignedShort()
	{
		ushort num = 0;
		for (int i = 0; i < 2; i++)
		{
			num <<= 8;
			num |= (ushort)(0xFF & buffer[posRead++]);
		}
		return num;
	}

	public int readInt()
	{
		int num = 0;
		for (int i = 0; i < 4; i++)
		{
			num <<= 8;
			num |= 0xFF & buffer[posRead++];
		}
		return num;
	}

	public long readLong()
	{
		long num = 0L;
		for (int i = 0; i < 8; i++)
		{
			num <<= 8;
			num |= (byte)buffer[posRead++];
		}
		return num;
	}

	public bool readBool()
	{
		return readSByte() > 0;
	}

	public bool readBoolean()
	{
		return readSByte() > 0;
	}

	public string readString()
	{
		return ReadUtf8String();
	}

	public string readStringUTF()
	{
		return ReadUtf8String();
	}

	private string ReadUtf8String()
	{
		short length = readShort();
		if (buffer != null && length >= 0 && length <= buffer.Length - posRead)
		{
			string value = utf8Encoding.GetString(MemoryMarshal.Cast<sbyte, byte>(buffer.AsSpan(posRead, length)));
			posRead += length;
			return value;
		}

		byte[] bytes = new byte[length];
		for (int i = 0; i < length; i++)
		{
			bytes[i] = convertSbyteToByte(readSByte());
		}
		return utf8Encoding.GetString(bytes);
	}

	public string readUTF()
	{
		return readStringUTF();
	}

	public int read()
	{
		if (posRead < buffer.Length)
		{
			return readSByte();
		}
		return -1;
	}

	public int read(ref sbyte[] data)
	{
		if (data == null)
		{
			return 0;
		}
		if (buffer != null && data.Length <= buffer.Length - posRead)
		{
			buffer.AsSpan(posRead, data.Length).CopyTo(data); posRead += data.Length;
			return data.Length;
		}
		int num = 0;
		for (int i = 0; i < data.Length; i++)
		{
			data[i] = readSByte();
			if (posRead > buffer.Length)
			{
				return -1;
			}
			num++;
		}
		return num;
	}

	public void readFully(ref sbyte[] data)
	{
		if (data != null && data.Length + posRead <= buffer.Length)
		{
			buffer.AsSpan(posRead, data.Length).CopyTo(data); posRead += data.Length;
		}
	}

	public int available()
	{
		return buffer.Length - posRead;
	}
	internal ReadOnlySpan<byte> RemainingBytes => MemoryMarshal.AsBytes(buffer.AsSpan(posRead));
	internal void SkipBytes(int count)
	{
		if (count < 0 || count > available()) throw new System.IO.InvalidDataException("Invalid skipped payload length.");
		posRead += count;
	}

	public static byte convertSbyteToByte(sbyte var)
	{
		if (var > 0)
		{
			return (byte)var;
		}
		return (byte)(var + 256);
	}

	public static byte[] convertSbyteToByte(sbyte[] var)
	{
		byte[] array = new byte[var.Length];
		for (int i = 0; i < var.Length; i++)
		{
			if (var[i] > 0)
			{
				array[i] = (byte)var[i];
			}
			else
			{
				array[i] = (byte)(var[i] + 256);
			}
		}
		return array;
	}

	public void Close()
	{
		buffer = null;
	}

	public void close()
	{
		buffer = null;
	}

	public void read(ref sbyte[] data, int arg1, int arg2)
	{
		if (data == null)
		{
			return;
		}
		if (buffer != null && arg1 >= 0 && arg2 >= 0 && arg2 <= data.Length - arg1 && arg2 <= buffer.Length - posRead)
		{
			buffer.AsSpan(posRead, arg2).CopyTo(data.AsSpan(arg1)); posRead += arg2;
			return;
		}
		for (int i = 0; i < arg2; i++)
		{
			data[i + arg1] = readSByte();
			if (posRead > buffer.Length)
			{
				break;
			}
		}
	}
}
