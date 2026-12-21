public class EffectPanel : Effect2
{
	public EffectCharPaint eff;

	private int i0;

	private int x;

	private int y;

	private short loopCount;

	public static void addServerEffect(int id, int cx, int cy, int loopCount)
	{
		if (!PresentationState.Active) return;
		EffectPanel effectPanel = new EffectPanel();
		effectPanel.eff = GameScr.efs[id - 1];
		effectPanel.x = cx;
		effectPanel.y = cy;
		effectPanel.loopCount = (short)loopCount;
		Effect2.vEffect3.addElement(effectPanel);
	}

	public override void paint(mGraphics g)
	{
		if (mGraphics.zoomLevel == 1)
		{
			GameScr.countEff++;
		}
		if (GameScr.countEff < 8)
		{
			int num = x + eff.arrEfInfo[i0].dx;
			int num2 = y + eff.arrEfInfo[i0].dy;
			SmallImage.drawSmallImage(g, eff.arrEfInfo[i0].idImg, num, num2, 0, mGraphics.VCENTER | mGraphics.HCENTER);
		}
	}

	public override void update()
	{
		i0++;
		if (i0 >= eff.arrEfInfo.Length)
		{
			loopCount--;
			if (loopCount <= 0)
			{
				if (eff?.arrEfInfo != null)
					for (int k = 0; k < eff.arrEfInfo.Length; k++) SmallImage.FreeIconIfUnused(eff.arrEfInfo[k].idImg);
				eff = null;
				Effect2.vEffect3.removeElement(this);
			}
			else
			{
				i0 = 0;
			}
		}
	}
}
