using System;
using System.IO;

public class EffectData
{
	private static readonly short[] EmptyAnimation = new short[1];
	public readonly record struct Sprite(short X, short Y, sbyte Image);
	public Image img;
	public ImageInfo[] imgInfo;
	public Frame[] frame;
	public Sprite[] sprites;
	public short[] arrFrame;
	public short[][] anim_data;
	public int ID, typeData, width, height;
	private ImageInfo[] lutSource;
	private short[] imageInfoLUT;
	internal long LastUsedAt = Environment.TickCount64;

	public ImageInfo getImageInfo(sbyte id)
	{
		ImageInfo[] infos = imgInfo;
		if (infos == null || infos.Length == 0) return null;
		short[] lut = imageInfoLUT;
		if (lut == null || !ReferenceEquals(lutSource, infos))
		{
			lut = new short[256];
			for (int i = 0; i < infos.Length; i++)
			{
				if (infos[i].ID < -128 || infos[i].ID > 127) continue;
				int slot = infos[i].ID & 0xff;
				if (lut[slot] == 0) lut[slot] = (short)(i + 1);
			}
			lutSource = infos; imageInfoLUT = lut;
		}
		int index = lut[id & 0xff] - 1;
		return (uint)index < (uint)infos.Length ? infos[index] : null;
	}

	public short[] get() { LastUsedAt = Environment.TickCount64; return arrFrame; }
	public short[] get(int index)
	{
		LastUsedAt = Environment.TickCount64;
		return anim_data == null ? EmptyAnimation : anim_data[(uint)index < (uint)anim_data.Length ? index : 0] ?? EmptyAnimation;
	}
	public void readData(string path) => ReadAsset(path, false);
	public void readData2(string path) => ReadAsset(path, true);
	internal static int ReadSequenceLength(string path)
	{
		string file = AssetCatalog.DataFilePath(path);
		if (file == null) return 0;
		using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
		int ReadCount()
		{
			int value = input.ReadByte();
			if (value < 0 || value > 127) throw new InvalidDataException("Invalid effect count.");
			return value;
		}
		int ReadShort()
		{
			Span<byte> bytes = stackalloc byte[2]; input.ReadExactly(bytes);
			int value = System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(bytes);
			if (value < 0) throw new InvalidDataException("Invalid effect sequence.");
			return value;
		}
		void Skip(int count)
		{
			if (count > input.Length - input.Position) throw new EndOfStreamException();
			input.Position += count;
		}
		Skip(ReadCount() * 5);
		int frames = ReadShort();
		for (int frame = 0; frame < frames; frame++) Skip(ReadCount() * 5);
		int length = ReadShort(); Skip(length * 2);
		return length;
	}
	private void ReadAsset(string path, bool effect)
	{
		if (!PresentationState.Active) return;
		DataInputStream input = MyStream.readFile(path);
		if (input == null) return;
		if (effect) readEffect(input.r); else readData(input.r);
	}
	public void readEffect(myReader input) => Read(input, false, false);
	public void readData(myReader input) => Read(input, false, ID >= 201);
	public void readData(sbyte[] data) => readData(new myReader(data));
	public void readDataNewBoss(sbyte[] data, sbyte format) => readMobNew(new myReader(data), format);
	public void readMobNew(myReader input, sbyte format) => Read(input, format != 1, false);

	private void Read(myReader input, bool wideCoordinates, bool animations)
	{
		try
		{
			int infoCount = input.readByte();
			if (infoCount < 0) throw new InvalidDataException("Invalid sprite-info count.");
			var infos = new ImageInfo[infoCount];
			for (int i = 0; i < infos.Length; i++)
				infos[i] = new ImageInfo { ID = input.readByte(), x0 = wideCoordinates ? input.readShort() : input.readUnsignedByte(),
					y0 = wideCoordinates ? input.readShort() : input.readUnsignedByte(), w = input.readUnsignedByte(), h = input.readUnsignedByte() };
			int frameCount = input.readShort();
			if (frameCount < 0 || frameCount > input.available()) throw new InvalidDataException("Invalid sprite-frame count.");
			var frames = new Frame[frameCount];
			input.mark(input.available());
			int total = 0;
			for (int f = 0; f < frameCount; f++)
			{
				int count = input.readByte();
				if (count < 0 || count > input.available() / 5) throw new InvalidDataException("Invalid frame sprite count.");
				frames[f] = new Frame(total, (short)count); total += count;
				for (int c = 0; c < count; c++) { input.readShort(); input.readShort(); input.readByte(); }
			}
			input.reset();
			var commands = new Sprite[total];
			int minX = 0, minY = 0, maxX = 0, maxY = 0;
			for (int f = 0; f < frameCount; f++)
			{
				input.readByte();
				for (int c = 0; c < frames[f].Count; c++)
				{
					var command = new Sprite(input.readShort(), input.readShort(), input.readByte());
					commands[frames[f].Offset + c] = command;
					if (f != 0) continue;
					if ((uint)command.Image >= (uint)infos.Length) throw new InvalidDataException("Invalid sprite-info index.");
					minX = System.Math.Min(minX, command.X); minY = System.Math.Min(minY, command.Y);
					maxX = System.Math.Max(maxX, command.X + infos[command.Image].w); maxY = System.Math.Max(maxY, command.Y + infos[command.Image].h);
				}
			}
			int sequenceCount = input.readShort();
			if (sequenceCount < 0 || sequenceCount > input.available() / 2) throw new InvalidDataException("Invalid animation length.");
			var sequence = new short[sequenceCount];
			for (int i = 0; i < sequence.Length; i++) sequence[i] = input.readShort();
			short[][] animationData = null;
			if (animations)
			{
				animationData = new short[16][];
				int start = 0; bool hasFrames = false;
				for (int i = 0; i < sequence.Length; i++)
				{
					if (sequence[i] >= 0) { hasFrames = true; continue; }
					int slot = System.Math.Abs(sequence[i] + 500);
					if ((uint)slot >= (uint)animationData.Length) throw new InvalidDataException("Invalid animation slot.");
					animationData[slot] = sequence.AsSpan(start, i - start).ToArray(); start = i + 1;
				}
				if (!hasFrames) animationData[0] = Array.Empty<short>();
				else for (int i = 0; i < animationData.Length; i++) animationData[i] ??= animationData[2];
			}
			imgInfo = infos; frame = frames; sprites = commands; arrFrame = sequence; anim_data = animationData;
			width = maxX - minX; height = maxY - minY;
			lutSource = null; imageInfoLUT = null;
		}
		catch (Exception ex) { Cout.LogError("Effect data " + ID + ": " + ex.Message); }
	}

	public void paintFrame(mGraphics g, int f, int x, int y, int trans, int layer)
	{
		LastUsedAt = Environment.TickCount64;
		Frame[] frames = frame;
		Sprite[] commands = sprites;
		if (frames == null || commands == null || (uint)f >= (uint)frames.Length) return;
		Frame selected = frames[f];
		for (int i = 0; i < selected.Count; i++)
		{
			Sprite command = commands[selected.Offset + i];
			ImageInfo info = getImageInfo(command.Image);
			if (info == null) continue;
			int py = y + command.Y - ((trans != -1 && layer < 4 && layer > 0) ? GameCanvas.transY : 0);
			switch (trans)
			{
				case -1:
				case 0: g.drawRegion(img, info.x0, info.y0, info.w, info.h, 0, x + command.X, py, 0); break;
				case 1: g.drawRegion(img, info.x0, info.y0, info.w, info.h, 2, x - command.X, py, StaticObj.TOP_RIGHT); break;
			}
		}
	}

	public void ReleasePresentationData()
	{
		img = null; imgInfo = null; frame = null; sprites = null; arrFrame = null; anim_data = null;
		lutSource = null; imageInfoLUT = null;
	}
}
