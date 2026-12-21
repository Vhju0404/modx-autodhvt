using System;
using System.Runtime.InteropServices;
using System.Text;

public class myWriter
{
	private static readonly Encoding utf16Encoding = Encoding.Unicode;

	private static readonly Encoding utf8Encoding = Encoding.GetEncoding(65001);

	public sbyte[] buffer;

	private int posWrite;

	private int lenght;

	public myWriter() : this(64)
	{
	}

	public myWriter(int len)
	{
		buffer = new sbyte[len];
		lenght = len;
	}

	public void writeSByte(sbyte value)
	{
		checkLenght(1);
		buffer[posWrite++] = value;
	}

	public void writeSByteUncheck(sbyte value)
	{
		buffer[posWrite++] = value;
	}

	public void writeByte(sbyte value)
	{
		writeSByte(value);
	}

	public void writeByte(int value)
	{
		writeSByte((sbyte)value);
	}

	public void writeChar(char value)
	{
		writeSByte(0);
		writeSByte((sbyte)value);
	}

	public void writeUnsignedByte(byte value)
	{
		writeSByte((sbyte)value);
	}

	public void writeUnsignedByte(byte[] value)
	{
		checkLenght(value.Length);
		for (int i = 0; i < value.Length; i++)
		{
			writeSByteUncheck((sbyte)value[i]);
		}
	}

	public void writeSByte(sbyte[] value)
	{
		checkLenght(value.Length);
		for (int i = 0; i < value.Length; i++)
		{
			writeSByteUncheck(value[i]);
		}
	}

	public void writeShort(short value)
	{
		checkLenght(2);
		for (int num = 1; num >= 0; num--)
		{
			writeSByteUncheck((sbyte)(value >> num * 8));
		}
	}

	public void writeShort(int value)
	{
		checkLenght(2);
		short num = (short)value;
		for (int num2 = 1; num2 >= 0; num2--)
		{
			writeSByteUncheck((sbyte)(num >> num2 * 8));
		}
	}

	public void writeUnsignedShort(ushort value)
	{
		checkLenght(2);
		for (int num = 1; num >= 0; num--)
		{
			writeSByteUncheck((sbyte)(value >> num * 8));
		}
	}

	public void writeInt(int value)
	{
		checkLenght(4);
		for (int num = 3; num >= 0; num--)
		{
			writeSByteUncheck((sbyte)(value >> num * 8));
		}
	}

	public void writeLong(long value)
	{
		checkLenght(8);
		for (int num = 7; num >= 0; num--)
		{
			writeSByteUncheck((sbyte)(value >> num * 8));
		}
	}

	public void writeBoolean(bool value)
	{
		writeSByte((sbyte)(value ? 1 : 0));
	}

	public void writeBool(bool value)
	{
		writeSByte((sbyte)(value ? 1 : 0));
	}

	public void writeString(string value)
	{
		char[] array = value.ToCharArray();
		writeShort((short)array.Length);
		checkLenght(array.Length);
		for (int i = 0; i < array.Length; i++)
		{
			writeSByteUncheck((sbyte)array[i]);
		}
	}

	public void writeUTF(string value)
	{
		if (IsWellFormedUtf16(value))
		{
			int byteCount = utf8Encoding.GetByteCount(value);
			writeShort((short)byteCount);
			checkLenght(byteCount);
			int bytesWritten = utf8Encoding.GetBytes(value.AsSpan(), MemoryMarshal.Cast<sbyte, byte>(buffer.AsSpan(posWrite, byteCount)));
			posWrite += bytesWritten;
			return;
		}

		byte[] bytes = utf16Encoding.GetBytes(value);
		byte[] array = Encoding.Convert(utf16Encoding, utf8Encoding, bytes);
		writeShort((short)array.Length);
		checkLenght(array.Length);
		for (int i = 0; i < array.Length; i++)
		{
			writeSByteUncheck((sbyte)array[i]);
		}
	}

	private static bool IsWellFormedUtf16(string value)
	{
		if (value == null)
		{
			return false;
		}

		for (int i = 0; i < value.Length; i++)
		{
			char current = value[i];
			if (char.IsHighSurrogate(current))
			{
				if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
				{
					return false;
				}
				i++;
			}
			else if (char.IsLowSurrogate(current))
			{
				return false;
			}
		}

		return true;
	}

	public void write(ref sbyte[] data, int arg1, int arg2)
	{
		if (data == null)
		{
			return;
		}
		for (int i = 0; i < arg2; i++)
		{
			writeSByte(data[i + arg1]);
			if (posWrite > buffer.Length)
			{
				break;
			}
		}
	}

	public void write(sbyte[] value)
	{
		writeSByte(value);
	}

	public int Size => posWrite;

	public sbyte[] getData()
	{
		if (posWrite <= 0)
		{
			return null;
		}
		sbyte[] array = new sbyte[posWrite];
		Array.Copy(buffer, array, posWrite);
		return array;
	}

	public void checkLenght(int ltemp)
	{
		int required = checked(posWrite + ltemp);
		if (required > lenght)
		{
			long capacity = (long)lenght * 2;
			if (capacity < 64L) capacity = 64L;
			if (capacity < required) capacity = required;
			if (capacity > int.MaxValue) capacity = int.MaxValue;
			Array.Resize(ref buffer, (int)capacity);
			lenght = (int)capacity;
		}
	}

	public void Close()
	{
		buffer = null;
	}

	public void close()
	{
		buffer = null;
	}
}
