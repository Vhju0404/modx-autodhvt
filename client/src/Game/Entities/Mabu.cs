using System;

namespace Assets.src.g;

internal class Mabu : Char
{
	public static EffectData data1;

	public static EffectData data2;

	private new int tick;

	private int lastDir;

	private bool addFoot;
	private bool pendingFootVisual;

	private Effect effEat;
	private bool hasEat, eatActive;
	private int eatTick, eatLength, eatX, eatY, eatTrans;
	private static int durationZoom, duration;
	private static int data1Zoom, data2Zoom;

	private new Char focus;

	public int xTo;

	public int yTo;

	public bool haftBody;

	public bool change;

	private Char[] charAttack;

	private long[] damageAttack;

	private int dx;

	public static int[] skill1 = new int[30]
	{
		0, 0, 1, 1, 2, 2, 3, 3, 4, 4,
		5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
		5, 5, 5, 5, 5, 5, 5, 5, 5, 5
	};

	public static int[] skill2 = new int[15]
	{
		0, 0, 6, 6, 7, 7, 8, 8, 9, 9,
		9, 9, 9, 10, 10
	};

	public static int[] skill3 = new int[26]
	{
		0, 0, 1, 1, 2, 2, 3, 3, 4, 4,
		5, 5, 6, 6, 7, 7, 8, 8, 9, 9,
		10, 10, 11, 11, 12, 12
	};

	public static int[] skill4 = new int[8] { 13, 13, 14, 14, 15, 15, 16, 16 };

	public static int[][] skills = new int[4][] { skill1, skill2, skill3, skill4 };

	public sbyte skillID = -1;

	private int frame;

	private int pIndex;

	public Mabu()
	{
	}

	public void eat(int id)
	{
		if (durationZoom != mGraphics.zoomLevel || duration == 0)
		{
			try { duration = EffectData.ReadSequenceLength("/x" + mGraphics.zoomLevel + "/effectdata/105/data"); durationZoom = mGraphics.zoomLevel; }
			catch (System.IO.IOException) { duration = 0; }
			catch (UnauthorizedAccessException) { duration = 0; }
		}
		hasEat = true; eatActive = duration > 1; eatLength = duration;
		eatTick = 0; eatX = cx; eatY = cy + 20; eatTrans = 0;
		if (effEat != null) effEat.ClockOwnedBySimulation = false;
		effEat = null;
		EnsureEatVisual();
		if (id == Char.myCharz().charID)
		{
			focus = Char.myCharz();
		}
		else
		{
			focus = GameScr.findCharInMap(id);
		}
	}

	public new void checkFrameTick(int[] array)
	{
		if (skillID == 0)
		{
			if (tick == 11)
			{
				addFoot = true;
				pendingFootVisual = PresentationState.Active;
			}
			if (tick >= array.Length - 1)
			{
				skillID = 2;
				charAttack = null; damageAttack = null;
				return;
			}
		}
		if (skillID == 1 && tick == array.Length - 1)
		{
			skillID = 3;
			cy -= 15;
			return;
		}
		tick++;
		if (tick > array.Length - 1)
		{
			tick = 0;
		}
		frame = array[tick];
	}

	public void getData1()
	{
		if (!PresentationState.Active || data1 != null && data1Zoom == mGraphics.zoomLevel) return;
		data1 = new EffectData();
		data1Zoom = mGraphics.zoomLevel;
		string patch = "/x" + mGraphics.zoomLevel + "/effectdata/" + 102 + "/data";
		try
		{
			data1.readData2(patch);
			data1.img = GameCanvas.loadImage("/effectdata/" + 102 + "/img.png");
		}
		catch (Exception)
		{
		}
	}

	public void setSkill(sbyte id, short x, short y, Char[] charHit, long[] damageHit)
	{
		skillID = id;
		xTo = x;
		yTo = y;
		lastDir = cdir;
		cdir = ((xTo > cx) ? 1 : (-1));
		charAttack = charHit;
		damageAttack = damageHit;
	}

	public void getData2()
	{
		if (!PresentationState.Active || data2 != null && data2Zoom == mGraphics.zoomLevel) return;
		data2 = new EffectData();
		data2Zoom = mGraphics.zoomLevel;
		string patch = "/x" + mGraphics.zoomLevel + "/effectdata/" + 103 + "/data";
		try
		{
			data2.readData2(patch);
			data2.img = GameCanvas.loadImage("/effectdata/" + 103 + "/img.png");
			Res.outz("read xong data");
		}
		catch (Exception)
		{
		}
	}

	public override void update()
	{
		EnsureEatVisual();
		if (focus != null)
		{
			if (eatTick >= 30)
			{
				eatX += (cx - eatX) / 4;
				eatY += (cy - eatY) / 4;
				focus.cx = eatX;
				focus.cy = eatY;
				focus.isMabuHold = true;
			}
			else
			{
				eatTrans = ((eatX > focus.cx) ? 1 : 0);
				eatX += (focus.cx - eatX) / 3;
				eatY += (focus.cy - eatY) / 3;
			}
		}
		if (effEat != null) { effEat.x = eatX; effEat.y = eatY; effEat.trans = eatTrans; }
		if (skillID != -1)
		{
			if (skillID == 0 && addFoot && GameCanvas.gameTick % 2 == 0)
			{
				dx += ((xTo <= cx) ? (-30) : 30);
				AddVisual(103, cx + dx, cy + 20, (xTo <= cx) ? 1 : 0);
				if ((cdir == 1 && cx + dx >= xTo) || (cdir == -1 && cx + dx <= xTo))
				{
					addFoot = false;
					skillID = -1;
					dx = 0;
					tick = 0;
					cdir = lastDir;
					for (int i = 0; i < charAttack.Length; i++)
					{
						charAttack[i]?.doInjure(damageAttack[i], 0L, isCrit: false, isMob: false);
					}
					charAttack = null; damageAttack = null;
				}
			}
			if (skillID != 3)
			{
				return;
			}
			while (pIndex < charAttack.Length && charAttack[pIndex] == null) pIndex++;
			if (pIndex == charAttack.Length) { FinishAttack(); return; }
			xTo = charAttack[pIndex].cx;
			yTo = charAttack[pIndex].cy;
			cx += (xTo - cx) / 3;
			cy += (yTo - cy) / 3;
			if (GameCanvas.gameTick % 5 == 0)
			{
				AddVisual(19, cx, cy);
			}
			if (Res.abs(cx - xTo) <= 20 && Res.abs(cy - yTo) <= 20)
			{
				cx = xTo;
				cy = yTo;
				charAttack[pIndex].doInjure(damageAttack[pIndex], 0L, isCrit: false, isMob: false);
				pIndex++;
				if (pIndex == charAttack.Length)
				{
					FinishAttack();
				}
			}
		}
		else
		{
			base.update();
		}
	}

	public override void paint(mGraphics g)
	{
		if (!PresentationState.Active) return;
		EnsureEatVisual();
		if (skillID != -1)
		{
			paintShadow(g);
			g.translate(0, GameCanvas.transY);
			if (pendingFootVisual) { pendingFootVisual = false; AddVisual(19, cx, cy + 20); }
			if (skillID == 0 || skillID == 1)
			{
				getData1(); data1?.paintFrame(g, frame, cx, cy + fy, (cdir != 1) ? 1 : 0, 2);
			}
			else
			{
				getData2(); data2?.paintFrame(g, frame, cx, cy + fy, (cdir != 1) ? 1 : 0, 2);
			}
			g.translate(0, -GameCanvas.transY);
		}
		else
		{
			base.paint(g);
		}
	}

	private static void AddVisual(int id, int x, int y, int trans = 0)
	{
		if (!PresentationState.Active) return;
		var effect = new Effect(id, x, y, 2, 1, -1) { trans = trans };
		EffecMn.addEff(effect);
	}
	private void FinishAttack() { skillID = -1; pIndex = 0; charAttack = null; damageAttack = null; }
	private void EnsureEatVisual()
	{
		if (!eatActive || effEat != null || !PresentationState.Active) return;
		effEat = new Effect(105, eatX, eatY, 2, 1, -1) { trans = eatTrans, ClockOwnedBySimulation = true };
		effEat.SeekFrame(eatTick);
		EffecMn.addEff(effEat);
	}
	internal static void AdvanceEatClocks()
	{
		for (int i = 0; i < GameScr.vCharInMap.size(); i++)
			if (GameScr.vCharInMap.elementAt(i) is Mabu mabu && mabu.eatActive)
			{
				mabu.eatTick++;
				if (mabu.eatTick >= mabu.eatLength - 1)
				{
					mabu.eatTick = 0; mabu.eatActive = false;
					if (mabu.effEat != null) { EffecMn.vEff.removeElement(mabu.effEat); mabu.effEat.ReleasePresentationData(); mabu.effEat = null; }
				}
				else mabu.effEat?.SeekFrame(mabu.eatTick);
			}
	}
	internal static void AdvanceSkillFrames()
	{
		for (int i = 0; i < GameScr.vCharInMap.size(); i++)
			if (GameScr.vCharInMap.elementAt(i) is Mabu mabu && (uint)mabu.skillID < skills.Length)
				mabu.checkFrameTick(skills[mabu.skillID]);
	}
	internal static void PreparePresentation()
	{
		if (!PresentationState.Active) return;
		for (int i = 0; i < GameScr.vCharInMap.size(); i++)
			if (GameScr.vCharInMap.elementAt(i) is Mabu mabu) mabu.EnsureEatVisual();
	}
	internal void SuspendVisuals() { effEat?.ReleasePresentationData(); effEat = null; pendingFootVisual = false; }
	internal static void ReleaseSharedVisuals() { data1 = data2 = null; data1Zoom = data2Zoom = 0; }
	internal override void ReleaseMapCharacterReference(Char departing)
	{
		base.ReleaseMapCharacterReference(departing);
		if (ReferenceEquals(focus, departing)) focus = null;
		if (charAttack != null)
			for (int i = 0; i < charAttack.Length; i++) if (ReferenceEquals(charAttack[i], departing)) charAttack[i] = null;
	}
	internal override void ReleaseMapCombatState()
	{
		base.ReleaseMapCombatState();
		focus = null; charAttack = null; damageAttack = null; hasEat = eatActive = false;
		if (effEat != null) EffecMn.vEff.removeElement(effEat);
		SuspendVisuals(); skillID = -1;
	}
	internal readonly record struct LogicState(int Skill, int Tick, int Frame, int Dx, int TargetIndex, int EatTick, int EatX, int EatY, int EatTrans, bool Eating, bool HasEat, int Targets);
	internal LogicState GetLogicState() => new(skillID, tick, frame, dx, pIndex, eatTick, eatX, eatY, eatTrans, eatActive, hasEat, charAttack?.Length ?? 0);
}
