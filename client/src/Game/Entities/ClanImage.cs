public class ClanImage
{
	public int ID;

	public string name;

	public short[] idImage;

	public int xu;

	public int luong;

	public static MyVector vClanImage = new MyVector();

	public static MyHashTable idImages = new MyHashTable();

	public static void addClanImage(ClanImage cm)
	{
		Service.gI().clanImage((sbyte)cm.ID);
		vClanImage.addElement(cm);
	}
	internal static void RefreshPending()
	{
		for (int i = 0; i < vClanImage.size(); i++)
			if (vClanImage.elementAt(i) is ClanImage image && image.idImage == null) Service.gI().clanImage((sbyte)image.ID);
		foreach (System.Collections.DictionaryEntry entry in idImages.h)
			if (entry.Value is ClanImage image && image.idImage == null && int.TryParse(entry.Key.ToString(), out int id))
				Service.gI().requestBagImage(id);
	}

	public static ClanImage getClanImage(short ID)
	{
		for (int i = 0; i < vClanImage.size(); i++)
		{
			ClanImage clanImage = (ClanImage)vClanImage.elementAt(i);
			if (clanImage.ID == ID)
			{
				return clanImage;
			}
		}
		return null;
	}

	public static bool isExistClanImage(int ID)
	{
		for (int i = 0; i < vClanImage.size(); i++)
		{
			ClanImage clanImage = (ClanImage)vClanImage.elementAt(i);
			if (clanImage.ID == ID)
			{
				return true;
			}
		}
		return false;
	}
}
