public abstract class Effect2
{
	public static MyVector vEffect3 = new MyVector();

	public static MyVector vEffect2 = new MyVector();

	public static MyVector vRemoveEffect2 = new MyVector();

	public static MyVector vEffect2Outside = new MyVector();

	public static MyVector vAnimateEffect = new MyVector();

	public static MyVector vEffectFeet = new MyVector();

	public virtual void update()
	{
	}
	internal virtual bool ReleaseMapCharacterReference(Char departing) => false;
	internal virtual bool ReleaseMapMobReference(Mob departing) => false;
	internal virtual void ReleaseMapCombatState() { }
	internal static void ReleaseAllMapState()
	{
		ReleaseAll(vEffect2); ReleaseAll(vEffect3); ReleaseAll(vRemoveEffect2);
		ReleaseAll(vEffect2Outside); ReleaseAll(vAnimateEffect); ReleaseAll(vEffectFeet);
	}
	private static void ReleaseAll(MyVector effects)
	{
		for (int i = 0; i < effects.size(); i++)
			if (effects.elementAt(i) is Effect2 effect) effect.ReleaseMapCombatState();
		effects.removeAllElements();
	}
	internal static void ReleaseDepartedCharacter(Char departing)
	{
		ReleaseReferences(vEffect2, departing, null); ReleaseReferences(vEffect3, departing, null);
		ReleaseReferences(vRemoveEffect2, departing, null); ReleaseReferences(vEffect2Outside, departing, null);
		ReleaseReferences(vAnimateEffect, departing, null); ReleaseReferences(vEffectFeet, departing, null);
	}
	internal static void ReleaseDepartedMob(Mob departing)
	{
		ReleaseReferences(vEffect2, null, departing); ReleaseReferences(vEffect3, null, departing);
		ReleaseReferences(vRemoveEffect2, null, departing); ReleaseReferences(vEffect2Outside, null, departing);
		ReleaseReferences(vAnimateEffect, null, departing); ReleaseReferences(vEffectFeet, null, departing);
	}
	private static void ReleaseReferences(MyVector effects, Char character, Mob mob)
	{
		for (int i = effects.size() - 1; i >= 0; i--)
			if (effects.elementAt(i) is Effect2 effect &&
				(character != null ? effect.ReleaseMapCharacterReference(character) : effect.ReleaseMapMobReference(mob)))
				effects.removeElementAt(i);
	}

	internal static void UpdateAll(MyVector effects)
	{
		for (int i = 0; i < effects.size();)
		{
			Effect2 effect = (Effect2)effects.elementAt(i);
			effect.update();
			if (i < effects.size() && ReferenceEquals(effects.elementAt(i), effect)) i++;
		}
	}

	public virtual void paint(mGraphics g)
	{
	}
}
