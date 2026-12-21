public class ServerEffect : Effect2
{
	public EffectCharPaint eff;

	private int i0;

	private int x;

	private int y;

	private Char c;

	private Mob m;

	private short loopCount;

	private long endTime;

	private int trans;
	private bool cancelled;
	internal override bool ReleaseMapCharacterReference(Char departing)
	{
		if (!ReferenceEquals(c, departing)) return false;
		c = null; cancelled = true; return true;
	}
	internal override bool ReleaseMapMobReference(Mob departing)
	{
		if (!ReferenceEquals(m, departing)) return false;
		m = null; cancelled = true; return true;
	}
	internal override void ReleaseMapCombatState()
	{
		c = null; m = null; eff = null; cancelled = true;
	}

	public static void addServerEffect(int id, int cx, int cy, int loopCount)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.x = cx;
		serverEffect.y = cy;
		serverEffect.loopCount = (short)loopCount;
		Effect2.vEffect2.addElement(serverEffect);
	}

	public static void addServerEffect(int id, int cx, int cy, int loopCount, int trans)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.x = cx;
		serverEffect.y = cy;
		serverEffect.loopCount = (short)loopCount;
		serverEffect.trans = trans;
		Effect2.vEffect2.addElement(serverEffect);
	}

	public static void addServerEffect(int id, Mob m, int loopCount)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.m = m;
		serverEffect.loopCount = (short)loopCount;
		Effect2.vEffect2.addElement(serverEffect);
	}

	public static void addServerEffect(int id, Char c, int loopCount)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.c = c;
		serverEffect.loopCount = (short)loopCount;
		Effect2.vEffect2.addElement(serverEffect);
	}

	public static void addServerEffect(int id, Char c, int loopCount, int trans)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.c = c;
		serverEffect.loopCount = (short)loopCount;
		serverEffect.trans = trans;
		Effect2.vEffect2.addElement(serverEffect);
	}

	public static void addServerEffectWithTime(int id, int cx, int cy, int timeLengthInSecond)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.x = cx;
		serverEffect.y = cy;
		serverEffect.endTime = mSystem.currentTimeMillis() + timeLengthInSecond * 1000;
		Effect2.vEffect2.addElement(serverEffect);
	}

	public static void addServerEffectWithTime(int id, Char c, int timeLengthInSecond)
	{
		if (!PresentationState.Active) return;
		ServerEffect serverEffect = new ServerEffect();
		serverEffect.eff = GameScr.efs[id - 1];
		serverEffect.c = c;
		serverEffect.endTime = mSystem.currentTimeMillis() + timeLengthInSecond * 1000;
		Effect2.vEffect2.addElement(serverEffect);
	}

	internal static void SuspendPresentation()
	{
		DropVisualEffects(Effect2.vEffect2); DropVisualEffects(Effect2.vEffect3);
		DropVisualEffects(Effect2.vRemoveEffect2); DropVisualEffects(Effect2.vEffect2Outside);
		DropVisualEffects(Effect2.vAnimateEffect); DropVisualEffects(Effect2.vEffectFeet);
	}
	private static void DropVisualEffects(MyVector instances)
	{
		for (int i = instances.size() - 1; i >= 0; i--)
			if (instances.elementAt(i) is ServerEffect or ChatPopup or EffectPanel) instances.removeElementAt(i);
	}

	public override void paint(mGraphics g)
	{
		if (cancelled) return;
		if (mGraphics.zoomLevel == 1)
		{
			GameScr.countEff++;
		}
		if (GameScr.countEff < 8)
		{
			if (c != null)
			{
				x = c.cx;
				y = c.cy + GameCanvas.transY;
			}
			if (m != null)
			{
				x = m.x;
				y = m.y + GameCanvas.transY;
			}
			int num = x + eff.arrEfInfo[i0].dx;
			int num2 = y + eff.arrEfInfo[i0].dy;
			if (GameCanvas.isPaint(num, num2))
			{
				SmallImage.drawSmallImage(g, eff.arrEfInfo[i0].idImg, num, num2, trans, mGraphics.VCENTER | mGraphics.HCENTER);
			}
		}
	}

	public override void update()
	{
		if (cancelled) return;
		if (endTime != 0)
		{
			i0++;
			if (i0 >= eff.arrEfInfo.Length)
			{
				i0 = 0;
			}
			if (mSystem.currentTimeMillis() - endTime > 0)
			{
				if (eff?.arrEfInfo != null)
					for (int k = 0; k < eff.arrEfInfo.Length; k++) SmallImage.FreeIconIfUnused(eff.arrEfInfo[k].idImg);
				eff = null; c = null; m = null; cancelled = true;
				Effect2.vEffect2.removeElement(this);
			}
		}
		else
		{
			i0++;
			if (i0 >= eff.arrEfInfo.Length)
			{
				loopCount--;
				if (loopCount <= 0)
				{
					if (eff?.arrEfInfo != null)
						for (int k = 0; k < eff.arrEfInfo.Length; k++) SmallImage.FreeIconIfUnused(eff.arrEfInfo[k].idImg);
					eff = null; c = null; m = null; cancelled = true;
					Effect2.vEffect2.removeElement(this);
				}
				else
				{
					i0 = 0;
				}
			}
		}
		if (GameCanvas.gameTick % 11 == 0 && c != null && c != Char.myCharz() && !GameScr.vCharInMap.contains(c))
		{
			if (eff?.arrEfInfo != null)
				for (int k = 0; k < eff.arrEfInfo.Length; k++) SmallImage.FreeIconIfUnused(eff.arrEfInfo[k].idImg);
			eff = null; c = null; m = null; cancelled = true;
			Effect2.vEffect2.removeElement(this);
		}
	}
}
