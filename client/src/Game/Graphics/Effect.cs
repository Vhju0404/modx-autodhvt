using System;
using System.Collections.Generic;
public class Effect
{
	public int effId;

	public int typeEff;

	public int indexFrom;

	public int indexTo;

	public bool isNearPlayer;

	public const int NEAR_PLAYER = 0;

	public const int LOOP_NORMAL = 1;

	public const int LOOP_TRANS = 2;

	public const int BACKGROUND = 3;

	public const int CHAR = 4;

	public const int CHAR_PET_EFF = 5;

	public const int FIRE_TD = 0;

	public const int BIRD = 1;

	public const int FIRE_NAMEK = 2;

	public const int FIRE_SAYAI = 3;

	public const int FROG = 5;

	public const int CA = 4;

	public const int ECH = 6;

	public const int TACKE = 7;

	public const int RAN = 8;

	public const int KHI = 9;

	public const int GACON = 10;

	public const int DANONG = 11;

	public const int DANBUOM = 12;

	public const int QUA = 13;

	public const int THIENTHACH = 14;

	public const int CAVOI = 15;

	public const int NAM = 16;

	public const int RONGTHAN = 17;

	public const int BUOMBAY = 26;

	public const int KHUCGO = 27;

	public const int DOIBAY = 28;

	public const int CONMEO = 29;

	public const int LUATAT = 30;

	public const int ONGCONG = 31;

	public const int KHANGIA1 = 42;

	public const int KHANGIA2 = 43;

	public const int KHANGIA3 = 44;

	public const int KHANGIA4 = 45;

	public const int KHANGIA5 = 46;

	public Char c;

	public int t;

	public int currFrame;
	internal bool ClockOwnedBySimulation;

	public int x;

	public int y;

	public int loop;

	public int tLoop;

	public int tLoopCount;

	private bool isPaint = true;

	public int layer;

	public int isStand;

	private static readonly object dataGate = new();
	private static readonly Dictionary<int, WeakReference<EffectData>> resources = new();
	private static readonly List<int> expiredResources = new();
	private EffectData resource;
	internal EffectData PresentationData => resource;

	public int trans;

	public long timeExist;

	private static readonly int[] khangia1 = new int[10] { 0, 0, 0, 0, 0, 1, 1, 1, 1, 1 };

	private static readonly int[] khangia2 = new int[10] { 2, 2, 2, 2, 2, 3, 3, 3, 3, 3 };

	private static readonly int[] khangia3 = new int[10] { 4, 4, 4, 4, 4, 5, 5, 5, 5, 5 };

	private static readonly int[] khangia4 = new int[10] { 6, 6, 6, 6, 6, 7, 7, 7, 7, 7 };

	private static readonly int[] khangia5 = new int[10] { 8, 8, 8, 8, 8, 9, 9, 9, 9, 9 };

	private bool isGetTime;

	private short[] data;

	public int cLastStatusMe;

	public long cur_time_cLastStatusMe;

	public Effect()
	{
	}

	public Effect(int id, Char c, int layer, int loop, int loopCount, sbyte isStand)
	{
		this.c = c;
		effId = id;
		this.layer = layer;
		this.loop = loop;
		tLoop = loopCount;
		this.isStand = isStand;
		trans = -1;
		initCommon(id);
		if (id == 78)
		{
			typeEff = 5;
		}
		else
		{
			typeEff = 4;
		}
		if (id >= 201 && id < 2000)
		{
			typeEff = 5;
		}
	}

	public Effect(int id, int x, int y, int layer, int loop, int loopCount)
	{
		this.x = x;
		this.y = y;
		effId = id;
		this.layer = layer;
		this.loop = loop;
		tLoop = loopCount;
		initCommon(id);
		if (id == 78)
		{
			typeEff = 5;
		}
		else
		{
			typeEff = 1;
		}
	}

	public static void GetCharEff(Char c)
	{
		int count = c.vEffChar.size();
		if (count > 0)
		{
			Span<uint> removed = stackalloc uint[57];
			removed.Clear();
			int write = 0;
			for (int read = 0; read < count; read++)
			{
				Effect effect = (Effect)c.vEffChar.elementAt(read);
				uint index = unchecked((uint)(effect.effId - 201));
				if (index < 1799)
				{
					int word = (int)(index >> 5);
					uint bit = 1u << (int)(index & 31);
					if ((removed[word] & bit) == 0)
					{
						removed[word] |= bit;
						continue;
					}
				}
				if (write != read) c.vEffChar.set(write, effect);
				write++;
			}
			c.vEffChar.Truncate(write);
		}
		if (c.bag >= 201 && c.bag < 2000)
		{
			Effect e = new Effect(c.bag, c, 2, -1, 10, 1);
			c.addEffChar(e);
		}
	}

	public static EffectData getEffDataById(int id)
	{
		lock (dataGate) return resources.TryGetValue(id, out var weak) && weak.TryGetTarget(out EffectData data) ? data : null;
	}

	private void initCommon(int id)
	{
		indexFrom = -1;
		indexTo = -1;
		if (!PresentationState.Active) return;
		if (id >= 42 && id <= 46)
		{
			id = 106;
		}
		lock (dataGate)
		{
			resource = getEffDataById(id);
			if (resource != null) return;
			resource = new EffectData { ID = id };
			resources[id] = new WeakReference<EffectData>(resource);
		}
		string text = "/x" + mGraphics.zoomLevel + "/effectdata/" + id + "/data";
		if (id > 100 && id < 200) resource.readData2(text); else resource.readData(text);
		if (resource.frame != null)
		{
			resource.img = GameCanvas.loadImage("/effectdata/" + id + "/img.png");
		}
		else if (!LoadServerData(resource))
		{
			Service.gI().getEffData((short)id);
		}
	}

	private static string DataKey(int id) => mGraphics.zoomLevel + "EffectFrames_" + GameScr.vcData + "_" + id;
	internal static void AcceptServerData(int id, sbyte format, sbyte[] encoded, Image image)
	{
		var record = new sbyte[encoded.Length + 1]; record[0] = format; Array.Copy(encoded, 0, record, 1, encoded.Length);
		Rms.saveRMS(DataKey(id), record);
		EffectData active = getEffDataById(id);
		if (active == null) return;
		if (format == 0) active.readData(encoded); else active.readDataNewBoss(encoded, format);
		if (image != null) active.img = image;
	}
	private static bool LoadServerData(EffectData target)
	{
		sbyte[] record = Rms.loadRMS(DataKey(target.ID));
		if (record == null || record.Length < 2) return false;
		Image image = Image.FromRms(mGraphics.zoomLevel + "EffectPixels_" + target.ID);
		if (image == null || !image.HasUsablePixels) return false;
		var reader = new myReader(record); sbyte format = reader.readByte();
		if (format == 0) target.readData(reader); else target.readMobNew(reader, format);
		target.img = image;
		return target.frame != null;
	}
	internal static void FreeEffectIfUnused(int effId)
	{
		if (EffecMn.vEff != null)
		{
			for (int i = 0; i < EffecMn.vEff.size(); i++)
				if (EffecMn.vEff.elementAt(i) is Effect e && e.effId == effId) return;
		}
		if (Char.CurrentPlayer?.vEffChar != null)
		{
			for (int i = 0; i < Char.CurrentPlayer.vEffChar.size(); i++)
				if (Char.CurrentPlayer.vEffChar.elementAt(i) is Effect e && e.effId == effId) return;
		}
		if (GameScr.vCharInMap != null)
		{
			for (int i = 0; i < GameScr.vCharInMap.size(); i++)
			{
				if (GameScr.vCharInMap.elementAt(i) is Char c && c.vEffChar != null)
					for (int j = 0; j < c.vEffChar.size(); j++)
						if (c.vEffChar.elementAt(j) is Effect e && e.effId == effId) return;
			}
		}
		lock (dataGate)
		{
			if (resources.TryGetValue(effId, out var weak))
			{
				if (weak.TryGetTarget(out EffectData data))
				{
					data.ReleasePresentationData();
				}
				resources.Remove(effId);
			}
		}
	}

	internal static void TrimUnused()
	{
		lock (dataGate)
		{
			expiredResources.Clear();
			foreach (var pair in resources) if (!pair.Value.TryGetTarget(out _)) expiredResources.Add(pair.Key);
			foreach (int id in expiredResources) resources.Remove(id);
			expiredResources.Clear();
			if (resources.EnsureCapacity(0) > 256 && resources.Count * 4 < resources.EnsureCapacity(0)) resources.TrimExcess();
			if (expiredResources.Capacity > 256) expiredResources.Capacity = 0;
		}
	}

	internal static void SuspendPresentation()
	{
		SuspendInstances(EffecMn.vEff);
		SuspendCharacter(Char.CurrentPlayer);
		SuspendCharacter(Char.CurrentCompanion);
		for (int i = 0; i < GameScr.vCharInMap.size(); i++) SuspendCharacter((Char)GameScr.vCharInMap.elementAt(i));
		lock (dataGate) { resources.Clear(); expiredResources.Clear(); }
	}
	private static void SuspendCharacter(Char character)
	{
		if (character is Assets.src.g.Mabu mabu) mabu.SuspendVisuals();
		if (character != null) { SuspendInstances(character.vEffChar); character.SuspendVisualEffects(); }
	}
	private static void SuspendInstances(MyVector instances)
	{
		for (int i = instances.size() - 1; i >= 0; i--)
			if (instances.elementAt(i) is Effect effect)
			{
				if (effect.loop > 0) instances.removeElementAt(i);
				else effect.ReleasePresentationData();
			}
	}
	internal void ReleasePresentationData() { resource = null; data = null; }
	internal void SeekFrame(int index)
	{
		t = index;
		short[] sequence = resource?.get();
		if (sequence != null && (uint)index < sequence.Length) currFrame = sequence[index];
	}

	public bool isPaintz()
	{
		if (!isPaint)
		{
			return false;
		}
		return true;
	}

	public void paintUnderBackground(mGraphics g, int xLayer, int yLayer)
	{
		if (isPaintz() && resource?.img != null)
		{
			resource.paintFrame(g, currFrame, x + xLayer, y + yLayer, trans, layer);
		}
	}

	public void getFrameKhangia()
	{
		if (effId == 42)
		{
			currFrame = khangia1[t];
		}
		if (effId == 43)
		{
			currFrame = khangia2[t];
		}
		if (effId == 44)
		{
			currFrame = khangia3[t];
		}
		if (effId == 45)
		{
			currFrame = khangia4[t];
		}
		if (effId == 46)
		{
			currFrame = khangia5[t];
		}
		t++;
		if (t > khangia1.Length - 1)
		{
			t = 0;
		}
	}

	public void paint(mGraphics g)
	{
		if (resource == null) PreparePresentation();
		if (!isPaint || resource?.img == null)
		{
			return;
		}
		try
		{
			resource.paintFrame(g, currFrame, x, y, trans, layer);
		}
		catch (Exception)
		{
		}
	}

	internal void PreparePresentation()
	{
		if (!PresentationState.Active) return;
		if (resource == null)
		{
			int from = indexFrom, to = indexTo;
			initCommon(effId); indexFrom = from; indexTo = to;
		}
	}

	public void update()
	{
		if (ClockOwnedBySimulation || !PresentationState.Active) return;
		PreparePresentation();
		try
		{
			if (effId >= 42 && effId <= 46)
			{
				getFrameKhangia();
			}
			else
			{
				if (resource?.img == null)
				{
					return;
				}
				if (typeEff == 5)
				{
					data = resource.get(c.statusMe);
				}
				else
				{
					data = resource.get();
				}
				if (data != null)
				{
					if (!isGetTime)
					{
						isGetTime = true;
						int num = data.Length - 1;
						if (num > 0 && typeEff != 1)
						{
							t = Res.random(0, num);
						}
						if (typeEff == 0)
						{
							t = Res.random(indexFrom, indexTo);
						}
					}
					switch (typeEff)
					{
					case 4:
						x = c.cx;
						y = c.cy;
						if (t < data.Length)
						{
							t++;
						}
						break;
					case 5:
						trans = ((c.cdir != 1) ? 1 : 0);
						if (c.cdir == 1)
						{
							x = c.cx - 15;
						}
						else
						{
							x = c.cx + 15;
						}
						if (c.isMonkey == 0)
						{
							y = c.cy - 25;
						}
						else
						{
							y = c.cy - 35;
						}
						if (t < data.Length)
						{
							t++;
						}
						break;
					case 1:
					case 3:
						if (t < data.Length)
						{
							t++;
						}
						break;
					case 0:
						if (Res.inRect(x - 50, y - 50, 100, 100, Char.myCharz().cx, Char.myCharz().cy) && t > indexFrom && t < indexTo)
						{
							if (t < indexTo)
							{
								t = indexTo;
							}
							isNearPlayer = true;
						}
						if (!isNearPlayer)
						{
							t++;
							if (t == indexTo)
							{
								t = indexFrom;
							}
						}
						else if (t < data.Length)
						{
							t++;
						}
						break;
					case 2:
						if (t < data.Length)
						{
							t++;
						}
						tLoopCount++;
						if (tLoopCount == tLoop)
						{
							tLoopCount = 0;
							trans = Res.random(0, 2);
						}
						break;
					}
					if (t == data.Length / 2 && (effId == 62 || effId == 63 || effId == 64 || effId == 65))
					{
						SoundMn.playSound(x, y, SoundMn.FIREWORK, SoundMn.volume);
					}
					if (t <= data.Length - 1)
					{
						currFrame = data[t];
					}
				}
				if (t >= data.Length - 1)
				{
					if (typeEff == 0 || typeEff == 3)
					{
						isPaint = false;
					}
					if (tLoop == -1)
					{
						EffecMn.removeEff(this);
					}
					if (typeEff == 2)
					{
						t = 0;
						return;
					}
					if (typeEff == 1 && loop == 1)
					{
						isPaint = false;
					}
					if (typeEff == 4 || typeEff == 5)
					{
						if (loop == -1)
						{
							t = 0;
							return;
						}
						tLoopCount++;
						if (tLoopCount == tLoop)
						{
							tLoopCount = 0;
							loop--;
							t = 0;
							if (loop == 0)
							{
								c.removeEffChar(0, effId);
							}
						}
						return;
					}
					isNearPlayer = false;
					if (loop == -1)
					{
						tLoopCount++;
						t = 0;
						if (tLoopCount == tLoop)
						{
							tLoopCount = 0;
							if (tLoop > 1)
							{
								trans = Res.random(0, 2);
							}
						}
						return;
					}
					tLoopCount++;
					t = 0;
					if (tLoopCount == tLoop)
					{
						tLoopCount = 0;
						loop--;
						if (loop == 0)
						{
							EffecMn.removeEff(this);
						}
					}
				}
				else
				{
					isPaint = true;
				}
			}
		}
		catch (Exception)
		{
			EffecMn.removeEff(this);
		}
	}

	public int getnFrame()
	{
		return data.Length;
	}
}
