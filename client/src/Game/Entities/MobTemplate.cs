public class MobTemplate
{
	public int mobTemplateId;

	public sbyte rangeMove;

	public sbyte speed;

	public sbyte type;

	public long hp;

	public string name;

	public EffectData data;
	internal int Width, Height;
	internal long ImageRetryAt;
	internal bool ImageNeedsRefresh;
	internal bool LogicKnown;
	internal int LogicType;
	internal long LogicRetryAt;

	public sbyte dartType;
}
